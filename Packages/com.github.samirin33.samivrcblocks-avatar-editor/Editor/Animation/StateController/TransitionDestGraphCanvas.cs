using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Samirin33.Editor;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>Transition Dest 用: 子ノードのズーム・スクロールグラフ。</summary>
    internal struct TransitionDestGraphNode
    {
        public string shortLabel;
        public Vector3 graphPosition;
        public bool hasGraphPosition;
        public AnimatorState targetState;
        public AnimatorStateMachine targetStateMachine;

        public bool IsStateMachine => targetStateMachine != null;
    }

    internal static class TransitionDestGraphCanvas
    {
        private const float BaseNodeW = 250f;
        private const float BaseNodeH = 80f;
        private const float PixelsPerWorldUnitAtZoom1 = 2.2f;
        private const float ScreenPad = 28f;
        private const float MinZoom = 0.12f;
        private const float MaxZoom = 5f;

        /// <summary>
        /// <paramref name="zoom"/> が 0 以下のとき、初回のみビューポートに全体が収まる倍率を計算して代入する。
        /// </summary>
        internal static void Draw(
            ref Vector2 scroll,
            ref float zoom,
            IReadOnlyList<TransitionDestGraphNode> nodes,
            Action<AnimatorStateMachine> onDrillIntoStateMachine,
            Action<AnimatorState> onPickState,
            Vector2 fitViewportPixels,
            params GUILayoutOption[] layoutOptions)
        {
            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            var hasAny = false;
            foreach (var r in nodes)
            {
                if (!r.hasGraphPosition)
                    continue;
                hasAny = true;
                var p = new Vector2(r.graphPosition.x, r.graphPosition.y);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }

            if (!hasAny)
            {
                SamirinUi.Message("座標がないノードです。", MessageType.Info);
                return;
            }

            var span = Vector2.Max(max - min, new Vector2(40f, 40f));
            var vw = Mathf.Max(160f, fitViewportPixels.x);
            var vh = Mathf.Max(120f, fitViewportPixels.y);

            if (zoom <= 0f || float.IsNaN(zoom) || float.IsInfinity(zoom))
                zoom = ComputeInitialFitZoom(span, vw, vh);
            zoom = Mathf.Clamp(zoom, MinZoom, MaxZoom);

            var slack = 80f + nodes.Count * 24f;
            var upperW = ScreenPad * 2f + span.x * PixelsPerWorldUnitAtZoom1 * MaxZoom + BaseNodeW * MaxZoom +
                nodes.Count * 120f + 400f;
            var upperH = ScreenPad * 2f + span.y * PixelsPerWorldUnitAtZoom1 * MaxZoom + BaseNodeH * MaxZoom +
                nodes.Count * 100f + 400f;

            var localRects = BuildLayout(nodes, min, zoom, out var maxRight, out var maxBottom, out var nodeW);
            Rect ContentRect() => new Rect(0f, 0f,
                Mathf.Max(maxRight + ScreenPad + slack, 200f, upperW),
                Mathf.Max(maxBottom + ScreenPad + slack, 160f, upperH));
            var contentRect = ContentRect();

            var viewport = GUILayoutUtility.GetRect(0f, vh, layoutOptions);

            var e = Event.current;
            if (viewport.Contains(e.mousePosition))
            {
                if (e.type == EventType.MouseDrag && e.button == 2)
                {
                    scroll -= e.delta;
                    e.Use();
                }

                if (e.type == EventType.MouseDown && e.button == 2)
                    e.Use();
            }

            if (e.type == EventType.ScrollWheel && viewport.Contains(e.mousePosition))
            {
                var zOld = zoom;
                var zNew = Mathf.Clamp(zoom - e.delta.y * 0.06f, MinZoom, MaxZoom);
                if (!Mathf.Approximately(zOld, zNew))
                {
                    // マウス位置のワールド座標が動かないようにスクロールを補正する
                    var mouseOff = e.mousePosition - viewport.position;
                    var doc = scroll + mouseOff;
                    var world = (doc - Vector2.one * ScreenPad) / (PixelsPerWorldUnitAtZoom1 * zOld);
                    scroll = Vector2.one * ScreenPad + world * (PixelsPerWorldUnitAtZoom1 * zNew) - mouseOff;
                    zoom = zNew;
                    localRects = BuildLayout(nodes, min, zoom, out maxRight, out maxBottom, out nodeW);
                    contentRect = ContentRect();
                }

                e.Use();
            }

            EditorGUIUtility.AddCursorRect(viewport, MouseCursor.Pan);

            scroll = GUI.BeginScrollView(viewport, scroll, contentRect);

            EditorGUI.DrawRect(contentRect, EditorGUIUtility.isProSkin
                ? new Color(0.11f, 0.11f, 0.12f, 1f)
                : new Color(0.93f, 0.93f, 0.94f, 1f));

            var maxChars = Mathf.Max(4, Mathf.FloorToInt(nodeW / 7f));
            for (var i = 0; i < nodes.Count; i++)
            {
                var row = nodes[i];
                var r = localRects[i];
                if (r.width <= 0f)
                    continue;

                EditorGUI.DrawRect(r, row.IsStateMachine
                    ? new Color(0.32f, 0.52f, 0.88f, 0.42f)
                    : new Color(0.42f, 0.78f, 0.48f, 0.38f));

                var label = row.shortLabel ?? "";
                if (label.Length > maxChars)
                    label = label.Substring(0, Mathf.Max(1, maxChars - 1)) + "…";

                if (GUI.Button(r, label, EditorStyles.miniButton))
                {
                    if (row.IsStateMachine)
                        onDrillIntoStateMachine?.Invoke(row.targetStateMachine);
                    else if (row.targetState != null)
                        onPickState?.Invoke(row.targetState);

                    e.Use();
                }
            }

            GUI.EndScrollView();
        }

        private static float ComputeInitialFitZoom(Vector2 span, float viewportW, float viewportH)
        {
            var innerW = Mathf.Max(80f, viewportW - ScreenPad * 2f - 32f);
            var innerH = Mathf.Max(60f, viewportH - ScreenPad * 2f - 32f);
            var zx = innerW / (span.x * PixelsPerWorldUnitAtZoom1 + BaseNodeW + 1f);
            var zy = innerH / (span.y * PixelsPerWorldUnitAtZoom1 + BaseNodeH + 1f);
            return Mathf.Clamp(Mathf.Min(zx, zy) * 0.9f, MinZoom, MaxZoom);
        }

        /// <summary>座標を持たないノードは幅 0 の矩形を返す。</summary>
        private static List<Rect> BuildLayout(
            IReadOnlyList<TransitionDestGraphNode> nodes,
            Vector2 min,
            float zoom,
            out float maxRight,
            out float maxBottom,
            out float nodeW)
        {
            var pxPerUnit = PixelsPerWorldUnitAtZoom1 * zoom;
            nodeW = Mathf.Max(36f, BaseNodeW * zoom);
            var nodeH = Mathf.Max(14f, BaseNodeH * zoom);

            var localRects = new List<Rect>(nodes.Count);
            var placed = new List<Rect>();
            maxRight = ScreenPad;
            maxBottom = ScreenPad;

            for (var i = 0; i < nodes.Count; i++)
            {
                var row = nodes[i];
                if (!row.hasGraphPosition)
                {
                    localRects.Add(default);
                    continue;
                }

                // Animator グラフは GUI と同じく Y が下向き。上下を反転させない。
                var rr = new Rect(
                    ScreenPad + (row.graphPosition.x - min.x) * pxPerUnit,
                    ScreenPad + (row.graphPosition.y - min.y) * pxPerUnit,
                    nodeW, nodeH);

                for (var k = 0; k < 12 && placed.Exists(pr => pr.Overlaps(rr)); k++)
                {
                    rr.y += Mathf.Max(4f, nodeH * 0.35f);
                    rr.x += (i % 2 == 0 ? 1f : -1f) * Mathf.Max(6f, nodeW * 0.12f);
                }

                placed.Add(rr);
                localRects.Add(rr);
                maxRight = Mathf.Max(maxRight, rr.xMax);
                maxBottom = Mathf.Max(maxBottom, rr.yMax);
            }

            return localRects;
        }

        /// <summary>
        /// <paramref name="sm"/> の、<paramref name="limitRoot"/> ツリー内における直上の親ステートマシン（無ければ null）。
        /// </summary>
        private static AnimatorStateMachine FindImmediateParentInSubtree(
            AnimatorStateMachine sm,
            AnimatorStateMachine limitRoot)
        {
            if (sm == null || limitRoot == null || ReferenceEquals(sm, limitRoot))
                return null;

            AnimatorStateMachine found = null;
            void Walk(AnimatorStateMachine parent)
            {
                if (parent == null || found != null)
                    return;
                foreach (var ch in parent.stateMachines)
                {
                    if (ch.stateMachine == null)
                        continue;
                    if (ReferenceEquals(ch.stateMachine, sm))
                    {
                        found = parent;
                        return;
                    }

                    Walk(ch.stateMachine);
                }
            }

            Walk(limitRoot);
            return found;
        }

        internal static string BuildBreadcrumbPath(AnimatorStateMachine root, AnimatorStateMachine current)
        {
            if (current == null)
                return "表示: —";

            var parts = new List<string>();
            var c = current;
            var guard = 0;
            while (c != null && guard++ < 64)
            {
                parts.Add(c.name);
                if (ReferenceEquals(c, root))
                    break;
                c = FindImmediateParentInSubtree(c, root);
            }

            parts.Reverse();
            return "表示: " + string.Join(" / ", parts);
        }
    }

    internal sealed class AnimatorTransitionDestinationPickerWindow : EditorWindow
    {
        private string _titleText;
        private AnimatorStateMachine _rootSm;
        private AnimatorStateMachine _viewSm;
        private readonly List<AnimatorStateMachine> _drillStack = new List<AnimatorStateMachine>();
        private Action<AnimatorStateMachine> _onSelectStateMachine;
        private Action<AnimatorState> _onSelectState;
        private Vector2 _scroll;
        private float _zoom = 1f;

        internal static AnimatorTransitionDestinationPickerWindow ShowWindow(
            string titleText,
            AnimatorStateMachine rootSm,
            Action<AnimatorStateMachine> onSelectStateMachine,
            Action<AnimatorState> onSelectState)
        {
            var win = CreateInstance<AnimatorTransitionDestinationPickerWindow>();
            win.titleContent = new GUIContent("Transition Dest");
            win._titleText = titleText;
            win._rootSm = rootSm;
            win._viewSm = rootSm;
            win._onSelectStateMachine = onSelectStateMachine;
            win._onSelectState = onSelectState;
            win._zoom = 0f;
            win.minSize = new Vector2(480f, 400f);
            win.ShowUtility();
            win.Focus();
            return win;
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField(_titleText ?? "遷移先を選択", EditorStyles.boldLabel);
            EditorGUILayout.Space(6);

            if (_rootSm == null || _viewSm == null)
            {
                SamirinUi.Message("対象のサブステートがありません。", MessageType.Info);
                if (GUILayout.Button("閉じる"))
                    Close();
                return;
            }

            SamirinUi.Message(
                    "ノード名は末尾のみ表示します。サブステート（青）をクリックすると内側のグラフへ。ステート（緑）で確定して閉じます。"
                    + "ホイールでズーム、中ボタンドラッグでグラフをパン、スクロールバーでも移動できます。",
                MessageType.None);

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(_drillStack.Count == 0))
                {
                    if (GUILayout.Button("← 上の階層へ", GUILayout.Width(120f)))
                    {
                        _viewSm = _drillStack[_drillStack.Count - 1];
                        _drillStack.RemoveAt(_drillStack.Count - 1);
                    }
                }

                GUILayout.FlexibleSpace();
                if (GUILayout.Button("-", GUILayout.Width(28f)))
                    _zoom = Mathf.Max(0.12f, _zoom - 0.12f);
                var zoomLabel = _zoom <= 0f ? "自動" : $"{Mathf.RoundToInt(_zoom * 100f)}%";
                GUILayout.Label(zoomLabel, GUILayout.Width(44f));
                if (GUILayout.Button("+", GUILayout.Width(28f)))
                    _zoom = Mathf.Min(5f, _zoom + 0.12f);
            }

            EditorGUILayout.LabelField(
                TransitionDestGraphCanvas.BuildBreadcrumbPath(_rootSm, _viewSm),
                EditorStyles.miniLabel);

            if (GUILayout.Button("このサブステート本体で確定", GUILayout.Height(26)))
                InvokeAndClose(_onSelectStateMachine, _viewSm);

            EditorGUILayout.Space(4);

            var nodes = CollectDirectChildNodes(_viewSm);
            if (nodes.Count == 0)
                SamirinUi.Message("この階層にノードがありません。", MessageType.Info);
            else
            {
                TransitionDestGraphCanvas.Draw(
                    ref _scroll,
                    ref _zoom,
                    nodes,
                    sm =>
                    {
                        if (sm == null)
                            return;
                        _drillStack.Add(_viewSm);
                        _viewSm = sm;
                        _zoom = 0f;
                        _scroll = Vector2.zero;
                    },
                    st => InvokeAndClose(_onSelectState, st),
                    new Vector2(Mathf.Max(400f, position.width - 32f), 300f),
                    GUILayout.MinHeight(300f),
                    GUILayout.MinWidth(Mathf.Max(400f, position.width - 24f)));
            }

            EditorGUILayout.Space(6);
            if (GUILayout.Button("キャンセル"))
                Close();
        }

        private void InvokeAndClose<T>(Action<T> callback, T value)
        {
            try
            {
                callback?.Invoke(value);
            }
            finally
            {
                Close();
            }
        }

        private static List<TransitionDestGraphNode> CollectDirectChildNodes(AnimatorStateMachine sm)
        {
            var nodes = new List<TransitionDestGraphNode>();
            foreach (var cs in sm.states)
            {
                if (cs.state == null)
                    continue;
                nodes.Add(new TransitionDestGraphNode
                {
                    shortLabel = cs.state.name,
                    targetState = cs.state,
                    graphPosition = cs.position,
                    hasGraphPosition = true
                });
            }

            foreach (var c in sm.stateMachines)
            {
                if (c.stateMachine == null)
                    continue;
                nodes.Add(new TransitionDestGraphNode
                {
                    shortLabel = c.stateMachine.name,
                    targetStateMachine = c.stateMachine,
                    graphPosition = c.position,
                    hasGraphPosition = true
                });
            }

            return nodes;
        }
    }
}
