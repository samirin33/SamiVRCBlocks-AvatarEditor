using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Graphs;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウ（UnityEditor.Graphs の internal 型）へのアクセス。
    /// 型やメンバーが見つからない Unity バージョンでは null / false を返し、呼び出し側は従来動作へフォールバックする。
    /// </summary>
    internal static class AnimatorGraphAccess
    {
        private const string Ns = "UnityEditor.Graphs.AnimationStateMachine.";

        public static readonly Type ToolType = AccessTools.TypeByName("UnityEditor.Graphs.AnimatorControllerTool");
        public static readonly Type SmGraphType = AccessTools.TypeByName(Ns + "Graph");
        public static readonly Type SmGraphGUIType = AccessTools.TypeByName(Ns + "GraphGUI");
        public static readonly Type SmEdgeGUIType = AccessTools.TypeByName(Ns + "EdgeGUI");
        public static readonly Type StateNodeType = AccessTools.TypeByName(Ns + "StateNode");
        public static readonly Type StateMachineNodeType = AccessTools.TypeByName(Ns + "StateMachineNode");
        public static readonly Type AnyStateNodeType = AccessTools.TypeByName(Ns + "AnyStateNode");
        public static readonly Type EntryNodeType = AccessTools.TypeByName(Ns + "EntryNode");
        public static readonly Type ExitNodeType = AccessTools.TypeByName(Ns + "ExitNode");
        public static readonly Type ParameterViewType = AccessTools.TypeByName("UnityEditor.Graphs.ParameterControllerView");
        public static readonly Type LayerControllerViewType = AccessTools.TypeByName("UnityEditor.Graphs.LayerControllerView");

        public static readonly FieldInfo LayerListField = Field(LayerControllerViewType, "m_LayerList");
        public static readonly FieldInfo LayerHostField = Field(LayerControllerViewType, "m_Host");
        public static readonly PropertyInfo LayerSelectedIndexProp = Property(LayerControllerViewType, "selectedLayerIndex");
        public static readonly PropertyInfo HostControllerProp =
            Property(AccessTools.TypeByName("UnityEditor.Graphs.IAnimatorControllerEditor"), "animatorController");

        private static readonly FieldInfo ToolStaticField = Field(ToolType, "tool");
        private static readonly FieldInfo ToolSmGraphField = Field(ToolType, "stateMachineGraph");
        private static readonly FieldInfo ToolSmGraphGUIField = Field(ToolType, "stateMachineGraphGUI");
        private static readonly FieldInfo ToolBlendTreeGraphField = Field(ToolType, "blendTreeGraph");
        private static readonly FieldInfo ToolRightPanelField = Field(ToolType, "m_RightPanel");
        private static readonly FieldInfo ToolGraphUIField = Field(ToolType, "m_GraphUI");
        private static readonly FieldInfo ToolBreadCrumbsField = Field(ToolType, "m_BreadCrumbs");
        private static readonly PropertyInfo ToolControllerProp = Property(ToolType, "animatorController");
        private static readonly PropertyInfo ToolPreviewAnimatorProp = Property(ToolType, "previewAnimator");
        private static readonly PropertyInfo ToolLiveLinkProp = Property(ToolType, "liveLink");
        private static readonly PropertyInfo ToolLayerIndexProp = Property(ToolType, "selectedLayerIndex");
        private static readonly MethodInfo ToolRebuildGraphMethod = Method(ToolType, "RebuildGraph");
        private static readonly MethodInfo ToolOnInvalidateAnimatorControllerMethod = Method(ToolType, "OnInvalidateAnimatorController");
        private static readonly FieldInfo ToolParameterEditorField = Field(ToolType, "m_ParameterEditor");
        private static readonly MethodInfo ParameterViewResetUIMethod = Method(ParameterViewType, "ResetUI");
        private static readonly MethodInfo ToolBuildBreadCrumbsMethod = Method(ToolType, "BuildBreadCrumbsFromSMHierarchy");
        private static readonly MethodInfo ToolAddBreadCrumbMethod = Method(ToolType, "AddBreadCrumb", new[] { typeof(Object), typeof(bool) });
        private static readonly MethodInfo ToolStoreCurrentViewPositionMethod = Method(ToolType, "StoreCurrentViewPosition");
        private static readonly MethodInfo ToolCenterViewMethod = Method(ToolType, "CenterView");
        private static readonly MethodInfo ToolUpdateStateMachineSelectionMethod = Method(ToolType, "UpdateStateMachineSelection");
        private static readonly MethodInfo ToolUpdateGraphMethod = Method(ToolType, "UpdateGraph");

        private static readonly FieldInfo ToolPanManipulatorField = Field(ToolType, "m_PanManipulator");
        private static readonly FieldInfo PanActiveField = Field(ToolPanManipulatorField?.FieldType, "m_Active");
        private static readonly PropertyInfo PanTargetProp = Property(ToolPanManipulatorField?.FieldType, "target");

        private static readonly FieldInfo StateNodeStateField = Field(StateNodeType, "state");
        private static readonly FieldInfo StateMachineNodeSmField = Field(StateMachineNodeType, "stateMachine");
        private static readonly PropertyInfo SelectionObjectProp = Property(AccessTools.TypeByName(Ns + "Node"), "selectionObject");
        private static readonly PropertyInfo SmGraphActiveSmProp = Property(SmGraphType, "activeStateMachine");
        private static readonly FieldInfo SmGraphRootSmField = Field(SmGraphType, "rootStateMachine");
        private static readonly MethodInfo FindNodeByStateMethod = Method(SmGraphType, "FindNode", new[] { typeof(AnimatorState) });
        private static readonly MethodInfo FindNodeBySmMethod = Method(SmGraphType, "FindNode", new[] { typeof(AnimatorStateMachine) });

        private static PropertyInfo _breadCrumbTargetProp;

        private static FieldInfo Field(Type type, string name) => type != null ? AccessTools.Field(type, name) : null;

        private static PropertyInfo Property(Type type, string name) => type != null ? AccessTools.Property(type, name) : null;

        private static MethodInfo Method(Type type, string name, Type[] parameters = null) =>
            type != null ? AccessTools.Method(type, name, parameters) : null;

        public static EditorWindow Tool => ToolStaticField?.GetValue(null) as EditorWindow;

        /// <summary>開いている Animator ウィンドウ（<see cref="Tool"/>）のフィールド / プロパティの値。ウィンドウやメンバーが無ければ null。</summary>
        private static object GetToolMember(MemberInfo member)
        {
            var tool = Tool;
            if (tool == null)
                return null;
            return member switch
            {
                FieldInfo f => f.GetValue(tool),
                PropertyInfo p => p.GetValue(tool),
                _ => null,
            };
        }

        private static bool TrySetToolProperty(PropertyInfo prop, object value)
        {
            var tool = Tool;
            if (tool == null || prop == null)
                return false;
            try
            {
                prop.SetValue(tool, value);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Unity 標準の PanManipulator（Alt+左 / 中 / 右ドラッグでパン）が開始済みなら強制的に終了する。
        /// 自前で Alt+クリックを処理して GUIUtility.hotControl を取ると、IMGUIContainer がマウスキャプチャを奪い、
        /// PanManipulator 側が MouseUp を受け取れず m_Active が残ってマウス移動だけでパンし続けるため。
        /// </summary>
        public static void CancelPan()
        {
            if (PanActiveField == null)
                return;
            try
            {
                var pan = GetToolMember(ToolPanManipulatorField);
                if (pan == null || !(PanActiveField.GetValue(pan) is bool active) || !active)
                    return;
                PanActiveField.SetValue(pan, false);
                if (PanTargetProp?.GetValue(pan) is VisualElement target && target.HasMouseCapture())
                    target.ReleaseMouse();
            }
            catch (Exception)
            {
                // 内部実装が変わった Unity バージョンでは従来動作のまま
            }
        }

        public static UnityEditor.Graphs.Graph StateMachineGraph => GetToolMember(ToolSmGraphField) as UnityEditor.Graphs.Graph;

        public static UnityEditor.Graphs.GraphGUI StateMachineGraphGUI => GetToolMember(ToolSmGraphGUIField) as UnityEditor.Graphs.GraphGUI;

        /// <summary>
        /// 開いている Animator のコントローラー。破棄済み参照は Unity の == null で弾く（?. や is {} では検知できない）。
        /// </summary>
        public static AnimatorController ActiveController
        {
            get
            {
                var c = GetToolMember(ToolControllerProp) as AnimatorController;
                return c != null ? c : null;
            }
        }

        /// <summary>
        /// 開いている Animator ウィンドウの編集中コントローラー。
        /// 静的な tool はフォーカス時にしか更新されないため、未設定なら開いているウィンドウを総当たりする。
        /// </summary>
        public static AnimatorController EditingController
        {
            get
            {
                if (ActiveController is { } active)
                    return active;
                if (ToolType == null || ToolControllerProp == null)
                    return null;
                foreach (var w in Resources.FindObjectsOfTypeAll(ToolType))
                {
                    if (w != null && ToolControllerProp.GetValue(w) is AnimatorController c)
                        return c;
                }

                return null;
            }
        }

        public static int SelectedLayerIndex => GetToolMember(ToolLayerIndexProp) is int i ? i : 0;

        public static Animator PreviewAnimator => GetToolMember(ToolPreviewAnimatorProp) as Animator;

        public static bool LiveLink => GetToolMember(ToolLiveLinkProp) is bool b && b;

        public static AnimatorStateMachine ActiveStateMachine =>
            StateMachineGraph is { } g ? SmGraphActiveSmProp?.GetValue(g) as AnimatorStateMachine : null;

        public static AnimatorStateMachine RootStateMachine =>
            StateMachineGraph is { } g ? SmGraphRootSmField?.GetValue(g) as AnimatorStateMachine : null;

        /// <summary>表示中のレイヤーでのステートの Motion（同期レイヤーなら上書きされた Motion）。</summary>
        public static Motion GetEffectiveMotion(AnimatorState state)
        {
            var controller = ActiveController;
            var layer = SelectedLayerIndex;
            return controller != null && layer >= 0 && layer < controller.layers.Length
                ? controller.GetStateEffectiveMotion(state, layer)
                : state.motion;
        }

        /// <summary>
        /// グラフ座標（ノードの position と同じ空間）の矩形を、ズーム・パンを含めたスクリーン座標へ変換する。
        /// ズームとパンは m_GraphUI（IMGUIContainer）の transform で掛かっているため、IMGUI 側の座標変換ではなく UI Toolkit の変換を使う。
        /// </summary>
        public static bool TryGraphRectToScreen(Rect graphRect, out Rect screenRect)
        {
            screenRect = default;
            var tool = Tool;
            if (tool == null || ToolGraphUIField?.GetValue(tool) is not VisualElement graphUi)
                return false;
            var min = graphUi.LocalToWorld(graphRect.min);
            var max = graphUi.LocalToWorld(graphRect.max);
            var origin = tool.position.position;
            screenRect = Rect.MinMaxRect(origin.x + min.x, origin.y + min.y, origin.x + max.x, origin.y + max.y);
            return true;
        }

        /// <summary>
        /// 表示中グラフの画面中央を、ノード position / IMGUI の mousePosition と同じグラフ座標で返す。
        /// Graph レイアウトの可視矩形中央を、ズーム・パン込みの m_GraphUI ローカル座標へ変換する。
        /// </summary>
        public static bool TryGetVisibleGraphCenter(out Vector2 position)
        {
            position = default;
            var tool = Tool;
            if (tool == null || ToolGraphUIField?.GetValue(tool) is not VisualElement graphUi)
                return false;
            var layout = graphUi.parent;
            if (layout == null)
                return false;
            position = graphUi.WorldToLocal(layout.worldBound.center);
            return true;
        }

        /// <summary>グラフ領域（ツールバー・下部バーを含む）を収める右ペイン。</summary>
        public static VisualElement RightPanel => GetToolMember(ToolRightPanelField) as VisualElement;

        /// <summary>ズーム / パンの変形がかかる m_GraphUI を収める「Graph」レイアウト。</summary>
        public static VisualElement GraphLayout => GetToolMember(ToolGraphUIField) is VisualElement graphUi ? graphUi.parent : null;

        private static IList BreadCrumbs => GetToolMember(ToolBreadCrumbsField) as IList;

        private static object GetBreadCrumbTarget(object crumb)
        {
            if (crumb == null)
                return null;
            _breadCrumbTargetProp ??= AccessTools.Property(crumb.GetType(), "target");
            return _breadCrumbTargetProp?.GetValue(crumb);
        }

        /// <summary>
        /// Animator ウィンドウが BlendTree のグラフを表示中ならそのルート BlendTree、それ以外（ステートマシン表示など）は null。
        /// 表示対象はパンくずの末尾で決まる（BlendTree ステート、または入れ子の BlendTree）。
        /// </summary>
        public static BlendTree CurrentBlendTreeRoot
        {
            get
            {
                var crumbs = BreadCrumbs;
                if (crumbs == null || crumbs.Count == 0)
                    return null;
                try
                {
                    switch (GetBreadCrumbTarget(crumbs[crumbs.Count - 1]))
                    {
                        case BlendTree bt:
                            return bt;
                        case AnimatorState state:
                            return GetEffectiveMotion(state) as BlendTree;
                    }
                }
                catch (Exception)
                {
                    // パンくず再構築中など。次の描画で取り直す
                }

                return null;
            }
        }

        /// <summary>
        /// BlendTree グラフのノード構成を捨てる。次に BlendTree グラフが描かれるとき、標準の更新処理が現在の BlendTree から作り直す。
        /// グラフを描かない間に BlendTree の中身を書き換えたあと、古いノードが残らないようにするために使う。
        /// </summary>
        public static void ResetBlendTreeGraph()
        {
            if (ToolBlendTreeGraphField == null)
                return;
            try
            {
                var graph = GetToolMember(ToolBlendTreeGraphField);
                if (graph != null)
                    AccessTools.Property(graph.GetType(), "rootBlendTree")?.SetValue(graph, null);
            }
            catch (Exception)
            {
                // 内部実装が変わった Unity バージョンでは、グラフ表示へ戻ったときに再構築されないだけ
            }
        }

        public static bool IsStateMachineGraphGUI(object graphGUI) =>
            graphGUI != null && SmGraphGUIType != null && SmGraphGUIType.IsInstanceOfType(graphGUI);

        private static bool IsNodeOfType(UnityEditor.Graphs.Node n, Type type) => n != null && type != null && type.IsInstanceOfType(n);

        public static bool IsStateNode(UnityEditor.Graphs.Node n) => IsNodeOfType(n, StateNodeType);
        public static bool IsStateMachineNode(UnityEditor.Graphs.Node n) => IsNodeOfType(n, StateMachineNodeType);
        public static bool IsAnyStateNode(UnityEditor.Graphs.Node n) => IsNodeOfType(n, AnyStateNodeType);
        public static bool IsEntryNode(UnityEditor.Graphs.Node n) => IsNodeOfType(n, EntryNodeType);
        public static bool IsExitNode(UnityEditor.Graphs.Node n) => IsNodeOfType(n, ExitNodeType);

        public static AnimatorState GetState(UnityEditor.Graphs.Node n) =>
            IsStateNode(n) ? StateNodeStateField?.GetValue(n) as AnimatorState : null;

        public static AnimatorStateMachine GetStateMachine(UnityEditor.Graphs.Node n) =>
            IsStateMachineNode(n) ? StateMachineNodeSmField?.GetValue(n) as AnimatorStateMachine : null;

        public static Object GetSelectionObject(UnityEditor.Graphs.Node n) =>
            n != null ? SelectionObjectProp?.GetValue(n) as Object : null;

        public static UnityEditor.Graphs.Node FindNode(Object target)
        {
            var graph = StateMachineGraph;
            if (graph == null || target == null)
                return null;
            try
            {
                switch (target)
                {
                    case AnimatorState st when FindNodeByStateMethod != null:
                        return FindNodeByStateMethod.Invoke(graph, new object[] { st }) as UnityEditor.Graphs.Node;
                    case AnimatorStateMachine sm when FindNodeBySmMethod != null:
                        return FindNodeBySmMethod.Invoke(graph, new object[] { sm }) as UnityEditor.Graphs.Node;
                }
            }
            catch (Exception)
            {
                // グラフ再構築中は内部辞書が無効になっていることがある
            }

            return null;
        }

        public static UnityEditor.Graphs.Node FindNodeOfType(Type nodeType)
        {
            var graph = StateMachineGraph;
            if (graph == null || nodeType == null)
                return null;
            return graph.nodes.FirstOrDefault(nodeType.IsInstanceOfType);
        }

        public static void RebuildGraph(bool updateSelection = false)
        {
            var tool = Tool;
            if (tool == null || ToolRebuildGraphMethod == null)
                return;
            try
            {
                var ps = ToolRebuildGraphMethod.GetParameters();
                object[] args = null;
                if (ps.Length == 1)
                    args = new object[] { updateSelection };
                else if (ps.Length > 1)
                    args = ps.Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
                ToolRebuildGraphMethod.Invoke(tool, args);
            }
            catch (Exception)
            {
                // Animator ウィンドウのクローズ直後などは失敗しても次の描画で再構築される
            }

            tool.Repaint();
        }

        /// <summary>
        /// パラメーター変更後に Unity 側へ伝える更新範囲。
        /// 新規作成中にグラフ／インスペクタまで即時リビルドするとリネームフォーカスやレイアウトが崩れるため、
        /// 自動更新は <see cref="ParameterList"/> を即時、重い処理は <see cref="NotifyParameterDataChanged"/> で遅延する。
        /// </summary>
        [Flags]
        public enum ParameterRefreshKind
        {
            None = 0,
            /// <summary>Unity 標準 Parameters 一覧（ReorderableList / 検索ツリー）。</summary>
            ParameterList = 1 << 0,
            /// <summary>ステートマシン／BlendTree グラフ（辺ラベルのパラメーター名など）。</summary>
            Graph = 1 << 1,
            /// <summary>遷移インスペクタや Parameter Driver など外部表示。</summary>
            Inspectors = 1 << 2,
            All = ParameterList | Graph | Inspectors,
        }

        private static ParameterRefreshKind _pendingParameterRefresh;
        private static bool _parameterRefreshScheduled;

        /// <summary>
        /// パラメーターデータ変更を通知する。一覧キャッシュは即時、グラフ／インスペクタは delayCall でまとめて実行する。
        /// </summary>
        public static void NotifyParameterDataChanged(ParameterRefreshKind kind)
        {
            if (kind == ParameterRefreshKind.None)
                return;

            if ((kind & ParameterRefreshKind.ParameterList) != 0)
                RefreshParameterListCache();

            var deferred = kind & (ParameterRefreshKind.Graph | ParameterRefreshKind.Inspectors | ParameterRefreshKind.ParameterList);
            if (deferred == ParameterRefreshKind.None)
                return;

            _pendingParameterRefresh |= deferred;
            if (_parameterRefreshScheduled)
                return;
            _parameterRefreshScheduled = true;
            EditorApplication.delayCall += FlushPendingParameterRefresh;
        }

        /// <summary>再読み込みボタン用。保留中の遅延更新も含め、一覧・グラフ・インスペクタを今すぐ捨て直す。</summary>
        public static void ReloadParameterCaches()
        {
            _pendingParameterRefresh = ParameterRefreshKind.None;
            _parameterRefreshScheduled = false;
            ApplyParameterRefresh(ParameterRefreshKind.All);
        }

        /// <summary>互換用。遅延付きの全更新（一覧即時 + グラフ／インスペクタ遅延）。</summary>
        public static void InvalidateAfterParameterChange() =>
            NotifyParameterDataChanged(ParameterRefreshKind.All);

        private static void FlushPendingParameterRefresh()
        {
            _parameterRefreshScheduled = false;
            var kind = _pendingParameterRefresh;
            _pendingParameterRefresh = ParameterRefreshKind.None;
            if (kind != ParameterRefreshKind.None)
                ApplyParameterRefresh(kind);
        }

        private static void ApplyParameterRefresh(ParameterRefreshKind kind)
        {
            if ((kind & ParameterRefreshKind.ParameterList) != 0)
                RefreshParameterListCache();

            if ((kind & ParameterRefreshKind.Graph) != 0)
            {
                try
                {
                    ToolOnInvalidateAnimatorControllerMethod?.Invoke(Tool, null);
                }
                catch (Exception)
                {
                    // ウィンドウ破棄直後などは次の描画に任せる
                }

                RebuildGraph();
            }

            if ((kind & ParameterRefreshKind.Inspectors) != 0)
            {
                // Behaviour 用にキャッシュされた AvatarParameterDriverEditor の候補配列を先に更新してから、
                // 遷移インスペクタ等の ForceRebuild を走らせる（拡張インスペクタは Editor を破棄しない）。
                VRCParameterDriverPickerPatch.RefreshOpenEditors();
                AnimatorTransitionPasteboard.NotifyTransitionsChanged();
            }

            RepaintTool();
        }

        /// <summary>
        /// Unity 標準 Parameters 一覧の <c>m_ParameterList</c> / 検索ツリーだけを作り直す。
        /// <c>OnInvalidateAnimatorController</c> は今のタブの SubEditor にしか ResetUI しないため、
        /// Parameters 側は <c>m_ParameterEditor</c> へ明示的に呼ぶ。
        /// </summary>
        public static void RefreshParameterListCache()
        {
            var tool = Tool;
            if (tool == null || ToolParameterEditorField == null || ParameterViewResetUIMethod == null)
                return;
            try
            {
                var parameterEditor = ToolParameterEditorField.GetValue(tool);
                if (parameterEditor != null)
                    ParameterViewResetUIMethod.Invoke(parameterEditor, null);
            }
            catch (Exception)
            {
                // ParameterControllerView が未生成なら、次回 Parameters タブ表示時に作られる
            }
        }

        public static void RepaintTool()
        {
            var tool = Tool;
            if (tool != null)
                tool.Repaint();
        }

        /// <summary>
        /// Unity 標準の「Make Transition」と同じく、ノードからマウスへ伸びる矢印のドラッグを開始する。
        /// 以降のクリック先ノードで遷移が作られる（背景クリック / Esc でキャンセル）。
        /// </summary>
        public static bool TryBeginTransitionDrag(UnityEditor.Graphs.Node fromNode, bool fromShortcut = false)
        {
            ShortcutDragPending = false;
            var graphGUI = StateMachineGraphGUI;
            if (graphGUI == null || fromNode == null)
                return false;
            var slot = fromNode.outputSlots.FirstOrDefault();
            var edgeGUI = graphGUI.edgeGUI;
            if (slot == null || edgeGUI == null)
                return false;
            try
            {
                edgeGUI.BeginSlotDragging(slot, true, false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] トランジションのドラッグ開始に失敗しました ({ex.GetType().Name}: {ex.Message})");
                return false;
            }

            ShortcutDragPending = fromShortcut;
            var tool = Tool;
            if (tool != null)
            {
                tool.Focus();
                tool.Repaint();
            }

            return true;
        }

        /// <summary>ショートカットで開始した矢印ドラッグが未確定か（確定時に選択を遷移先へ移す）。</summary>
        public static bool ShortcutDragPending { get; set; }

        /// <summary>遷移先未確定のドラッグ中エッジがあるか。</summary>
        public static bool IsDraggingEdge(UnityEditor.Graphs.Graph graph) =>
            graph != null && graph.edges.Any(e => e != null && e.toSlot == null);

        /// <summary>選択中が Entry / Any State ノード 1 つなら、そこから矢印ドラッグを開始する。</summary>
        public static bool TryBeginTransitionDragFromSelectedSpecialNode()
        {
            var selection = GetGraphSelection();
            if (selection == null || selection.Count != 1 || selection[0] is not UnityEditor.Graphs.Node node)
                return false;
            if (!IsEntryNode(node) && !IsAnyStateNode(node))
                return false;
            return TryBeginTransitionDrag(node, fromShortcut: true);
        }

        public static IList GetGraphSelection()
        {
            var graphGUI = StateMachineGraphGUI;
            return graphGUI != null ? graphGUI.selection : null;
        }

        /// <summary>指定レイヤー・ステートマシン階層を Animator ウィンドウに表示し、ノード位置を中央へ寄せる。</summary>
        /// <param name="focusWindow">true なら Animator ウィンドウへフォーカスする。Play 復元でフォーカスしたくない場合は false。</param>
        public static bool TryNavigateTo(int layerIndex, IList<AnimatorStateMachine> hierarchy, Vector2? focus, bool focusWindow = true)
        {
            var tool = Tool;
            if (tool == null || ToolLayerIndexProp == null)
                return false;
            try
            {
                ToolLayerIndexProp.SetValue(tool, layerIndex);
                if (hierarchy != null && hierarchy.Count > 0 && ToolBuildBreadCrumbsMethod != null)
                    ToolBuildBreadCrumbsMethod.Invoke(tool, new object[] { hierarchy });
                RebuildGraph();
                if (focus.HasValue && StateMachineGraphGUI is { } gui)
                    gui.CenterGraph(focus.Value);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] Animator ウィンドウの表示切替に失敗しました ({ex.GetType().Name}: {ex.Message})");
                return false;
            }

            if (focusWindow)
                tool.Focus();
            tool.Repaint();
            return true;
        }

        /// <summary>Animator ウィンドウのパンくず target を先頭から順に返す。</summary>
        public static List<Object> GetBreadCrumbTargets()
        {
            var result = new List<Object>();
            var crumbs = BreadCrumbs;
            if (crumbs == null)
                return result;
            try
            {
                foreach (var crumb in crumbs)
                {
                    if (GetBreadCrumbTarget(crumb) is Object target)
                        result.Add(target);
                }
            }
            catch (Exception)
            {
                // パンくず再構築中
            }

            return result;
        }

        public static bool TrySetAnimatorController(AnimatorController controller)
        {
            var tool = Tool;
            if (tool == null || ToolControllerProp == null || controller == null)
                return false;
            try
            {
                ToolControllerProp.SetValue(tool, controller);
                RebuildGraph();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorController の切替に失敗しました ({ex.GetType().Name}: {ex.Message})");
                return false;
            }
        }

        public static bool TrySetPreviewAnimator(Animator animator) => TrySetToolProperty(ToolPreviewAnimatorProp, animator);

        public static bool TryAddBreadCrumb(Object target, bool updateViewPosition = false)
        {
            var tool = Tool;
            if (tool == null || ToolAddBreadCrumbMethod == null || target == null)
                return false;
            try
            {
                ToolAddBreadCrumbMethod.Invoke(tool, new object[] { target, updateViewPosition });
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] パンくず追加に失敗しました ({ex.GetType().Name}: {ex.Message})");
                return false;
            }
        }

        /// <summary>
        /// 表示中パンくず末尾の対象について、現在のパン / ズームを Unity 内蔵の ViewTransform キャッシュへ書き込む。
        /// レイヤー切替前などに呼び、戻ってきたときに <see cref="CenterView"/> で復元できるようにする。
        /// </summary>
        public static void StoreCurrentViewPosition()
        {
            var tool = Tool;
            if (tool == null || ToolStoreCurrentViewPositionMethod == null)
                return;
            try
            {
                ToolStoreCurrentViewPositionMethod.Invoke(tool, null);
            }
            catch (Exception)
            {
                // 内部実装差やウィンドウ閉鎖直後は無視
            }
        }

        /// <summary>
        /// パンくず末尾の対象に紐づく保存済みパン / ズームを復元する。未保存ならグラフ全体を中央へ。
        /// </summary>
        public static void CenterView()
        {
            var tool = Tool;
            if (tool == null || ToolCenterViewMethod == null)
                return;
            try
            {
                ToolCenterViewMethod.Invoke(tool, null);
            }
            catch (Exception)
            {
                // 同上
            }
        }

        /// <summary>
        /// パンくず末尾が StateMachine のとき、グラフの active / parent / root をそれに合わせる。
        /// BlendTree（ステート）を積む前に呼び、レイヤー切替後の空グラフを防ぐ。
        /// </summary>
        public static void UpdateStateMachineSelection()
        {
            var tool = Tool;
            if (tool == null || ToolUpdateStateMachineSelectionMethod == null)
                return;
            try
            {
                ToolUpdateStateMachineSelectionMethod.Invoke(tool, null);
            }
            catch (Exception)
            {
                // 同上
            }
        }

        /// <summary>
        /// パンくず末尾に応じて StateMachine グラフ / BlendTree グラフへ切り替える。
        /// ステートや BlendTree をパンくずに足したあとに呼ぶ。
        /// </summary>
        public static void UpdateGraph()
        {
            var tool = Tool;
            if (tool == null || ToolUpdateGraphMethod == null)
                return;
            try
            {
                ToolUpdateGraphMethod.Invoke(tool, null);
            }
            catch (Exception)
            {
                // 同上
            }
        }

        /// <summary>ステートマシン階層だけでパンくずを組み直し、末尾の ViewTransform を当てる。</summary>
        public static bool TryBuildBreadCrumbsFromSMHierarchy(IList<AnimatorStateMachine> hierarchy)
        {
            var tool = Tool;
            if (tool == null || ToolBuildBreadCrumbsMethod == null || hierarchy == null || hierarchy.Count == 0)
                return false;
            try
            {
                ToolBuildBreadCrumbsMethod.Invoke(tool, new object[] { hierarchy });
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] パンくず再構築に失敗しました ({ex.GetType().Name}: {ex.Message})");
                return false;
            }
        }

        public static bool TrySetSelectedLayerIndex(int layerIndex) => TrySetToolProperty(ToolLayerIndexProp, layerIndex);
    }
}
