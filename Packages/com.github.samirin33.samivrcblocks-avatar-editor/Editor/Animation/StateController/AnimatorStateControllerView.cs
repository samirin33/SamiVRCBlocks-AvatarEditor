using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using BlendTree = UnityEditor.Animations.BlendTree;
using Samirin33.Editor;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// AnimatorStateController の本体。ホスト（Inspector 上書き / <see cref="AnimatorTransitionManager"/> ウィンドウ）に依存しない描画と編集を持つ。
    /// ステート選択時は Outgoing / Incoming を分けて表示し、同じ親配列（State / Any State / Entry）内の並びを入れ替える。
    /// </summary>
    internal sealed partial class AnimatorStateControllerView
    {
        private enum GroupKind
        {
            State,
            AnyState,
            Entry,
            /// <summary>子サブステート（StateMachine ブロック）を起点にした遷移。</summary>
            StateMachineNode
        }

        private sealed class TransitionGroup
        {
            public AnimatorController controller;
            public AnimatorStateMachine stateMachine;
            public AnimatorState sourceState;
            public AnimatorStateMachine sourceStateMachine;
            public GroupKind kind;

            private static int Id(Object o) => o != null ? o.GetInstanceID() : 0;

            public string GroupId => kind == GroupKind.StateMachineNode
                ? $"{Id(controller)}:{Id(stateMachine)}:{Id(sourceStateMachine)}:StateMachineNode"
                : $"{Id(controller)}:{Id(stateMachine)}:{Id(sourceState)}:{kind}";

            public string Label => kind switch
            {
                GroupKind.State => $"State: {sourceState?.name ?? "(null)"}",
                GroupKind.AnyState => $"Any State ({stateMachine?.name ?? "(null)"})",
                GroupKind.Entry => $"Entry ({stateMachine?.name ?? "(null)"})",
                GroupKind.StateMachineNode => $"StateMachine: {sourceStateMachine?.name ?? "(null)"} (from) ({stateMachine?.name ?? "(null)"})",
                _ => "Unknown"
            };
        }

        private sealed class TransitionRow
        {
            public AnimatorTransitionBase transition;
            public TransitionGroup group;
        }

        private sealed class SubStateDefaultActionContext
        {
            public AnimatorController controller;
            public AnimatorStateMachine parentStateMachine;
            public AnimatorState selectedState;
        }

        private readonly List<TransitionRow> _outgoing = new List<TransitionRow>();
        private readonly List<TransitionRow> _incoming = new List<TransitionRow>();
        private ReorderableList _reorderOutgoing;
        private ReorderableList _reorderIncoming;

        private bool _foldoutClipboardPanel = false;
        private readonly List<bool> _clipboardSlotFold = new List<bool>();

        private enum FocusedListBucket
        {
            None,
            Outgoing,
            Incoming
        }

        private FocusedListBucket _selectionBucket = FocusedListBucket.None;
        private readonly HashSet<int> _selectedRowIndices = new HashSet<int>();

        /// <summary>
        /// 次の Layout で適用する行選択。
        /// MouseDown は Layout と Repaint の間に来るため、その場で選ぶと条件パネルの
        /// コントロール数が食い違い、遷移条件を編集できなくなる。テキスト確定にも使う。
        /// </summary>
        private bool _pendingTransitionSelectionActive;
        private FocusedListBucket _pendingSelectionBucket = FocusedListBucket.None;
        private bool _pendingSelectionIsOutgoing;
        private readonly List<int> _pendingSelectedRowIndices = new List<int>();

        private readonly List<ConditionEditRow> _conditionBuffer = new List<ConditionEditRow>();
        private string _lastConditionBufferSignature = "";
        private ReorderableList _reorderConditions;
        private List<AnimatorTransitionBase> _conditionEditTargetTransitions;
        private List<AnimatorController> _conditionEditMenuControllers;
        private readonly Dictionary<int, UnityEditor.Editor> _behaviourEditors = new Dictionary<int, UnityEditor.Editor>();

        /// <summary>Behaviour ドラッグ並べ替え中の元 index。非ドラッグ時は -1。</summary>
        private int _behaviourDragFrom = -1;

        /// <summary>ドロップ予定の挿入位置（0..件数。件数は末尾）。</summary>
        private int _behaviourDragInsert = -1;

        private readonly List<Rect> _behaviourBlockRects = new List<Rect>();

        private int _lastStructureSignature;

        private struct ConditionEditRow
        {
            public AnimatorConditionMode mode;
            public string parameter;
            public float threshold;
        }

        private static GUIContent _cachedBetweenIcon;
        private static GUIContent _cachedCopyIcon;
        private static GUIContent _cachedPasteOwIcon;
        private static GUIContent _cachedDeleteIcon;

        private static GUIStyle _foldoutStyleNormal;
        private static GUIStyle _centeredLabelStyle;

        /// <summary>ホストへ再描画を依頼する。</summary>
        public Action RepaintRequested;

        private static GUIStyle FoldoutStyleNormal =>
            _foldoutStyleNormal ??= new GUIStyle(EditorStyles.foldout) { fontStyle = FontStyle.Normal };

        private static GUIStyle CenteredLabelStyle =>
            _centeredLabelStyle ??= new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleCenter };

        private void Repaint()
        {
            RepaintRequested?.Invoke();
        }

        /// <summary>セクション（<see cref="AnimatorUi.BeginSection"/>）を閉じ、次のセクションとの間隔を空ける。</summary>
        private static void EndSectionWithSpace()
        {
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(8f);
        }

        public void Enable()
        {
            _stateNameMultilineLastSyncedState = null;
            RefreshSelection();
            _lastStructureSignature = ComputeStructureSignature();
        }

        public void HandleSelectionChange()
        {
            RefreshSelection();
            _lastStructureSignature = ComputeStructureSignature();
            Repaint();
        }

        public void Dispose()
        {
            foreach (var ed in _behaviourEditors.Values)
            {
                if (ed != null)
                    Object.DestroyImmediate(ed);
            }
            _behaviourEditors.Clear();
        }

        public void DrawContent()
        {
            if (Event.current.type == EventType.Layout)
            {
                RefreshIfStructureChanged();
                UpdatePickerTypeControllers();
            }

            HandleTransitionClipboardCommands();
            DrawMainContent();
        }

        /// <summary>
        /// 選択は同じでも、グラフ側で遷移が追加・削除されたら一覧を作り直す。
        /// 条件編集などの Undo では一覧を作り直さない（行選択が消えるため）。
        /// </summary>
        private void RefreshIfStructureChanged()
        {
            var sig = ComputeStructureSignature();
            var hasDeletedRow = _outgoing.Any(r => r.transition == null) || _incoming.Any(r => r.transition == null);
            if (sig == _lastStructureSignature && !hasDeletedRow)
                return;
            _lastStructureSignature = sig;
            RefreshSelection();
        }

        private static int ComputeStructureSignature()
        {
            unchecked
            {
                var hash = 17;
                void AddOrder(AnimatorTransitionBase[] transitions)
                {
                    hash = hash * 31 + transitions.Length;
                    foreach (var t in transitions)
                        hash = hash * 31 + (t != null ? t.GetInstanceID() : 0);
                }

                foreach (var o in Selection.objects)
                {
                    if (o == null)
                        continue;
                    hash = hash * 31 + o.GetInstanceID();
                    if (o is AnimatorState st)
                        AddOrder(st.transitions);
                    else if (o is AnimatorStateMachine sm)
                    {
                        AddOrder(sm.anyStateTransitions);
                        AddOrder(sm.entryTransitions);
                    }
                }

                return hash;
            }
        }

        private void DrawMainContent()
        {
            ApplyPendingTransitionRowSelectionOnLayout();

            var showClip = false;

            DrawSetSubStateDefaultButtonIfNeeded();
            DrawSelectedStateEditor();
            DrawSelectedSubStateMachineNameEditor();
            DrawSelectedBlendTreeEditor();

            if (!ShouldHideTransitionListPanelForSelection())
            {
                AnimatorUi.BeginSection();
                if (_outgoing.Count == 0 && _incoming.Count == 0)
                {
                    SamirinUi.Message("トランジション、またはステートを選択してください。", MessageType.Info);
                }
                else
                {
                    var outgoingTitle = IsSelectionTransitionOnly() ? "選択トランジション" : "外向きトランジション";
                    DrawEdgeSection(outgoingTitle, _outgoing, ref _reorderOutgoing, true);
                    DrawEdgeSection("内向きトランジション", _incoming, ref _reorderIncoming, false);
                }

                DrawTransitionSettingsEditor();
                if (showClip)
                    EditorGUILayout.Space(10f);
                EditorGUILayout.EndVertical();
            }

            ReleasePendingTransitionTextFocus();

            DrawSelectedStateBehaviourSection();

            if (showClip)
            {
                EditorGUILayout.Space(12f);
                DrawClipboardSummary();
            }
        }

        private static bool ShouldHideTransitionListPanelForSelection()
        {
            if (Selection.activeObject is BlendTree)
                return true;

            if (Selection.activeObject is not AnimatorStateMachine sm)
                return false;

            var controller = ResolveOwningController(sm);
            return controller != null && IsNestedStateMachine(sm, controller);
        }
    }
}
