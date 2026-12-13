using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using GraphNode = UnityEditor.Graphs.Node;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウのステートマシングラフ描画の拡張。
    /// ノード情報（Clip 名 / 長さ / ループ）、ノードの大きさ統一、X/Y 別グリッド（表示・スナップ）、
    /// 選択ノードに接続した遷移の強調・前面表示・クリック優先、他ノード上を通過する遷移の破線表示、
    /// 複数選択の順序ハイライト、Alt+クリックでのステート色、Alt+ドラッグでの遷移カーブ、遷移条件のコピー / ペースト、
    /// Ctrl+V でのステート貼り付け位置を画面中央にする、サブステートマシンへ移動したときの配置維持、
    /// サブステート内デフォルトの右クリックメニュー。
    /// </summary>
    /// <remarks>
    /// 責務ごとに partial で分割している（Interaction: 名前変更・Alt 操作・コピー / ペースト・移動・サブステート内デフォルト、Edges: 遷移の描画、
    /// LiveLink: Play モード中の再生位置、EditAnimation: 編集演出、BottomBar: 下部バー）。
    /// </remarks>
    [InitializeOnLoad]
    internal static partial class AnimatorGraphPatch
    {
        private const float BaseNodeWidth = 200f;
        private const float BaseNodeContentHeight = 10f;
        private const float NodeHeight = 40f;

        private static readonly Color FirstSelectedColor = new Color(1f, 0.85f, 0.2f, 1f);
        private static readonly Color LastSelectedColor = new Color(0.35f, 0.95f, 0.45f, 1f);
        private static readonly Color MiddleSelectedColor = new Color(0.35f, 0.65f, 1f, 1f);

        private static bool _inStateMachineGraph;
        private static Vector2 _lastGraphMousePosition;
        private static AnimatorStateMachine _lastGraphMouseStateMachine;
        private static readonly HashSet<GraphNode> SelectedNodes = new HashSet<GraphNode>();
        private static readonly List<GraphNode> OrderedSelection = new List<GraphNode>();
        private static string _frameRootKey;
        private static string _frameActiveKey;

        private static readonly Action ApplyWireMaterial =
            AccessTools.Method(typeof(HandleUtility), "ApplyWireMaterial", Type.EmptyTypes) is MethodInfo m
                ? (Action)Delegate.CreateDelegate(typeof(Action), m)
                : null;

        private static GUIStyle _clipNameStyle;
        private static GUIStyle _lengthStyle;
        private static Texture _loopOnIcon;
        private static Texture _loopOffIcon;
        private static Texture _blendTreeIcon;
        private static readonly GUIContent TempContent = new GUIContent();

        static AnimatorGraphPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
            AnimatorPersonalSettings.Changed += AnimatorGraphAccess.RepaintTool;
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            TryPatch(harmony, AnimatorGraphAccess.StateNodeType, "NodeUI",
                prefix: nameof(StateNodeUIPrefix), postfix: nameof(StateNodeUIPostfix), finalizer: nameof(StateNodeUIFinalizer));
            TryPatch(harmony, AnimatorGraphAccess.StateMachineNodeType, "NodeUI", postfix: nameof(StateMachineNodeUIPostfix));
            TryPatch(harmony, AnimatorGraphAccess.AnyStateNodeType, "NodeUI", postfix: nameof(SpecialNodeUIPostfix));
            TryPatch(harmony, AnimatorGraphAccess.EntryNodeType, "NodeUI", postfix: nameof(SpecialNodeUIPostfix));
            TryPatch(harmony, AnimatorGraphAccess.ExitNodeType, "NodeUI", postfix: nameof(SpecialNodeUIPostfix));
            TryPatch(harmony, AnimatorGraphAccess.StateNodeType, "EndDrag", prefix: nameof(EndDragPrefix));
            TryPatch(harmony, AnimatorGraphAccess.StateMachineNodeType, "EndDrag", prefix: nameof(EndDragPrefix));

            TryPatch(harmony, AnimatorGraphAccess.SmGraphGUIType, "OnGraphGUI",
                prefix: nameof(OnGraphGUIPrefix), postfix: nameof(OnGraphGUIPostfix), finalizer: nameof(OnGraphGUIFinalizer));
            // ステートマシングラフは NodeGUI を override しているため、基底ではなく派生側を包む
            TryPatch(harmony, AnimatorGraphAccess.SmGraphGUIType, "NodeGUI",
                prefix: nameof(NodeGUIPrefix), finalizer: nameof(NodeGUIFinalizer));
            try
            {
                var windowMethod = AccessTools.Method(typeof(GUILayout), "Window",
                    new[] { typeof(int), typeof(Rect), typeof(GUI.WindowFunction), typeof(string), typeof(GUIStyle), typeof(GUILayoutOption[]) });
                harmony.Patch(windowMethod, prefix: Hook(nameof(WindowPrefix)));
            }
            catch (Exception ex)
            {
                LogPatchFailure("GUILayout.Window", ex);
            }

            TryPatch(harmony, typeof(UnityEditor.Graphs.GraphGUI), "DrawGrid", prefix: nameof(DrawGridPrefix));
            TryPatch(harmony, typeof(UnityEditor.Graphs.GraphGUI), "SnapPositionToGrid", prefix: nameof(SnapPositionToGridPrefix));

            _drawEdgeMethod = AnimatorGraphAccess.SmEdgeGUIType != null ? AccessTools.Method(AnimatorGraphAccess.SmEdgeGUIType, "DrawEdge") : null;
            TryPatch(harmony, AnimatorGraphAccess.SmEdgeGUIType, "DoEdges", prefix: nameof(DoEdgesPrefix), postfix: nameof(DoEdgesPostfix));
            if (_drawEdgeMethod != null)
                TryPatch(harmony, AnimatorGraphAccess.SmEdgeGUIType, "DrawEdge", prefix: nameof(DrawEdgePrefix));
            TryPatch(harmony, AnimatorGraphAccess.SmEdgeGUIType, "FindClosestEdge", prefix: nameof(FindClosestEdgePrefix));

            TryPatch(harmony, AnimatorGraphAccess.ToolType, "DoGraphBottomBar", postfix: nameof(DoGraphBottomBarPostfix));

            // ステート右クリックメニューへ「サブステート内のデフォルトにする」を足す
            try
            {
                var showAsContext = AccessTools.DeclaredMethod(typeof(GenericMenu), nameof(GenericMenu.ShowAsContext));
                if (showAsContext != null)
                    harmony.Patch(showAsContext, prefix: Hook(nameof(GenericMenuShowAsContextPrefix)));
            }
            catch (Exception ex)
            {
                LogPatchFailure("GenericMenu.ShowAsContext", ex);
            }

            // Ctrl+V は Unity が Vector3.zero で貼るため、表示中グラフの画面中央へ差し替える
            // （右クリック Paste はマウス座標、Duplicate は元位置＋オフセットを渡す）
            try
            {
                var paste = AccessTools.Method(typeof(Unsupported), nameof(Unsupported.PasteToStateMachineFromPasteboard),
                    new[] { typeof(AnimatorStateMachine), typeof(AnimatorController), typeof(int), typeof(Vector3) });
                if (paste != null)
                    harmony.Patch(paste, prefix: Hook(nameof(PasteToStateMachineFromPasteboardPrefix)));
            }
            catch (Exception ex)
            {
                LogPatchFailure("Unsupported.PasteToStateMachineFromPasteboard", ex);
            }

            _hoveredStateMachineProp = AnimatorGraphAccess.SmGraphGUIType != null
                ? AccessTools.Property(AnimatorGraphAccess.SmGraphGUIType, "hoveredStateMachine")
                : null;
        }

        private static HarmonyMethod Hook(string name) =>
            name != null ? new HarmonyMethod(AccessTools.Method(typeof(AnimatorGraphPatch), name)) : null;

        private static void TryPatch(HarmonyLib.Harmony harmony, Type type, string methodName,
            string prefix = null, string postfix = null, string finalizer = null)
        {
            try
            {
                if (type == null)
                    throw new MissingMemberException("type not found");
                var original = AccessTools.DeclaredMethod(type, methodName) ?? throw new MissingMethodException(type.FullName, methodName);
                harmony.Patch(original, prefix: Hook(prefix), postfix: Hook(postfix), finalizer: Hook(finalizer));
            }
            catch (Exception ex)
            {
                LogPatchFailure($"{type?.Name}.{methodName}", ex);
            }
        }

        private static void LogPatchFailure(string target, Exception ex) =>
            Debug.LogWarning($"[SamiVRCBlocks] Animator グラフ拡張 patch に失敗しました ({target}: {ex.GetType().Name}: {ex.Message})");

        // ---- 共通 ----

        private static bool ShowNodeInfo => AnimatorExtensionSettings.WindowExtension && AnimatorExtensionSettings.NodeInfo;

        /// <summary>NodeUI（ノードのウィンドウ内）で描くときのノード矩形。</summary>
        private static Rect LocalRect(GraphNode node) => new Rect(0f, 0f, node.position.width, node.position.height);

        /// <summary>ズームアウトしても線や矢印が細くなり過ぎないようにする倍率。</summary>
        private static float SizeMul(float zoom) => 1f / Mathf.Max(0.25f, zoom);

        private static void DrawStyledText(GUIStyle style, Rect rect, string text, bool on = false)
        {
            TempContent.text = text;
            style.Draw(rect, TempContent, false, false, on, false);
            TempContent.text = null;
        }

        /// <summary>色やカーブを持てるノードの対象（ステート / サブステートマシン）。</summary>
        private static Object GetNodeObject(GraphNode node)
        {
            Object o = AnimatorGraphAccess.GetState(node);
            if (o == null)
                o = AnimatorGraphAccess.GetStateMachine(node);
            return o;
        }

        /// <summary><paramref name="style"/> から背景（と <paramref name="hideText"/> なら文字色も）を消した同寸法のスタイル。</summary>
        private static GUIStyle GetStrippedStyle(Dictionary<GUIStyle, GUIStyle> cache, GUIStyle style, bool hideText)
        {
            if (cache.TryGetValue(style, out var stripped))
                return stripped;
            stripped = new GUIStyle(style);
            foreach (var s in new[] { stripped.normal, stripped.onNormal, stripped.hover, stripped.onHover, stripped.active, stripped.onActive, stripped.focused, stripped.onFocused })
            {
                s.background = null;
                s.scaledBackgrounds = Array.Empty<Texture2D>();
                if (hideText)
                    s.textColor = Color.clear;
            }

            cache[style] = stripped;
            return stripped;
        }

        // ---- ノード表示 ----

        private static void StateNodeUIPostfix(GraphNode __instance)
        {
            // Unity 標準のステートは 39px。グリッド 4 マス分（40px）に揃える
            if (AnimatorExtensionSettings.WindowExtension && AnimatorExtensionSettings.UniformNodeSize)
                GUILayoutUtility.GetRect(BaseNodeWidth, NodeHeight - 39f);
            if (Event.current.type == EventType.Repaint)
                DrawNodeDecorations(__instance, LocalRect(__instance));
        }

        private static void StateMachineNodeUIPostfix(GraphNode __instance)
        {
            if (Event.current.type == EventType.Repaint)
                DrawNodeDecorations(__instance, LocalRect(__instance));
        }

        private static void SpecialNodeUIPostfix()
        {
            if (!AnimatorExtensionSettings.WindowExtension || !AnimatorExtensionSettings.UniformNodeSize)
                return;
            GUILayoutUtility.GetRect(BaseNodeWidth, BaseNodeContentHeight + NodeHeight - 39f);
        }

        /// <summary>
        /// ノードの色（内側光彩）と、ステートなら Clip 情報を描く。
        /// <paramref name="rect"/> はノード矩形（ウィンドウ内描画なら原点 0、グラフ座標で描くならノード位置）。
        /// </summary>
        private static void DrawNodeDecorations(GraphNode node, Rect rect)
        {
            var state = AnimatorGraphAccess.GetState(node);
            if (state != null)
            {
                if (AnimatorPersonalSettings.TryGetObjectColor(state, out var color))
                    AnimatorNodeGlow.Draw(rect, color, 0f);
                if (ShowNodeInfo)
                    DrawStateInfo(state, rect);
                return;
            }

            var sm = AnimatorGraphAccess.GetStateMachine(node);
            if (sm != null && AnimatorPersonalSettings.TryGetObjectColor(sm, out var smColor))
                AnimatorNodeGlow.Draw(rect, smColor, 12f);
        }

        /// <param name="node">ノード矩形（ウィンドウ内描画なら原点 0、グラフ座標で描くならノード位置）。</param>
        private static void DrawStateInfo(AnimatorState state, Rect node)
        {
            EnsureNodeStyles();
            var motion = AnimatorGraphAccess.GetEffectiveMotion(state);

            // タイトルは NodeStyle の padding/contentOffset で上端 7〜21px 付近に描かれるため、その下の 1 行に収める
            var rowY = node.y + 24f;
            var leftIconRect = new Rect(node.x + 10f, rowY + 1f, 10f, 10f);
            var rightRect = new Rect(node.xMax - 52f, rowY, 44f, 12f);

            string clipName;
            string lengthText = null;
            Texture icon = null;
            switch (motion)
            {
                case AnimationClip clip:
                    clipName = clip.name;
                    lengthText = clip.length.ToString("0.00", CultureInfo.InvariantCulture) + "s";
                    icon = AnimationUtility.GetAnimationClipSettings(clip).loopTime ? _loopOnIcon : _loopOffIcon;
                    break;
                case BlendTree tree:
                    clipName = tree.name;
                    lengthText = "Blend";
                    icon = _blendTreeIcon;
                    break;
                default:
                    clipName = "(None)";
                    break;
            }

            // クリップ名はノード中央に描く。左のアイコンと右の長さ表示で余白が左右非対称だと中心がずれるため、
            // 左右に同じ余白を取り、右側は長さ表示の実幅ぶんを確保する
            var lengthWidth = 0f;
            if (lengthText != null)
            {
                TempContent.text = lengthText;
                lengthWidth = _lengthStyle.CalcSize(TempContent).x;
            }

            var sideMargin = Mathf.Max(24f, lengthWidth + 12f);
            var clipRect = new Rect(node.x + sideMargin, rowY, node.width - sideMargin * 2f, 12f);

            var prevColor = GUI.color;
            GUI.color = new Color(1f, 1f, 1f, (motion == null ? 0.45f : 0.9f) * prevColor.a);
            DrawStyledText(_clipNameStyle, clipRect, clipName);
            if (lengthText != null)
                DrawStyledText(_lengthStyle, rightRect, lengthText);
            if (icon != null)
                GUI.DrawTexture(leftIconRect, icon, ScaleMode.ScaleToFit);
            GUI.color = prevColor;
        }

        private static void EnsureNodeStyles()
        {
            if (_clipNameStyle != null)
                return;
            _clipNameStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                fontSize = 9,
                alignment = TextAnchor.MiddleCenter,
                clipping = TextClipping.Clip,
                padding = new RectOffset(0, 0, 0, 0),
                margin = new RectOffset(0, 0, 0, 0)
            };
            _clipNameStyle.normal.textColor = new Color(0.92f, 0.92f, 0.92f, 1f);
            _lengthStyle = new GUIStyle(_clipNameStyle) { alignment = TextAnchor.MiddleRight };
            _loopOnIcon = FindIcon("d_preAudioLoopOff", "preAudioLoopOff", "d_RotateTool", "RotateTool");
            _loopOffIcon = FindIcon("d_PlayButton", "PlayButton", "d_Animation.Play", "Animation.Play");
            _blendTreeIcon = SamirinUi.Icon(SamirinUi.Icons.BlendTree, "").image
                ?? FindIcon("d_BlendTree Icon", "BlendTree Icon", "d_TreeEditor.Distribution");
        }

        private static Texture FindIcon(params string[] names)
        {
            foreach (var n in names)
            {
                var t = EditorGUIUtility.FindTexture(n);
                if (t != null)
                    return t;
            }

            return null;
        }

        // ---- グラフ全体 ----

        private static void OnGraphGUIPrefix(UnityEditor.Graphs.GraphGUI __instance)
        {
            _inStateMachineGraph = true;
            var e = Event.current;
            _frameTime = e.type == EventType.Repaint ? EditorApplication.timeSinceStartup : -1.0;
            if (e.type is EventType.MouseMove or EventType.MouseDrag or EventType.MouseDown or EventType.Repaint)
            {
                _lastGraphMousePosition = e.mousePosition;
                _lastGraphMouseStateMachine = AnimatorGraphAccess.ActiveStateMachine;
            }

            // 名前変更待ちの間に別のクリック（2 回目のクリック＝ダブルクリックを含む）やドラッグが来たら取り消す。
            // 新しい待ちはこのあとのノード描画（HandleStateTitleClick）で作られる
            if (_pendingRenameState != null && e.type is EventType.MouseDown or EventType.MouseDrag or EventType.ScrollWheel or EventType.KeyDown)
                CancelPendingStateRename();

            SelectedNodes.Clear();
            foreach (var n in __instance.selection)
            {
                if (n != null)
                    SelectedNodes.Add(n);
            }

            if (e.type == EventType.Repaint || e.type == EventType.Layout)
            {
                BuildOrderedSelection(__instance);
                _frameRootKey = AnimatorPersonalSettings.GetObjectKey(AnimatorGraphAccess.RootStateMachine);
                _frameActiveKey = AnimatorPersonalSettings.GetObjectKey(AnimatorGraphAccess.ActiveStateMachine);
            }

            if (e.type == EventType.Repaint)
            {
                TrackNodes(__instance.graph);
                if (Application.isPlaying && ReadLiveInfo(__instance, out _))
                    UpdateLiveEdgeCache(__instance);
            }

            if (AnimatorGraphAccess.ShortcutDragPending && !AnimatorGraphAccess.IsDraggingEdge(__instance.graph))
                AnimatorGraphAccess.ShortcutDragPending = false;

            HandleAltInteraction(__instance, e);
            HandleTransitionCopyPaste(__instance, e);
        }

        private static Exception OnGraphGUIFinalizer(Exception __exception)
        {
            _inStateMachineGraph = false;
            _frameTime = -1.0;
            return __exception;
        }

        private static void OnGraphGUIPostfix(UnityEditor.Graphs.GraphGUI __instance)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            var graph = __instance.graph;
            if (graph == null)
                return;

            if (AnimatorExtensionSettings.WindowExtension && AnimatorExtensionSettings.EdgePassThrough)
            {
                foreach (var node in DrawPassThroughEdges(__instance, graph))
                    RedrawNodeText(__instance, node);
            }

            DrawSelectionOrder(__instance.zoomLevel);
            TrackLiveState(__instance);
            DrawEditAnimations(__instance, graph);
        }

        /// <summary>Unity の選択順（Selection.objects）に沿ったグラフノード列。ショートカットの「最初 / 最後」と一致させる。</summary>
        private static void BuildOrderedSelection(UnityEditor.Graphs.GraphGUI gui)
        {
            OrderedSelection.Clear();
            if (gui.selection.Count < 2)
                return;
            var byObject = new Dictionary<Object, GraphNode>();
            foreach (var n in gui.selection)
            {
                var o = n != null ? AnimatorGraphAccess.GetSelectionObject(n) : null;
                if (o != null)
                    byObject[o] = n;
            }

            foreach (var o in Selection.objects)
            {
                if (o != null && byObject.TryGetValue(o, out var n) && !OrderedSelection.Contains(n))
                    OrderedSelection.Add(n);
            }

            foreach (var n in gui.selection)
            {
                if (n != null && !OrderedSelection.Contains(n))
                    OrderedSelection.Add(n);
            }
        }

        private static void DrawSelectionOrder(float zoom)
        {
            if (OrderedSelection.Count < 2)
                return;
            var width = 3f * SizeMul(zoom);
            for (var i = 0; i < OrderedSelection.Count; i++)
            {
                var n = OrderedSelection[i];
                if (n == null)
                    continue;
                var inset = AnimatorGraphAccess.IsStateMachineNode(n) ? 8f : 0f;
                var r = n.position;
                r.xMin += inset;
                r.xMax -= inset;
                Handles.color = i == 0 ? FirstSelectedColor : i == OrderedSelection.Count - 1 ? LastSelectedColor : MiddleSelectedColor;
                Handles.DrawAAPolyLine(width, RoundedRect(new Rect(r.x - 2f, r.y - 2f, r.width + 4f, r.height + 4f), 7f));
            }
        }

        private static Vector3[] RoundedRect(Rect r, float radius)
        {
            const int seg = 4;
            var pts = new List<Vector3>();
            void Corner(Vector2 c, float start)
            {
                for (var i = 0; i <= seg; i++)
                {
                    var a = (start + 90f * i / seg) * Mathf.Deg2Rad;
                    pts.Add(c + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius);
                }
            }

            Corner(new Vector2(r.xMax - radius, r.yMin + radius), -90f);
            Corner(new Vector2(r.xMax - radius, r.yMax - radius), 0f);
            Corner(new Vector2(r.xMin + radius, r.yMax - radius), 90f);
            Corner(new Vector2(r.xMin + radius, r.yMin + radius), 180f);
            pts.Add(pts[0]);
            return pts.ToArray();
        }

        // ---- グリッド ----

        private static bool DrawGridPrefix(UnityEditor.Graphs.GraphGUI __instance, Rect gridRect, float zoomLevel)
        {
            if (!AnimatorGraphAccess.IsStateMachineGraphGUI(__instance) || !AnimatorExtensionSettings.WindowExtension)
                return true;
            if (!AnimatorExtensionSettings.GridVisible || Event.current.type != EventType.Repaint)
                return false;

            var gx = AnimatorExtensionSettings.GridX;
            var gy = AnimatorExtensionSettings.GridY;
            var major = AnimatorExtensionSettings.GridMajorEvery;
            var t = Mathf.InverseLerp(0.1f, 1f, zoomLevel);
            var minorColor = EditorGUIUtility.isProSkin ? new Color(0f, 0f, 0f, 0.18f) : new Color(0f, 0f, 0f, 0.1f);
            var majorColor = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.07f) : new Color(1f, 1f, 1f, 0.3f);

            ApplyWireMaterial?.Invoke();
            GL.PushMatrix();
            GL.Begin(GL.LINES);
            // 画面上 4px 未満の細線は描かない（ズームアウト時に塗りつぶしになるのを防ぐ）
            if (gx * zoomLevel >= 4f && gy * zoomLevel >= 4f)
                DrawGridLines(gridRect, gx, gy, Color.Lerp(Color.clear, minorColor, t));
            if (major > 0)
                DrawGridLines(gridRect, gx * major, gy * major, Color.Lerp(Color.clear, majorColor, Mathf.Max(0.5f, t)));
            GL.End();
            GL.PopMatrix();
            return false;
        }

        private static void DrawGridLines(Rect r, float sx, float sy, Color color)
        {
            GL.Color(color);
            for (var x = Mathf.Floor(r.xMin / sx) * sx; x < r.xMax; x += sx)
            {
                GL.Vertex(new Vector3(x, r.yMin));
                GL.Vertex(new Vector3(x, r.yMax));
            }

            for (var y = Mathf.Floor(r.yMin / sy) * sy; y < r.yMax; y += sy)
            {
                GL.Vertex(new Vector3(r.xMin, y));
                GL.Vertex(new Vector3(r.xMax, y));
            }
        }

        private static bool SnapPositionToGridPrefix(Rect position, ref Rect __result)
        {
            if (!_inStateMachineGraph || !AnimatorExtensionSettings.WindowExtension)
                return true;
            __result = SnapToGrid(position);
            return false;
        }

        /// <summary>現在のグリッド設定でノード位置をスナップする（スナップ無効時はそのまま）。</summary>
        internal static Rect SnapToGrid(Rect position)
        {
            if (!AnimatorExtensionSettings.WindowExtension || !AnimatorExtensionSettings.GridSnap)
                return position;
            var gx = AnimatorExtensionSettings.GridX;
            var gy = AnimatorExtensionSettings.GridY;
            position.x = Mathf.Round(position.x / gx) * gx;
            position.y = Mathf.Round(position.y / gy) * gy;
            return position;
        }

        internal static Vector2 SnapToGrid(Vector2 position) => SnapToGrid(new Rect(position, Vector2.zero)).position;

        /// <summary>最後に Animator グラフ上で観測したマウス位置（グラフ座標）。ショートカットはイベント外で呼ばれるため記録しておく。</summary>
        internal static bool TryGetLastGraphMousePosition(AnimatorStateMachine stateMachine, out Vector2 position)
        {
            position = _lastGraphMousePosition;
            return stateMachine != null && _lastGraphMouseStateMachine == stateMachine;
        }

        /// <summary>
        /// Ctrl+V の貼り付け位置（zero）だけを表示中グラフの画面中央へ差し替える。
        /// 右クリック Paste・Duplicate は非 zero を渡すのでそのまま通す。
        /// 中央に既存ステート／サブステートマシンがある場合は少しずらす。
        /// </summary>
        // Harmony は引数名で対応付ける。元メソッドは sm（stateMachine ではない）
        private static void PasteToStateMachineFromPasteboardPrefix(
            AnimatorStateMachine sm, ref Vector3 position)
        {
            if (position.sqrMagnitude > 0.01f)
                return;
            if (!AnimatorGraphAccess.TryGetVisibleGraphCenter(out var center))
                return;
            position = ResolveNonOverlappingPastePosition(sm, SnapToGrid(center));
        }

        /// <summary>Unity の Duplicate と同様、(40, 30) ずつずらしながら空き座標を探す。</summary>
        private static Vector2 ResolveNonOverlappingPastePosition(AnimatorStateMachine stateMachine, Vector2 desired)
        {
            if (stateMachine == null)
                return desired;

            const float epsilon = 0.5f;
            const int maxAttempts = 500;
            var offset = new Vector2(40f, 30f);
            var position = desired;

            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (!HasNodeAt(stateMachine, position, epsilon))
                    return SnapToGrid(position);
                position += offset;
            }

            return SnapToGrid(position);
        }

        private static bool HasNodeAt(AnimatorStateMachine stateMachine, Vector2 position, float epsilon)
        {
            foreach (var child in stateMachine.states)
            {
                if (child.state != null &&
                    Mathf.Abs(child.position.x - position.x) <= epsilon &&
                    Mathf.Abs(child.position.y - position.y) <= epsilon)
                    return true;
            }

            foreach (var child in stateMachine.stateMachines)
            {
                if (child.stateMachine != null &&
                    Mathf.Abs(child.position.x - position.x) <= epsilon &&
                    Mathf.Abs(child.position.y - position.y) <= epsilon)
                    return true;
            }

            return false;
        }
    }
}
