using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Graphs;
using UnityEngine;
using GraphNode = UnityEditor.Graphs.Node;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>編集アニメーション（遷移の作成・ステートの追加 / 削除・ドロップ確定）。</summary>
    internal static partial class AnimatorGraphPatch
    {
        private const double EdgeGrowDuration = 0.3;
        private const double BounceDuration = 0.15;
        private const double NodeAddDuration = 0.2;
        private const double NodeRemoveDuration = 0.23;
        private static readonly Color PulseColor = new Color(0.55f, 0.85f, 1f, 1f);
        private static readonly Dictionary<string, double> EdgeGrowStarts = new Dictionary<string, double>();
        private static readonly Dictionary<string, double> NodeBounceStarts = new Dictionary<string, double>();
        private static readonly Dictionary<string, double> NodeAddStarts = new Dictionary<string, double>();
        private static readonly Dictionary<string, RemovedNodeGhost> NodeRemoveGhosts = new Dictionary<string, RemovedNodeGhost>();
        private static readonly Dictionary<GraphNode, Vector2> StableNodePositions = new Dictionary<GraphNode, Vector2>();
        private static readonly HashSet<string> KnownEdgeKeys = new HashSet<string>();
        private static readonly HashSet<string> CurrentEdgeKeys = new HashSet<string>();
        private static readonly Dictionary<string, NodeSnapshot> KnownNodes = new Dictionary<string, NodeSnapshot>();
        private static readonly Dictionary<string, NodeSnapshot> CurrentNodes = new Dictionary<string, NodeSnapshot>();
        private static readonly Dictionary<GUIStyle, GUIStyle> HiddenNodeStyles = new Dictionary<GUIStyle, GUIStyle>();
        private static string _knownEdgeScope;
        private static string _knownNodeScope;
        private static readonly List<string> ExpiredKeys = new List<string>();

        private struct NodeSnapshot
        {
            public Rect Position;
            public string Title;
            public GUIStyle Style;
        }

        private struct RemovedNodeGhost
        {
            public NodeSnapshot Snapshot;
            public double Start;
        }

        private struct NodeGUIState
        {
            public bool Changed;
            public Matrix4x4 Matrix;
            public Color Color;
        }

        /// <summary>
        /// グラフの 1 回の Repaint 中は同じ時刻を返す。ウィンドウ枠を隠す判定と、変形付きで描き直す判定の間に
        /// アニメーションが終わると、どちらも描かれずノードが消えたままになるため。
        /// </summary>
        private static double Now => _frameTime >= 0.0 ? _frameTime : EditorApplication.timeSinceStartup;

        private static double _frameTime = -1.0;

        private static float EaseOutCubic(float t)
        {
            var u = 1f - Mathf.Clamp01(t);
            return 1f - u * u * u;
        }

        private static float EaseOutBack(float t)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            var u = Mathf.Clamp01(t) - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }

        /// <summary>ドラッグで実際に動いたステートだけを、ドロップ確定の演出対象にする。</summary>
        private static void NotifyNodeDropped(GraphNode node)
        {
            if (!AnimatorExtensionSettings.EditAnimation || node == null)
                return;
            if (!StableNodePositions.TryGetValue(node, out var before) || (node.position.position - before).sqrMagnitude < 1f)
                return;
            var key = GetNodeKey(node);
            if (key == null)
                return;
            NodeBounceStarts[key] = Now;
            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>表示中のコントローラー・レイヤー・ステートマシンの組。これが変わると全ノード・全遷移が入れ替わるため、増減の判定をやり直す。</summary>
        private static string CurrentScope()
        {
            var controller = AnimatorGraphAccess.ActiveController;
            return (controller != null ? controller.GetInstanceID() : 0) + "|" + AnimatorGraphAccess.SelectedLayerIndex + "|" + _frameActiveKey;
        }

        /// <summary>描画前にステート / サブステートマシンの増減を調べ、追加は拡大フェードイン、削除は縮小フェードアウトの対象にする。</summary>
        private static void TrackNodes(UnityEditor.Graphs.Graph graph)
        {
            if (graph == null)
                return;
            var scope = CurrentScope();
            var animate = AnimatorExtensionSettings.EditAnimation && scope == _knownNodeScope;

            CurrentNodes.Clear();
            foreach (var node in graph.nodes)
            {
                if (node == null || !AnimatorGraphAccess.IsStateNode(node) && !AnimatorGraphAccess.IsStateMachineNode(node))
                    continue;
                var key = GetNodeKey(node);
                if (key == null || CurrentNodes.ContainsKey(key))
                    continue;
                CurrentNodes[key] = new NodeSnapshot
                {
                    Position = node.position,
                    Title = node.title,
                    Style = Styles.GetNodeStyle(node.style, node.color, false)
                };
                if (animate && !KnownNodes.ContainsKey(key))
                {
                    NodeAddStarts[key] = Now;
                    NodeRemoveGhosts.Remove(key);
                }
            }

            if (animate)
            {
                foreach (var pair in KnownNodes)
                {
                    if (!CurrentNodes.ContainsKey(pair.Key))
                        NodeRemoveGhosts[pair.Key] = new RemovedNodeGhost { Snapshot = pair.Value, Start = Now };
                }
            }
            else
            {
                NodeAddStarts.Clear();
                NodeRemoveGhosts.Clear();
            }

            KnownNodes.Clear();
            foreach (var pair in CurrentNodes)
                KnownNodes[pair.Key] = pair.Value;
            _knownNodeScope = scope;
        }

        /// <summary>追加の拡大 + フェードインと、ドロップ / 遷移到着のバウンスをノード単位の拡大率・不透明度に合成する。</summary>
        private static bool TryGetNodeAnimation(string key, double now, out float scale, out float alpha)
        {
            scale = 1f;
            alpha = 1f;
            if (NodeAddStarts.TryGetValue(key, out var addStart))
            {
                var t = (float)((now - addStart) / NodeAddDuration);
                if (t < 1f)
                {
                    scale *= Mathf.Max(0.001f, EaseOutBack(t));
                    alpha = Mathf.Clamp01(t * 1.5f);
                }
            }

            if (NodeBounceStarts.TryGetValue(key, out var bounceStart) && now >= bounceStart)
            {
                var t = (float)((now - bounceStart) / BounceDuration);
                if (t < 1f)
                    // 先に縮み、少し膨らんでから元の大きさに収まる
                    scale *= 1f - 0.16f * Mathf.Sin(t * Mathf.PI * 2f) * (1f - t);
            }

            // 自己遷移を繰り返している間は、バウンスとは別に一定のリズムで膨らんだり縮んだりし続ける
            if (SelfLoopUntil.TryGetValue(key, out var loopUntil) && now < loopUntil)
                scale *= 1f + 0.035f * Mathf.Sin((float)now * 9f);

            return scale != 1f || alpha != 1f;
        }

        /// <summary>編集操作の演出は設定でオフにできるが、Play モード中の再生位置の演出は常に有効。</summary>
        private static bool NodeAnimationEnabled => AnimatorExtensionSettings.EditAnimation || Application.isPlaying;

        private static bool HasNodeAnimations => NodeAddStarts.Count > 0 || NodeBounceStarts.Count > 0 || SelfLoopUntil.Count > 0;

        /// <summary>
        /// アニメーション中のノードは Unity 本来の描画を隠し、<see cref="DrawAnimatedNodes"/> が同じ見た目を変形付きで描き直す。
        /// ウィンドウの枠（背景とタイトル）は <see cref="WindowPrefix"/> で透明なスタイルに差し替え、
        /// ウィンドウ内の中身（NodeUI）はここで極小スケールにして見えなくする。
        /// </summary>
        private static void NodeGUIPrefix(GraphNode __0, out NodeGUIState __state)
        {
            __state = default;
            if (!_inStateMachineGraph || Event.current.type != EventType.Repaint || !IsNodeAnimating(__0))
                return;

            __state = new NodeGUIState { Changed = true, Matrix = GUI.matrix, Color = GUI.color };
            GUI.matrix = GUI.matrix * Matrix4x4.Scale(new Vector3(0.0001f, 0.0001f, 1f));
        }

        private static Exception NodeGUIFinalizer(Exception __exception, NodeGUIState __state)
        {
            if (__state.Changed)
                GUI.matrix = __state.Matrix;
            return __exception;
        }

        /// <summary>ノードのウィンドウ生成を横取りし、アニメーション中のノードだけ背景とタイトル文字を消した同寸法のスタイルにする。</summary>
        private static void WindowPrefix(int id, ref GUIStyle style)
        {
            if (!_inStateMachineGraph || style == null || Event.current.type != EventType.Repaint)
                return;
            if (!HasNodeAnimations || !NodeAnimationEnabled)
                return;
            var graph = AnimatorGraphAccess.StateMachineGraph;
            if (graph == null)
                return;
            GraphNode target = null;
            foreach (var node in graph.nodes)
            {
                if (node != null && node.GetInstanceID() == id)
                {
                    target = node;
                    break;
                }
            }

            if (target == null || !IsNodeAnimating(target))
                return;
            style = GetStrippedStyle(HiddenNodeStyles, style, hideText: true);
        }

        private static bool IsNodeAnimating(GraphNode node)
        {
            if (!NodeAnimationEnabled || node == null || !HasNodeAnimations)
                return false;
            var key = GetNodeKey(node);
            return key != null && TryGetNodeAnimation(key, Now, out _, out _);
        }

        /// <summary>拡大縮小・透過中のノードを、ノード中心を基準に変形して描く（Unity 本来の描画は <see cref="NodeGUIPrefix"/> で隠している）。</summary>
        private static void DrawAnimatedNodes(UnityEditor.Graphs.GraphGUI gui, UnityEditor.Graphs.Graph graph, double now)
        {
            if (!HasNodeAnimations)
                return;
            foreach (var node in graph.nodes)
            {
                if (node == null)
                    continue;
                var key = GetNodeKey(node);
                if (key == null || !TryGetNodeAnimation(key, now, out var scale, out var alpha))
                    continue;

                var previous = new NodeGUIState { Matrix = GUI.matrix, Color = GUI.color };
                SetScaledGUI(node.position.center, scale, alpha, previous);

                var selected = gui.selection.Contains(node);
                var rect = node.position;
                DrawStyledText(Styles.GetNodeStyle(node.style, node.color, selected), rect, node.title, selected);
                DrawLiveNodeOverlay(AnimatorGraphAccess.GetState(node), rect, now);
                DrawNodeDecorations(node, rect);

                GUI.matrix = previous.Matrix;
                GUI.color = previous.Color;
            }
        }

        private static void SetScaledGUI(Vector2 pivot, float scale, float alpha, NodeGUIState previous)
        {
            GUI.matrix = previous.Matrix
                         * Matrix4x4.TRS(pivot, Quaternion.identity, new Vector3(scale, scale, 1f))
                         * Matrix4x4.TRS(-(Vector3)pivot, Quaternion.identity, Vector3.one);
            var c = previous.Color;
            GUI.color = new Color(c.r, c.g, c.b, c.a * alpha);
        }

        /// <summary>削除されたノードの残像を縮小しながらフェードアウトさせる。</summary>
        private static void DrawRemovedNodeGhosts(double now)
        {
            foreach (var ghost in NodeRemoveGhosts.Values)
            {
                var t = (float)((now - ghost.Start) / NodeRemoveDuration);
                if (t >= 1f)
                    continue;
                var eased = 1f - EaseOutCubic(1f - t);
                var state = new NodeGUIState { Changed = true, Matrix = GUI.matrix, Color = GUI.color };
                SetScaledGUI(ghost.Snapshot.Position.center, Mathf.Max(0.001f, 1f - eased), 1f - eased, state);
                DrawStyledText(ghost.Snapshot.Style, ghost.Snapshot.Position, ghost.Snapshot.Title);
                GUI.matrix = state.Matrix;
                GUI.color = state.Color;
            }
        }

        /// <summary>
        /// 描画前に遷移の増減を調べ、増えた遷移に伸びるアニメーションを割り当てる。
        /// 表示中のステートマシンやレイヤーが切り替わったときは、全遷移が新規に見えるので基準だけ取り直す。
        /// </summary>
        private static void TrackNewEdges(UnityEditor.Graphs.Graph graph)
        {
            if (graph == null)
                return;
            var scope = CurrentScope();
            var animate = AnimatorExtensionSettings.EditAnimation && scope == _knownEdgeScope;

            CurrentEdgeKeys.Clear();
            foreach (var edge in graph.edges)
            {
                if (edge?.fromSlot == null || edge.toSlot == null)
                    continue;
                var key = GetEdgeKey(edge);
                if (key == null || !CurrentEdgeKeys.Add(key))
                    continue;
                if (!animate || KnownEdgeKeys.Contains(key))
                    continue;
                var start = Now;
                EdgeGrowStarts[key] = start;
                var toKey = GetNodeKey(edge.toSlot.node);
                if (toKey != null)
                    NodeBounceStarts[toKey] = start + EdgeGrowDuration;
            }

            KnownEdgeKeys.Clear();
            KnownEdgeKeys.UnionWith(CurrentEdgeKeys);
            _knownEdgeScope = scope;
        }

        private static bool TryGetEdgeGrowProgress(Edge edge, out float progress)
        {
            progress = 1f;
            if (EdgeGrowStarts.Count == 0 || !AnimatorExtensionSettings.EditAnimation)
                return false;
            var key = GetEdgeKey(edge);
            if (key == null || !EdgeGrowStarts.TryGetValue(key, out var start))
                return false;
            var t = (Now - start) / EdgeGrowDuration;
            if (t >= 1.0)
                return false;
            progress = Mathf.Clamp01((float)t);
            return true;
        }

        /// <summary>遷移を遷移元から遷移先へ伸ばして描く。先端に光点を出し、伸び切る頃に矢印を弾ませる。</summary>
        private static void DrawGrowingEdge(Edge edge, Texture2D tex, Color color, float zoom, float progress)
        {
            var sizeMul = SizeMul(zoom);
            var pts = GetEdgePolyline(edge, zoom, out _);
            var partial = TruncatePolyline(pts, EaseOutCubic(progress), out var head);

            var lineColor = Color.Lerp(Color.white, color, progress);
            Handles.color = lineColor;
            Handles.DrawAAPolyLine(tex, 10f * sizeMul, partial);

            Handles.color = new Color(PulseColor.r, PulseColor.g, PulseColor.b, 1f - progress);
            Handles.DrawSolidDisc(head, Vector3.forward, (5f + 7f * (1f - progress)) * sizeMul);

            var pop = Mathf.Clamp01((progress - 0.5f) / 0.5f);
            if (pop <= 0f)
                return;
            GetPolylineMidpoint(pts, out var center, out var dir);
            DrawArrow(center, dir, lineColor, sizeMul * EaseOutBack(pop), tex);
        }

        private static void DrawEditAnimations(UnityEditor.Graphs.GraphGUI gui, UnityEditor.Graphs.Graph graph)
        {
            if (!NodeAnimationEnabled)
            {
                EdgeGrowStarts.Clear();
                NodeBounceStarts.Clear();
                NodeAddStarts.Clear();
                NodeRemoveGhosts.Clear();
                return;
            }

            var now = Now;
            // 終了したフレームでも、元の描画へ戻す最後の再描画を必ず 1 回要求する（隠したまま止まらないように）
            var wasActive = EdgeGrowStarts.Count > 0 || HasNodeAnimations || NodeRemoveGhosts.Count > 0;
            DrawAnimatedNodes(gui, graph, now);
            DrawRemovedNodeGhosts(now);

            RemoveExpired(EdgeGrowStarts, v => v, now, EdgeGrowDuration);
            RemoveExpired(NodeBounceStarts, v => v, now, BounceDuration);
            RemoveExpired(NodeAddStarts, v => v, now, NodeAddDuration);
            RemoveExpired(NodeRemoveGhosts, g => g.Start, now, NodeRemoveDuration);

            // ドラッグ中でないノードの位置を覚え、ドロップ時に動いたかどうかを判定する
            if (StableNodePositions.Count > graph.nodes.Count + 64)
                StableNodePositions.Clear();
            foreach (var node in graph.nodes)
            {
                if (node != null && !node.isDragging)
                    StableNodePositions[node] = node.position.position;
            }

            if (wasActive || EdgeGrowStarts.Count > 0 || HasNodeAnimations || NodeRemoveGhosts.Count > 0)
                AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>開始時刻から <paramref name="duration"/> 以上経った要素を取り除く。</summary>
        private static void RemoveExpired<T>(Dictionary<string, T> entries, Func<T, double> start, double now, double duration)
        {
            if (entries.Count == 0)
                return;
            ExpiredKeys.Clear();
            foreach (var pair in entries)
            {
                if (now - start(pair.Value) >= duration)
                    ExpiredKeys.Add(pair.Key);
            }

            foreach (var key in ExpiredKeys)
                entries.Remove(key);
        }
    }
}
