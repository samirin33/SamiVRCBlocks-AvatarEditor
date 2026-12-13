using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Graphs;
using UnityEngine;
using GraphNode = UnityEditor.Graphs.Node;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>グラフ上の操作（ステート名の再クリック変更・Alt 操作・遷移条件のコピー / ペースト・サブステートマシンへの移動）。</summary>
    internal static partial class AnimatorGraphPatch
    {
        // ---- ステート名の再クリックで名前変更 ----

        // ノードスタイル（flow node 0）は上端から 29px の padding と -22px のオフセットで、ステート名を 7px の位置に中央揃えで描く
        private const float StateTitleTop = 7f;
        private const float StateTitleTextHeight = 16f;
        // 入力欄はラベルの行より上下に 1px ずつ広げ、左右はノードの枠に掛からないよう内側に寄せる
        private const float StateTitleFieldPadding = 1f;
        private const float StateTitleFieldInset = 4f;

        /// <summary>この間隔内に 2 回目のクリックが来たらダブルクリックとみなし、名前変更は始めない（Windows の既定のダブルクリック間隔）。</summary>
        private const double StateRenameDelay = 0.5;

        private static AnimatorState _pendingRenameState;
        private static GraphNode _pendingRenameNode;
        private static AnimatorStateMachine _pendingRenameStateMachine;
        private static double _pendingRenameArmedAt;

        /// <summary>
        /// すでに選択中のステートのステート名の部分をもう一度クリックしたら、名前変更の入力を開く。
        /// クリックそのものは何も横取りしない（ダブルクリックによる BlendTree の展開などを邪魔しない）。
        /// ダブルクリック・ドラッグ・別の場所のクリックが続いたら取り消し、何も起きなければ <see cref="StateRenameDelay"/> 秒後に開く。
        /// </summary>
        private static void HandleStateTitleClick(GraphNode node, UnityEditor.Graphs.GraphGUI gui)
        {
            var e = Event.current;
            if (e.type != EventType.MouseDown || e.button != 0 || e.clickCount != 1)
                return;
            if (e.alt || e.shift || e.control || e.command)
                return;
            if (gui == null || !AnimatorGraphAccess.IsStateMachineGraphGUI(gui))
                return;
            var state = AnimatorGraphAccess.GetState(node);
            if (state == null)
                return;
            // このクリックで選択が変わる前（OnGraphGUIPrefix で取った選択）から、このステートだけが選ばれていること
            if (SelectedNodes.Count != 1 || !SelectedNodes.Contains(node))
                return;
            var label = new Rect(0f, StateTitleTop - StateTitleFieldPadding, node.position.width, StateTitleTextHeight + StateTitleFieldPadding * 2f);
            if (!label.Contains(e.mousePosition))
                return;

            _pendingRenameState = state;
            _pendingRenameNode = node;
            _pendingRenameStateMachine = AnimatorGraphAccess.ActiveStateMachine;
            _pendingRenameArmedAt = EditorApplication.timeSinceStartup;
            EditorApplication.update -= TickPendingStateRename;
            EditorApplication.update += TickPendingStateRename;
        }

        private static void CancelPendingStateRename()
        {
            _pendingRenameState = null;
            _pendingRenameNode = null;
            _pendingRenameStateMachine = null;
            EditorApplication.update -= TickPendingStateRename;
        }

        private static void TickPendingStateRename()
        {
            if (_pendingRenameState == null)
            {
                EditorApplication.update -= TickPendingStateRename;
                return;
            }

            if (EditorApplication.timeSinceStartup - _pendingRenameArmedAt < StateRenameDelay)
                return;

            var state = _pendingRenameState;
            var node = _pendingRenameNode;
            var stateMachine = _pendingRenameStateMachine;
            CancelPendingStateRename();

            // 待っている間に表示階層やレイヤー、選択が変わっていたら開かない
            if (node == null || state == null || AnimatorGraphAccess.ActiveStateMachine != stateMachine)
                return;
            if (Selection.objects.Length != 1 || Selection.activeObject != state)
                return;

            var field = new Rect(
                node.position.x + StateTitleFieldInset,
                node.position.y + StateTitleTop - StateTitleFieldPadding,
                node.position.width - StateTitleFieldInset * 2f,
                StateTitleTextHeight + StateTitleFieldPadding * 2f);
            if (!AnimatorGraphAccess.TryGraphRectToScreen(field, out var screenRect))
                return;

            // 画面上の大きさ ÷ グラフ上の大きさ = ズーム倍率。入力欄の文字もこの倍率で拡縮して、元のラベルと同じ大きさに見せる
            var zoom = field.width > 0f ? screenRect.width / field.width : 1f;
            AnimatorStateRenameWindow.Open(state, screenRect, zoom);
        }

        // ---- Alt 操作（クリックで色 / ドラッグでカーブ） ----

        private enum AltMode { None, NodeClick, EdgeCurve }

        private static AltMode _altMode;
        private static GraphNode _altNode;
        private static Edge _altEdge;
        private static string _altEdgeKey;
        private static Vector2 _altDownPosition;
        private static Vector2 _altDownScreenPosition;
        private static bool _altMoved;
        private static int _altControlId;
        private static bool _altCurveUndoScope;

        private static void HandleAltInteraction(UnityEditor.Graphs.GraphGUI gui, Event e)
        {
            switch (e.type)
            {
                case EventType.MouseDown when e.button == 0 && e.alt && _altMode == AltMode.None:
                    {
                        var node = FindNodeAt(gui, e.mousePosition);
                        if (node != null)
                        {
                            if (!AnimatorGraphAccess.IsStateNode(node) && !AnimatorGraphAccess.IsStateMachineNode(node))
                                return;
                            _altMode = AltMode.NodeClick;
                            _altNode = node;
                        }
                        else
                        {
                            var edge = FindEdgeAt(gui, e.mousePosition, false);
                            var key = edge != null ? GetEdgeKey(edge) : null;
                            if (key == null)
                                return;
                            _altMode = AltMode.EdgeCurve;
                            _altEdge = edge;
                            _altEdgeKey = key;
                            // ドラッグ中の変更を 1 つの Undo ステップにまとめる
                            AnimatorPersonalSettings.BeginUndoScope("Change Animator Transition Curve");
                            _altCurveUndoScope = true;
                        }

                        _altDownPosition = e.mousePosition;
                        _altDownScreenPosition = GUIUtility.GUIToScreenPoint(e.mousePosition);
                        _altMoved = false;
                        // Unity 標準の Alt+ドラッグ パンはこの MouseDown より先に開始済み。自前処理と競合するので止める
                        AnimatorGraphAccess.CancelPan();
                        _altControlId = GUIUtility.GetControlID(FocusType.Passive);
                        GUIUtility.hotControl = _altControlId;
                        e.Use();
                        break;
                    }
                case EventType.MouseMove when _altMode != AltMode.None:
                    // ボタンを離したのに MouseUp を受け取れなかった場合（ウィンドウ外・フォーカス喪失など）の後始末
                    EndAltInteraction();
                    AnimatorGraphAccess.CancelPan();
                    break;
                case EventType.MouseDrag when _altMode != AltMode.None:
                    {
                        AnimatorGraphAccess.CancelPan();
                        if ((e.mousePosition - _altDownPosition).sqrMagnitude > 16f)
                            _altMoved = true;
                        if (_altMode == AltMode.EdgeCurve && _altMoved && _altEdge?.fromSlot != null && _altEdge.toSlot != null)
                        {
                            GetEdgePoints(_altEdge, gui.zoomLevel, out var p0, out var p1, out _);
                            var offset = e.mousePosition - (Vector2)((p0 + p1) * 0.5f);
                            AnimatorPersonalSettings.SetCurve(_altEdgeKey, offset.magnitude < 8f ? (Vector2?)null : offset, save: false);
                            AnimatorGraphAccess.RepaintTool();
                        }

                        e.Use();
                        break;
                    }
                case EventType.MouseUp when _altMode != AltMode.None:
                    {
                        var mode = _altMode;
                        _altMode = AltMode.None;
                        GUIUtility.hotControl = 0;
                        _altControlId = 0;
                        AnimatorGraphAccess.CancelPan();
                        if (mode == AltMode.NodeClick && !_altMoved)
                            OpenNodeColorPicker(gui, _altNode, _altDownScreenPosition);
                        else if (mode == AltMode.EdgeCurve)
                        {
                            // 動かさずに Alt+クリックしたらカーブを戻す
                            if (!_altMoved)
                                AnimatorPersonalSettings.SetCurve(_altEdgeKey, null, save: false);
                            EndAltCurveUndoScope();
                            AnimatorPersonalSettings.Save();
                            AnimatorGraphAccess.RepaintTool();
                        }

                        ClearAltTargets();
                        e.Use();
                        break;
                    }
            }
        }

        private static void ClearAltTargets()
        {
            _altNode = null;
            _altEdge = null;
            _altEdgeKey = null;
        }

        private static void EndAltCurveUndoScope()
        {
            if (!_altCurveUndoScope)
                return;
            _altCurveUndoScope = false;
            AnimatorPersonalSettings.EndUndoScope();
        }

        /// <summary>MouseUp を受け取れないまま Alt 操作が残ったときの状態リセット。</summary>
        private static void EndAltInteraction()
        {
            EndAltCurveUndoScope();
            if (_altMode == AltMode.EdgeCurve)
                AnimatorPersonalSettings.Save();
            _altMode = AltMode.None;
            ClearAltTargets();
            if (_altControlId != 0 && GUIUtility.hotControl == _altControlId)
                GUIUtility.hotControl = 0;
            _altControlId = 0;
        }

        private static GraphNode FindNodeAt(UnityEditor.Graphs.GraphGUI gui, Vector2 position)
        {
            var nodes = gui.graph?.nodes;
            if (nodes == null)
                return null;
            for (var i = nodes.Count - 1; i >= 0; i--)
            {
                var n = nodes[i];
                if (n != null && n.position.Contains(position))
                    return n;
            }

            return null;
        }

        private static void OpenNodeColorPicker(UnityEditor.Graphs.GraphGUI gui, GraphNode clicked, Vector2 screenPosition)
        {
            var targets = new List<Object>();
            void Add(GraphNode n)
            {
                var o = GetNodeObject(n);
                if (o != null && !targets.Contains(o))
                    targets.Add(o);
            }

            if (gui.selection.Contains(clicked))
            {
                foreach (var n in gui.selection)
                    Add(n);
            }
            else
                Add(clicked);

            if (targets.Count == 0)
                return;
            AnimatorColorPickerWindow.ShowForObjects(screenPosition, targets, AnimatorGraphAccess.RepaintTool);
        }

        // ---- 遷移条件のコピー / ペースト（Ctrl+C / Ctrl+V） ----

        private static void HandleTransitionCopyPaste(UnityEditor.Graphs.GraphGUI gui, Event e)
        {
            if (e.type != EventType.ValidateCommand && e.type != EventType.ExecuteCommand)
                return;
            if (e.commandName != "Copy" && e.commandName != "Paste")
                return;
            if (gui.selection.Count > 0 || gui.edgeGUI?.edgeSelection == null || gui.edgeGUI.edgeSelection.Count == 0)
                return;
            var transitions = Selection.objects.OfType<AnimatorTransitionBase>().ToList();
            if (transitions.Count == 0)
                return;

            var isCopy = e.commandName == "Copy";
            if (!isCopy && !AnimatorTransitionPasteboard.HasData)
                return;
            e.Use();
            if (e.type == EventType.ValidateCommand)
                return;

            if (isCopy)
                AnimatorTransitionPasteboard.Copy(transitions[0]);
            else
                AnimatorTransitionPasteboard.Paste(transitions, conditions: true, settings: false);
        }

        // ---- サブステート内デフォルト（ステート右クリック） ----

        /// <summary>
        /// StateNode.NodeUI が ContextClick を処理する直前に立て、
        /// 続く <see cref="GenericMenu.ShowAsContext"/> でメニュー項目を足すための対象ステート。
        /// </summary>
        private static AnimatorState _pendingSubStateDefaultMenuState;

        private static void ArmSubStateDefaultContextMenu(GraphNode node)
        {
            _pendingSubStateDefaultMenuState = null;
            if (!AnimatorExtensionSettings.WindowExtension)
                return;
            var e = Event.current;
            // Unity の StateNode 右クリックは ContextClick（button 判定ではない）
            if (e == null || e.type != EventType.ContextClick)
                return;
            _pendingSubStateDefaultMenuState = AnimatorGraphAccess.GetState(node);
        }

        private static void GenericMenuShowAsContextPrefix(GenericMenu __instance)
        {
            var state = _pendingSubStateDefaultMenuState;
            _pendingSubStateDefaultMenuState = null;
            if (state == null || __instance == null)
                return;
            if (!AnimatorStateControllerView.CanSetAsSubStateDefault(state))
                return;

            __instance.AddSeparator(string.Empty);
            __instance.AddItem(
                new GUIContent("サブステート内のデフォルトにする"),
                false,
                () => AnimatorStateControllerView.SetSubStateMachineDefaultStateAndRefresh(state));
        }

        // ---- サブステートマシンへの移動 ----

        private static readonly List<(Object obj, Vector2 position)> PendingMoves = new List<(Object, Vector2)>();
        private static AnimatorStateMachine _pendingMoveTarget;
        private static int _pendingMoveUndoGroup;
        private static PropertyInfo _hoveredStateMachineProp;

        private static void EndDragPrefix(GraphNode __instance)
        {
            NotifyNodeDropped(__instance);
            var gui = AnimatorGraphAccess.StateMachineGraphGUI;
            if (gui == null || _hoveredStateMachineProp == null)
                return;
            if (_hoveredStateMachineProp.GetValue(gui) is not AnimatorStateMachine target)
                return;
            var obj = GetNodeObject(__instance);
            if (obj == null || obj == target)
                return;

            if (PendingMoves.Count == 0)
            {
                _pendingMoveTarget = target;
                _pendingMoveUndoGroup = Undo.GetCurrentGroup();
                EditorApplication.delayCall += ApplyPendingMoves;
            }

            PendingMoves.Add((obj, __instance.position.position));
        }

        /// <summary>
        /// Unity はノードごとに MoveState するだけで移動先での位置関係が崩れるため、
        /// まとめて移動した後に移動先の既存ノードの右側へ元の配置のまま並べ直す。
        /// </summary>
        private static void ApplyPendingMoves()
        {
            var moves = new List<(Object obj, Vector2 position)>(PendingMoves);
            PendingMoves.Clear();
            var target = _pendingMoveTarget;
            _pendingMoveTarget = null;
            if (target == null || moves.Count == 0)
                return;

            var moved = new HashSet<Object>(moves.Select(m => m.obj));
            var states = target.states;
            var machines = target.stateMachines;
            if (!states.Any(s => moved.Contains(s.state)) && !machines.Any(s => moved.Contains(s.stateMachine)))
                return;

            var groupMin = new Vector2(moves.Min(m => m.position.x), moves.Min(m => m.position.y));
            var others = states.Where(s => s.state != null && !moved.Contains(s.state)).Select(s => (Vector2)s.position)
                .Concat(machines.Where(s => s.stateMachine != null && !moved.Contains(s.stateMachine)).Select(s => (Vector2)s.position))
                .ToList();
            var anchor = others.Count > 0
                ? new Vector2(others.Max(p => p.x) + BaseNodeWidth + 50f, others.Min(p => p.y))
                : (Vector2)target.entryPosition + new Vector2(BaseNodeWidth + 50f, 0f);
            anchor = SnapToGrid(anchor);

            Undo.RecordObject(target, "Move in StateMachine");
            var lookup = moves.GroupBy(m => m.obj).ToDictionary(g => g.Key, g => g.First().position);
            for (var i = 0; i < states.Length; i++)
            {
                if (states[i].state != null && lookup.TryGetValue(states[i].state, out var p))
                    states[i].position = anchor + (p - groupMin);
            }

            for (var i = 0; i < machines.Length; i++)
            {
                if (machines[i].stateMachine != null && lookup.TryGetValue(machines[i].stateMachine, out var p))
                    machines[i].position = anchor + (p - groupMin);
            }

            target.states = states;
            target.stateMachines = machines;
            EditorUtility.SetDirty(target);
            Undo.CollapseUndoOperations(_pendingMoveUndoGroup);
            AnimatorGraphAccess.RebuildGraph();
        }
    }
}
