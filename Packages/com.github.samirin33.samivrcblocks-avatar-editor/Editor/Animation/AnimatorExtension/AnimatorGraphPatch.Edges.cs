using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEditor.Graphs;
using UnityEngine;
using GraphNode = UnityEditor.Graphs.Node;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>遷移の形状（カーブ）・強調・前面表示・クリック判定と、他ノード上を通過する遷移の破線表示。</summary>
    internal static partial class AnimatorGraphPatch
    {
        private const float EdgePickDistance = 10f;
        private const int CurveSegments = 24;

        private static readonly Color OutgoingEdgeColor = new Color(1f, 0.78f, 0.25f, 1f);
        private static readonly Color IncomingEdgeColor = new Color(0.5f, 0.95f, 0.5f, 1f);
        private static readonly Color SelectedEdgeColor = new Color(0.42f, 0.7f, 1f, 1f);
        private static readonly Color SelectorTransitionColor = new Color(0.5f, 0.5f, 0.5f, 1f);

        private static bool _drawingFrontPass;
        private static readonly List<object[]> DeferredEdges = new List<object[]>();
        private static MethodInfo _drawEdgeMethod;
        private static readonly Dictionary<GUIStyle, GUIStyle> TextOnlyStyles = new Dictionary<GUIStyle, GUIStyle>();

        // EdgeInfo は internal 型のため、プロパティを初回に解決する
        private static PropertyInfo _edgeInfoMultipleProp;
        private static PropertyInfo _edgeInfoDebugStateProp;
        private static PropertyInfo _edgeInfoTypeProp;

        // ---- キー ----

        private static string GetNodeKey(GraphNode node)
        {
            if (AnimatorGraphAccess.IsStateNode(node))
                return AnimatorPersonalSettings.GetObjectKey(AnimatorGraphAccess.GetState(node));
            if (AnimatorGraphAccess.IsStateMachineNode(node))
                return AnimatorPersonalSettings.GetObjectKey(AnimatorGraphAccess.GetStateMachine(node)) is { } k ? "sm:" + k : null;
            if (AnimatorGraphAccess.IsAnyStateNode(node))
                return _frameRootKey != null ? "any:" + _frameRootKey : null;
            if (AnimatorGraphAccess.IsEntryNode(node))
                return _frameActiveKey != null ? "entry:" + _frameActiveKey : null;
            if (AnimatorGraphAccess.IsExitNode(node))
                return _frameActiveKey != null ? "exit:" + _frameActiveKey : null;
            return null;
        }

        private static string GetEdgeKey(Edge edge)
        {
            if (edge?.fromSlot?.node == null || edge.toSlot?.node == null || edge.fromSlot.node == edge.toSlot.node)
                return null;
            var from = GetNodeKey(edge.fromSlot.node);
            var to = from != null ? GetNodeKey(edge.toSlot.node) : null;
            return to != null ? "e:" + from + ">" + to : null;
        }

        // ---- 形状 ----

        private static bool TryGetEdgeCurve(Edge edge, out Vector2 offset)
        {
            offset = default;
            var key = GetEdgeKey(edge);
            return key != null && AnimatorPersonalSettings.TryGetCurve(key, out offset);
        }

        /// <summary>Unity の EdgeGUI.GetEdgePoints と同じ計算（往復の遷移が重ならないよう法線方向へずらす）。</summary>
        private static void GetEdgePoints(Edge edge, float zoom, out Vector3 p0, out Vector3 p1, out Vector3 cross)
        {
            p0 = edge.fromSlot.node.position.center;
            p1 = edge.toSlot.node.position.center;
            cross = Vector3.Cross((p0 - p1).normalized, Vector3.forward);
            var offset = 5f / Mathf.Max(0.33f, zoom);
            p0 += cross * offset;
            p1 += cross * offset;
        }

        /// <summary>遷移の折れ線（直線なら 2 点、カーブなら中点がずれた 2 次ベジェ）。</summary>
        private static Vector3[] GetEdgePolyline(Edge edge, float zoom, out Vector3 cross)
        {
            GetEdgePoints(edge, zoom, out var p0, out var p1, out cross);
            if (!TryGetEdgeCurve(edge, out var offset))
                return new[] { p0, p1 };
            var c = (p0 + p1) * 0.5f + (Vector3)(offset * 2f);
            var pts = new Vector3[CurveSegments + 1];
            for (var i = 0; i <= CurveSegments; i++)
                pts[i] = Bezier(p0, c, p1, i / (float)CurveSegments);
            return pts;
        }

        private static Vector3 Bezier(Vector3 a, Vector3 c, Vector3 b, float t)
        {
            var u = 1f - t;
            return u * u * a + 2f * u * t * c + t * t * b;
        }

        private static void GetPolylineMidpoint(Vector3[] pts, out Vector3 center, out Vector3 direction)
        {
            if (pts.Length == 2)
            {
                center = (pts[0] + pts[1]) * 0.5f;
                direction = (pts[1] - pts[0]).normalized;
                return;
            }

            var mid = pts.Length / 2;
            center = pts[mid];
            direction = (pts[Mathf.Min(mid + 1, pts.Length - 1)] - pts[Mathf.Max(mid - 1, 0)]).normalized;
        }

        private static float DistanceToPolyline(Vector3 p, Vector3[] pts)
        {
            var best = float.PositiveInfinity;
            for (var i = 0; i < pts.Length - 1; i++)
                best = Mathf.Min(best, HandleUtility.DistancePointLine(p, pts[i], pts[i + 1]));
            return best;
        }

        /// <summary>折れ線を先頭から全長の fraction までに切り詰める。</summary>
        private static Vector3[] TruncatePolyline(Vector3[] pts, float fraction, out Vector3 head)
        {
            var total = 0f;
            for (var i = 0; i < pts.Length - 1; i++)
                total += Vector3.Distance(pts[i], pts[i + 1]);
            var target = total * Mathf.Clamp01(fraction);

            var result = new List<Vector3> { pts[0] };
            var walked = 0f;
            for (var i = 0; i < pts.Length - 1; i++)
            {
                var length = Vector3.Distance(pts[i], pts[i + 1]);
                if (walked + length >= target)
                {
                    head = Vector3.Lerp(pts[i], pts[i + 1], length > 0f ? (target - walked) / length : 0f);
                    result.Add(head);
                    return result.ToArray();
                }

                result.Add(pts[i + 1]);
                walked += length;
            }

            head = pts[pts.Length - 1];
            return result.ToArray();
        }

        // ---- 強調・前面表示 ----

        private static bool IsHighlightActive =>
            AnimatorExtensionSettings.WindowExtension && AnimatorExtensionSettings.EdgeHighlight && SelectedNodes.Count > 0;

        private static bool TryGetConnection(Edge edge, out bool outgoing)
        {
            outgoing = false;
            if (edge?.fromSlot == null)
                return false;
            if (SelectedNodes.Contains(edge.fromSlot.node))
            {
                outgoing = true;
                return true;
            }

            return edge.toSlot != null && SelectedNodes.Contains(edge.toSlot.node);
        }

        private static void DoEdgesPrefix(object __instance)
        {
            DeferredEdges.Clear();
            if (Event.current.type == EventType.Repaint)
                TrackNewEdges((__instance as IEdgeGUI)?.host?.graph);
        }

        private static bool DrawEdgePrefix(object __instance, Edge edge, Texture2D tex, ref Color color, object info, bool viewHasLiveLinkExactEdge)
        {
            var zoom = (__instance as IEdgeGUI)?.host?.zoomLevel ?? 1f;
            if (edge.toSlot != null && TryGetEdgeGrowProgress(edge, out var growProgress))
            {
                DrawGrowingEdge(edge, tex, color, zoom, growProgress);
                return false;
            }

            if (IsLiveTransitionEdge(edge))
            {
                DrawLiveEdge(edge, tex, info, zoom);
                return false;
            }

            if (!_drawingFrontPass && IsHighlightActive && edge.toSlot != null)
            {
                if (TryGetConnection(edge, out var outgoing))
                {
                    var c = Approximately(color, SelectedEdgeColor) ? SelectedEdgeColor : outgoing ? OutgoingEdgeColor : IncomingEdgeColor;
                    DeferredEdges.Add(new object[] { edge, tex, c, info, viewHasLiveLinkExactEdge });
                    return false;
                }

                color.a *= 0.4f;
            }

            if (edge.toSlot == null || edge.fromSlot?.node == edge.toSlot.node || !TryGetEdgeCurve(edge, out _))
                return true;
            DrawCurvedEdge(edge, tex, color, info, zoom);
            return false;
        }

        private static void DoEdgesPostfix(object __instance)
        {
            if (DeferredEdges.Count == 0 || _drawEdgeMethod == null)
                return;
            _drawingFrontPass = true;
            try
            {
                foreach (var args in DeferredEdges)
                    _drawEdgeMethod.Invoke(__instance, args);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] 遷移の強調描画に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
            finally
            {
                _drawingFrontPass = false;
                DeferredEdges.Clear();
            }
        }

        private static bool FindClosestEdgePrefix(IEdgeGUI __instance, ref Edge __result)
        {
            var host = __instance.host;
            if (host?.graph == null)
                return true;
            __result = FindEdgeAt(host, Event.current.mousePosition, AnimatorExtensionSettings.EdgeHighlight);
            return false;
        }

        /// <summary>マウス位置に最も近い遷移（カーブ考慮）。強調中は選択ノードに接続した遷移を優先する。</summary>
        private static Edge FindEdgeAt(UnityEditor.Graphs.GraphGUI host, Vector2 mouse, bool preferSelected)
        {
            var zoom = host.zoomLevel;
            Edge Find(bool connectedOnly)
            {
                Edge best = null;
                var bestDistance = float.PositiveInfinity;
                foreach (var edge in host.graph.edges)
                {
                    if (edge?.fromSlot == null || edge.toSlot == null)
                        continue;
                    if (connectedOnly && !host.selection.Contains(edge.fromSlot.node) && !host.selection.Contains(edge.toSlot.node))
                        continue;
                    var d = edge.fromSlot.node == edge.toSlot.node
                        ? Vector3.Distance(edge.fromSlot.node.position.center + new Vector2(0f, 30f), mouse)
                        : DistanceToPolyline(mouse, GetEdgePolyline(edge, zoom, out _));
                    if (d < bestDistance && d < EdgePickDistance)
                    {
                        bestDistance = d;
                        best = edge;
                    }
                }

                return best;
            }

            if (preferSelected && host.selection.Count > 0 && Find(true) is { } connected)
                return connected;
            return Find(false);
        }

        private static bool Approximately(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 0.01f && Mathf.Abs(a.g - b.g) < 0.01f && Mathf.Abs(a.b - b.b) < 0.01f;

        // ---- 描画 ----

        private static void DrawCurvedEdge(Edge edge, Texture2D tex, Color color, object info, float zoom)
        {
            var sizeMul = SizeMul(zoom);
            var pts = GetEdgePolyline(edge, zoom, out _);
            Handles.color = color;
            Handles.DrawAAPolyLine(tex, 10f * sizeMul, pts);

            GetPolylineMidpoint(pts, out var center, out var dir);
            var arrowLength = 13f * sizeMul;
            var half = Vector3.Distance(pts[0], center);
            var spacing = Mathf.Min(arrowLength * 1.5f, half) * 0.66f;
            ReadEdgeInfo(info, out var multiple, out var debugState, out var edgeType);
            var count = multiple ? 3 : 1;
            for (var i = 0; i < count; i++)
            {
                var c = ResolveArrowColor(color, i, debugState, edgeType, info != null);
                DrawArrow(center + (count == 1 ? 0 : i - 1) * spacing * dir, dir, c, sizeMul, tex);
            }
        }

        private static void ReadEdgeInfo(object info, out bool multiple, out int debugState, out int edgeType)
        {
            multiple = false;
            debugState = 0;
            edgeType = 0;
            if (info == null)
                return;
            var t = info.GetType();
            _edgeInfoMultipleProp ??= AccessTools.Property(t, "hasMultipleTransitions");
            _edgeInfoDebugStateProp ??= AccessTools.Property(t, "debugState");
            _edgeInfoTypeProp ??= AccessTools.Property(t, "edgeType");
            multiple = _edgeInfoMultipleProp?.GetValue(info) is bool b && b;
            debugState = _edgeInfoDebugStateProp?.GetValue(info) is { } d ? Convert.ToInt32(d) : 0;
            edgeType = _edgeInfoTypeProp?.GetValue(info) is { } et ? Convert.ToInt32(et) : 0;
        }

        /// <summary>Unity の EdgeGUI.DrawArrows と同じ色分け（Mute = 赤 / Solo = 緑 / 混在 = 灰）。</summary>
        private static Color ResolveArrowColor(Color baseColor, int index, int debugState, int edgeType, bool hasInfo)
        {
            if (!hasInfo)
                return baseColor;
            const int soloSome = 1, soloAll = 2, muteSome = 3, muteAll = 4, muteAndSolo = 5;
            const int mixedTransition = 2;
            switch (debugState)
            {
                case muteAll:
                    return Color.red;
                case soloAll:
                    return Color.green;
            }

            var c = baseColor;
            if (index == 0 && (debugState == muteSome || debugState == muteAndSolo))
                c = Color.red;
            if (index == 0 && debugState == soloSome)
                c = Color.green;
            if (index == 2 && debugState == muteAndSolo)
                c = Color.green;
            if (index == 1 && edgeType == mixedTransition)
                c = SelectorTransitionColor;
            return c;
        }

        /// <param name="outlineTex">縁取りに使う線のテクスチャ。null なら半透明の黒で縁取る。</param>
        private static void DrawArrow(Vector3 center, Vector3 direction, Color color, float sizeMul, Texture2D outlineTex)
        {
            var cross = Vector3.Cross(-direction, Vector3.forward);
            var size = 5f * sizeMul;
            var tip = center + direction * size;
            var left = center - direction * size + cross * size;
            var right = center - direction * size - cross * size;
            Handles.color = color;
            Handles.DrawAAConvexPolygon(tip, left, right);
            if (outlineTex != null)
                Handles.DrawAAPolyLine(outlineTex, 2f * sizeMul, tip, left, right, tip);
            else
            {
                Handles.color = new Color(0f, 0f, 0f, 0.6f);
                Handles.DrawAAPolyLine(2f * sizeMul, tip, left, right, tip);
            }
        }

        // ---- 他ノード上を通過する遷移 ----

        private static HashSet<GraphNode> DrawPassThroughEdges(UnityEditor.Graphs.GraphGUI gui, UnityEditor.Graphs.Graph graph)
        {
            var crossedNodes = new HashSet<GraphNode>();
            var zoom = gui.zoomLevel;
            var sizeMul = SizeMul(zoom);
            var edgeSelection = gui.edgeGUI?.edgeSelection;
            for (var ei = 0; ei < graph.edges.Count; ei++)
            {
                var edge = graph.edges[ei];
                if (edge?.fromSlot?.node == null || edge.toSlot?.node == null)
                    continue;
                var from = edge.fromSlot.node;
                var to = edge.toSlot.node;
                if (from == to || TryGetEdgeGrowProgress(edge, out _))
                    continue;

                var pts = GetEdgePolyline(edge, zoom, out var cross);
                GetPolylineMidpoint(pts, out var arrowCenter, out var arrowDir);
                if (pts.Length == 2)
                    arrowCenter -= cross * 0.5f;
                Color? color = null;
                var arrowHidden = false;

                foreach (var node in graph.nodes)
                {
                    if (node == null || node == from || node == to)
                        continue;
                    var r = node.position;
                    var hit = false;
                    for (var s = 0; s < pts.Length - 1; s++)
                    {
                        if (!SegmentIntersectsRect(pts[s], pts[s + 1], r, out var t0, out var t1))
                            continue;
                        if (pts.Length == 2 && (t1 - t0) * Vector3.Distance(pts[0], pts[1]) < 4f)
                            continue;
                        color ??= ResolvePassThroughColor(edge, ei, edgeSelection);
                        DrawDashedSegment(Vector3.Lerp(pts[s], pts[s + 1], t0), Vector3.Lerp(pts[s], pts[s + 1], t1), color.Value, sizeMul);
                        hit = true;
                    }

                    if (!hit)
                        continue;
                    crossedNodes.Add(node);
                    if (r.Contains(arrowCenter))
                        arrowHidden = true;
                }

                if (arrowHidden && color.HasValue)
                    DrawArrow(arrowCenter, arrowDir, color.Value, sizeMul, null);
            }

            return crossedNodes;
        }

        /// <summary>破線はノードより手前に描くため、文字だけを破線の上へ描き直す。</summary>
        private static void RedrawNodeText(UnityEditor.Graphs.GraphGUI gui, GraphNode node)
        {
            var selected = gui.selection.Contains(node);
            var textStyle = GetStrippedStyle(TextOnlyStyles, Styles.GetNodeStyle(node.style, node.color, selected), hideText: false);

            // 拡大縮小・透過中のノードは DrawAnimatedNodes が変形付きで描くので、ここで描くと二重になる
            if (IsNodeAnimating(node))
                return;
            DrawStyledText(textStyle, node.position, node.title, selected);
            if (ShowNodeInfo && AnimatorGraphAccess.GetState(node) is { } state)
                DrawStateInfo(state, node.position);
        }

        private static Color ResolvePassThroughColor(Edge edge, int index, List<int> edgeSelection)
        {
            if (edgeSelection != null && edgeSelection.Contains(index))
                return SelectedEdgeColor;
            if (IsHighlightActive && TryGetConnection(edge, out var outgoing))
                return outgoing ? OutgoingEdgeColor : IncomingEdgeColor;
            return new Color(0.92f, 0.92f, 0.92f, IsHighlightActive ? 0.45f : 0.95f);
        }

        /// <summary>Liang–Barsky による線分と矩形の交差区間（0..1）。</summary>
        private static bool SegmentIntersectsRect(Vector2 a, Vector2 b, Rect r, out float t0, out float t1)
        {
            t0 = 0f;
            t1 = 1f;
            var d = b - a;
            var p = new[] { -d.x, d.x, -d.y, d.y };
            var q = new[] { a.x - r.xMin, r.xMax - a.x, a.y - r.yMin, r.yMax - a.y };
            for (var i = 0; i < 4; i++)
            {
                if (Mathf.Approximately(p[i], 0f))
                {
                    if (q[i] < 0f)
                        return false;
                    continue;
                }

                var t = q[i] / p[i];
                if (p[i] < 0f)
                {
                    if (t > t1) return false;
                    if (t > t0) t0 = t;
                }
                else
                {
                    if (t < t0) return false;
                    if (t < t1) t1 = t;
                }
            }

            return t1 > t0;
        }

        private static void DrawDashedSegment(Vector3 a, Vector3 b, Color color, float sizeMul)
        {
            var dash = 7f * sizeMul;
            var gap = 5f * sizeMul;
            var length = Vector3.Distance(a, b);
            if (length < 0.01f)
                return;
            var dir = (b - a) / length;

            Handles.color = new Color(0f, 0f, 0f, 0.55f);
            Handles.DrawAAPolyLine(6f * sizeMul, a, b);
            Handles.color = color;
            for (var s = 0f; s < length; s += dash + gap)
            {
                var e = Mathf.Min(length, s + dash);
                Handles.DrawAAPolyLine(3f * sizeMul, a + dir * s, a + dir * e);
            }
        }
    }
}
