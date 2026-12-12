using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private void DrawSelectedStateBehaviourSection()
        {
            var selected = CollectSelectedStatesWithController();
            if (selected.Count > 0)
                DrawStateBehaviourSection(selected);
        }

        private List<(AnimatorState state, AnimatorController controller)> CollectSelectedStatesWithController()
        {
            var result = new List<(AnimatorState state, AnimatorController controller)>();
            var seen = new HashSet<int>();
            foreach (var st in EnumerateSelectionObjects().OfType<AnimatorState>())
            {
                if (!seen.Add(st.GetInstanceID())) continue;
                var ctrl = ResolveOwningController(st);
                if (ctrl != null)
                    result.Add((st, ctrl));
            }

            return result;
        }

        private static AnimatorController[] DistinctControllers(List<(AnimatorState state, AnimatorController controller)> selectedStates) =>
            selectedStates.Select(s => s.controller).Where(c => c != null).Distinct().ToArray();

        private static StateMachineBehaviour[] BehavioursOf(AnimatorState state) =>
            state.behaviours ?? Array.Empty<StateMachineBehaviour>();

        /// <summary>各ステートの同じ index にある Behaviour のうち、存在するもの。</summary>
        private static List<StateMachineBehaviour> GetBehavioursAt(List<AnimatorState> states, int index) =>
            states.Select(s =>
                {
                    var arr = BehavioursOf(s);
                    return index < arr.Length ? arr[index] : null;
                })
                .Where(b => b != null)
                .ToList();

        /// <summary>Behaviour 配列の構造変更後にコントローラーを保存対象にし、一覧を作り直す。</summary>
        private void AfterBehaviourStructureChanged(IEnumerable<AnimatorController> controllers)
        {
            foreach (var c in controllers)
                EditorUtility.SetDirty(c);
            RefreshSelection();
            InternalEditorUtility.RepaintAllViews();
        }

        private void DrawStateBehaviourSection(List<(AnimatorState state, AnimatorController controller)> selectedStates)
        {
            var allStates = selectedStates.Select(s => s.state).Where(s => s != null).ToList();
            var controllers = DistinctControllers(selectedStates);
            if (allStates.Count == 0 || controllers.Length == 0)
                return;

            AnimatorUi.BeginSection();

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(
                    selectedStates.Count > 1 ? $"Behaviour ({selectedStates.Count} ステート選択中)" : "Behaviour",
                    EditorStyles.label);
                GUILayout.FlexibleSpace();
                if (AnimatorUi.IconButton(SamirinUi.Icons.Add, "Behaviour を追加"))
                    ShowAddBehaviourMenu(selectedStates);

                var copiedType = Type.GetType(AnimatorBehivaourCopy.GetCopiedTypeName() ?? "", false);
                var canPasteAsNew = AnimatorBehivaourCopy.HasCopiedBehaviour &&
                                    copiedType != null &&
                                    typeof(StateMachineBehaviour).IsAssignableFrom(copiedType);
                using (new EditorGUI.DisabledScope(!canPasteAsNew))
                {
                    if (AnimatorUi.IconButton(SamirinUi.Icons.Paste, "コピーした Behaviour を新規追加としてペースト") && canPasteAsNew)
                    {
                        Undo.RegisterCompleteObjectUndo(controllers, "Paste StateMachineBehaviour As New");
                        foreach (var st in allStates)
                            AnimatorBehivaourCopy.PasteAsNew(st, copiedType);
                        AfterBehaviourStructureChanged(controllers);
                    }
                }
            }

            var maxBehaviourCount = allStates.Max(s => BehavioursOf(s).Length);
            if (maxBehaviourCount == 0)
            {
                SamirinUi.Message("このステートには Behaviour が登録されていません。", MessageType.Info);
                EndSectionWithSpace();
                return;
            }

            CleanupBehaviourEditors(Enumerable.Range(0, maxBehaviourCount).SelectMany(i => GetBehavioursAt(allStates, i)));

            var dragControlId = GUIUtility.GetControlID("StateBehaviourReorder".GetHashCode(), FocusType.Passive);
            // MouseDrag 中も直前の Repaint で取った矩形を使うため、クリアは Repaint 時だけ。
            if (Event.current.type == EventType.Repaint)
                _behaviourBlockRects.Clear();

            for (var i = 0; i < maxBehaviourCount; i++)
            {
                var existing = GetBehavioursAt(allStates, i);
                if (existing.Count == 0)
                    continue;
                var representative = existing[0];
                var sameType = existing.Count == allStates.Count &&
                               existing.All(b => b.GetType() == representative.GetType());

                AnimatorUi.BeginSection();
                if (DrawBehaviourHeader(selectedStates, controllers, existing, i, sameType, dragControlId))
                {
                    EditorGUILayout.EndVertical();
                    ClearBehaviourDrag();
                    EndSectionWithSpace();
                    return;
                }

                if (!sameType)
                    SamirinUi.Message("同時編集するには、全選択ステートで同じ index に同じ型の Behaviour が必要です。", MessageType.Info);
                else
                    DrawBehaviourInspector(existing, controllers);

                EditorGUILayout.EndVertical();

                if (Event.current.type == EventType.Repaint)
                {
                    var blockRect = GUILayoutUtility.GetLastRect();
                    _behaviourBlockRects.Add(blockRect);
                    if (_behaviourDragFrom == i)
                        EditorGUI.DrawRect(blockRect, new Color(0.25f, 0.45f, 0.85f, 0.12f));
                }
            }

            HandleBehaviourDragEvents(selectedStates, dragControlId, maxBehaviourCount);
            DrawBehaviourDragInsertLine();

            EndSectionWithSpace();
        }

        /// <summary>Behaviour 行の見出しと操作ボタン。削除した場合は true。</summary>
        private bool DrawBehaviourHeader(
            List<(AnimatorState state, AnimatorController controller)> selectedStates,
            AnimatorController[] controllers,
            List<StateMachineBehaviour> existing,
            int rowIndex,
            bool sameType,
            int dragControlId)
        {
            var representative = existing[0];
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawBehaviourDragHandle(rowIndex, dragControlId);

                var typeLabel = sameType ? representative.GetType().Name : "Mixed / Missing";
                EditorGUILayout.LabelField($"{rowIndex + 1}. {typeLabel}", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();

                if (AnimatorUi.IconButton(SamirinUi.Icons.Copy, "値をコピー"))
                    AnimatorBehivaourCopy.Copy(representative);

                var canPasteValues = AnimatorBehivaourCopy.HasCopiedBehaviour &&
                                     sameType &&
                                     AnimatorBehivaourCopy.IsCopiedTypeMatch(representative.GetType());
                using (new EditorGUI.DisabledScope(!canPasteValues))
                {
                    if (AnimatorUi.IconButton(SamirinUi.Icons.Paste, "値をペースト") && canPasteValues)
                    {
                        Undo.RegisterCompleteObjectUndo(existing.ToArray(), "Paste StateMachineBehaviour Values");
                        foreach (var b in existing)
                            AnimatorBehivaourCopy.PasteValues(b);
                        foreach (var c in controllers)
                            EditorUtility.SetDirty(c);
                        InternalEditorUtility.RepaintAllViews();
                    }
                }

                if (AnimatorUi.IconButton(SamirinUi.Icons.Delete, "削除"))
                {
                    RemoveStateBehaviourAt(selectedStates, rowIndex);
                    return true;
                }
            }

            return false;
        }

        private void DrawBehaviourDragHandle(int rowIndex, int dragControlId)
        {
            var handleRect = GUILayoutUtility.GetRect(18f, EditorGUIUtility.singleLineHeight, GUILayout.Width(18f));
            EditorGUIUtility.AddCursorRect(handleRect, MouseCursor.MoveArrow);
            GUI.Label(handleRect, SamirinUi.Icon("d_ReorderableList_DragHandle", "ドラッグして並べ替え", "≡"));

            var e = Event.current;
            if (e.type != EventType.MouseDown || e.button != 0 || !handleRect.Contains(e.mousePosition))
                return;

            GUIUtility.hotControl = dragControlId;
            _behaviourDragFrom = rowIndex;
            _behaviourDragInsert = rowIndex;
            e.Use();
            Repaint();
        }

        private void HandleBehaviourDragEvents(
            List<(AnimatorState state, AnimatorController controller)> selectedStates,
            int dragControlId,
            int behaviourCount)
        {
            if (_behaviourDragFrom < 0 && GUIUtility.hotControl != dragControlId)
                return;

            var e = Event.current;
            if (GUIUtility.hotControl != dragControlId)
            {
                ClearBehaviourDrag();
                return;
            }

            switch (e.type)
            {
                case EventType.MouseDrag:
                    _behaviourDragInsert = ComputeBehaviourInsertIndex(e.mousePosition.y, behaviourCount);
                    e.Use();
                    Repaint();
                    break;
                case EventType.MouseUp:
                    var from = _behaviourDragFrom;
                    var insert = _behaviourDragInsert;
                    GUIUtility.hotControl = 0;
                    ClearBehaviourDrag();
                    e.Use();
                    if (from >= 0)
                    {
                        var to = insert > from ? insert - 1 : insert;
                        MoveStateBehaviourTo(selectedStates, from, to);
                    }

                    Repaint();
                    break;
                case EventType.KeyDown when e.keyCode == KeyCode.Escape:
                    GUIUtility.hotControl = 0;
                    ClearBehaviourDrag();
                    e.Use();
                    Repaint();
                    break;
            }
        }

        private int ComputeBehaviourInsertIndex(float mouseY, int behaviourCount)
        {
            if (_behaviourBlockRects.Count == 0)
                return Mathf.Clamp(_behaviourDragFrom, 0, behaviourCount);

            for (var i = 0; i < _behaviourBlockRects.Count; i++)
            {
                var r = _behaviourBlockRects[i];
                if (mouseY < r.y + r.height * 0.5f)
                    return i;
            }

            return _behaviourBlockRects.Count;
        }

        private void DrawBehaviourDragInsertLine()
        {
            if (_behaviourDragFrom < 0 ||
                Event.current.type != EventType.Repaint ||
                _behaviourBlockRects.Count == 0)
                return;

            var insert = Mathf.Clamp(_behaviourDragInsert, 0, _behaviourBlockRects.Count);
            var guide = _behaviourBlockRects[0];
            var y = insert < _behaviourBlockRects.Count
                ? _behaviourBlockRects[insert].y
                : _behaviourBlockRects[_behaviourBlockRects.Count - 1].yMax;
            EditorGUI.DrawRect(new Rect(guide.x, y - 1f, guide.width, 2f), new Color(0.25f, 0.55f, 1f, 0.95f));
        }

        private void ClearBehaviourDrag()
        {
            _behaviourDragFrom = -1;
            _behaviourDragInsert = -1;
        }

        /// <summary>複数選択時は代表 1 件のカスタム Inspector を表示し、変更後に同 index の他の Behaviour へ値を同期する。</summary>
        private void DrawBehaviourInspector(List<StateMachineBehaviour> existing, AnimatorController[] controllers)
        {
            var representative = existing[0];
            var editor = GetOrCreateBehaviourEditor(representative);
            if (editor == null)
                return;

            EditorGUI.BeginChangeCheck();
            editor.OnInspectorGUI();
            if (!EditorGUI.EndChangeCheck())
                return;

            if (existing.Count > 1)
            {
                var json = EditorJsonUtility.ToJson(representative);
                var others = existing.Where(b => b != null && !ReferenceEquals(b, representative)).ToArray();
                if (others.Length > 0)
                    Undo.RegisterCompleteObjectUndo(others, "Sync StateMachineBehaviour Values");
                foreach (var other in others)
                    EditorJsonUtility.FromJsonOverwrite(json, other);
            }

            foreach (var b in existing)
                EditorUtility.SetDirty(b);
            foreach (var c in controllers)
                EditorUtility.SetDirty(c);
        }

        private void ShowAddBehaviourMenu(List<(AnimatorState state, AnimatorController controller)> selectedStates)
        {
            var menu = new GenericMenu();
            var controllers = DistinctControllers(selectedStates);
            var states = selectedStates.Select(s => s.state).Where(s => s != null).ToArray();
            var types = TypeCache.GetTypesDerivedFrom<StateMachineBehaviour>()
                .Where(t => t != null && !t.IsAbstract && !t.IsGenericType && t.IsClass)
                .OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (types.Count == 0)
                menu.AddDisabledItem(new GUIContent("(追加可能な Behaviour がありません)"));

            foreach (var type in types)
            {
                var ns = type.Namespace ?? string.Empty;
                var isVrcSdkType =
                    ns.IndexOf("VRC", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    type.Name.IndexOf("VRC", StringComparison.OrdinalIgnoreCase) >= 0;
                var label = isVrcSdkType
                    ? $"{type.Name} ({ns})"
                    : (type.FullName?.Replace('.', '/') ?? type.Name);
                menu.AddItem(new GUIContent(label), false, () =>
                {
                    Undo.RegisterCompleteObjectUndo(controllers, "Add StateMachineBehaviour");
                    foreach (var st in states)
                        st.AddStateMachineBehaviour(type);
                    AfterBehaviourStructureChanged(controllers);
                });
            }

            menu.ShowAsContext();
        }

        private void RemoveStateBehaviourAt(List<(AnimatorState state, AnimatorController controller)> selectedStates, int index)
        {
            var controllers = DistinctControllers(selectedStates);
            if (controllers.Length == 0)
                return;
            Undo.RegisterCompleteObjectUndo(controllers, "Remove StateMachineBehaviour");

            foreach (var (state, _) in selectedStates)
            {
                if (state == null)
                    continue;
                var src = BehavioursOf(state);
                if (index < 0 || index >= src.Length)
                    continue;

                var target = src[index];
                state.behaviours = src.Where((_, i) => i != index).ToArray();
                if (target != null)
                {
                    DestroyBehaviourEditor(target.GetInstanceID());
                    Object.DestroyImmediate(target, true);
                }
            }

            AfterBehaviourStructureChanged(controllers);
        }

        private static bool CanMoveStateBehaviourTo(
            List<(AnimatorState state, AnimatorController controller)> selectedStates,
            int fromIndex,
            int toIndex)
        {
            if (selectedStates == null || selectedStates.Count == 0 || fromIndex == toIndex)
                return false;
            if (fromIndex < 0 || toIndex < 0)
                return false;

            foreach (var (state, _) in selectedStates)
            {
                if (state == null)
                    continue;
                var length = BehavioursOf(state).Length;
                if (fromIndex >= length || toIndex >= length)
                    return false;
            }

            return true;
        }

        private void MoveStateBehaviourTo(
            List<(AnimatorState state, AnimatorController controller)> selectedStates,
            int fromIndex,
            int toIndex)
        {
            if (!CanMoveStateBehaviourTo(selectedStates, fromIndex, toIndex))
                return;

            var controllers = DistinctControllers(selectedStates);
            if (controllers.Length == 0)
                return;

            Undo.RegisterCompleteObjectUndo(controllers, "Reorder StateMachineBehaviour");

            foreach (var (state, _) in selectedStates)
            {
                if (state == null)
                    continue;
                var arr = BehavioursOf(state);
                if (fromIndex < 0 || fromIndex >= arr.Length || toIndex < 0 || toIndex >= arr.Length)
                    continue;

                var list = arr.ToList();
                var item = list[fromIndex];
                list.RemoveAt(fromIndex);
                list.Insert(toIndex, item);
                state.behaviours = list.ToArray();
            }

            AfterBehaviourStructureChanged(controllers);
        }

        private UnityEditor.Editor GetOrCreateBehaviourEditor(StateMachineBehaviour behaviour)
        {
            if (behaviour == null)
                return null;
            var id = behaviour.GetInstanceID();
            if (_behaviourEditors.TryGetValue(id, out var existing) && existing != null && existing.target == behaviour)
                return existing;

            if (existing != null)
                Object.DestroyImmediate(existing);
            var editor = UnityEditor.Editor.CreateEditor(behaviour);
            _behaviourEditors[id] = editor;
            return editor;
        }

        private void DestroyBehaviourEditor(int behaviourId)
        {
            if (_behaviourEditors.TryGetValue(behaviourId, out var ed) && ed != null)
                Object.DestroyImmediate(ed);
            _behaviourEditors.Remove(behaviourId);
        }

        private void CleanupBehaviourEditors(IEnumerable<StateMachineBehaviour> currentBehaviours)
        {
            var validIds = new HashSet<int>(currentBehaviours.Where(b => b != null).Select(b => b.GetInstanceID()));
            foreach (var id in _behaviourEditors.Keys.Where(id => !validIds.Contains(id)).ToList())
                DestroyBehaviourEditor(id);
        }
    }
}
