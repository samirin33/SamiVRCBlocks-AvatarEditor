using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using AnimatorControllerParameterType = UnityEngine.AnimatorControllerParameterType;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        /// <summary>候補ピッカーで型表示に使うコントローラー。</summary>
        private static readonly List<AnimatorController> PickerTypeControllers = new List<AnimatorController>();

        private void UpdatePickerTypeControllers()
        {
            PickerTypeControllers.Clear();
            var candidates = GetControllersForParameterMenu()
                .Concat(Selection.objects.Where(o => o != null).Select(ResolveOwningController));
            foreach (var c in candidates)
            {
                if (c != null && !PickerTypeControllers.Contains(c))
                    PickerTypeControllers.Add(c);
            }
        }

        private static AnimatorControllerParameterType? ResolvePickerParameterType(string name) =>
            ResolveParameterType(PickerTypeControllers, name);

        /// <summary>TextField と候補選択ボタンを並べたハイブリッド入力。</summary>
        private static string DrawTextOrSelectField(string label, string current, IReadOnlyList<string> options)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                var nextText = SamirinUi.TextFieldMiddleEllipsis(label, current ?? string.Empty);
                return AnimatorParameterPickerField.DrawButtonLayout(nextText, options, ResolvePickerParameterType, GUILayout.Width(120f))
                       ?? nextText;
            }
        }

        private static string DrawTextOrSelectFieldInlineRect(Rect rect, string current, IReadOnlyList<string> options)
        {
            const float popupWidth = 98f;
            var textRect = new Rect(rect.x, rect.y, Mathf.Max(10f, rect.width - popupWidth - 4f), rect.height);
            var popupRect = new Rect(textRect.xMax + 4f, rect.y, popupWidth, rect.height);
            var nextText = SamirinUi.TextFieldMiddleEllipsis(textRect, current ?? string.Empty);
            return AnimatorParameterPickerField.DrawButton(popupRect, nextText, options, ResolvePickerParameterType) ?? nextText;
        }

        /// <summary>Selection.objects → instanceIDs → activeObject の順に null 以外を列挙する（重複あり）。</summary>
        private static IEnumerable<Object> EnumerateSelectionObjects(bool includeActive = true)
        {
            foreach (var o in Selection.objects)
            {
                if (o != null)
                    yield return o;
            }

            foreach (var id in Selection.instanceIDs)
            {
                var o = EditorUtility.InstanceIDToObject(id);
                if (o != null)
                    yield return o;
            }

            if (includeActive && Selection.activeObject != null)
                yield return Selection.activeObject;
        }

        private static bool HasSelectionOfType<T>() where T : Object => EnumerateSelectionObjects().OfType<T>().Any();

        /// <summary>コントローラー群のパラメーター名を重複なし・大文字小文字無視の昇順で返す。</summary>
        private static List<string> CollectSortedParameterNames(
            IEnumerable<AnimatorController> controllers,
            HashSet<AnimatorControllerParameterType> typeFilter = null)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var c in controllers)
            {
                if (c?.parameters == null)
                    continue;
                foreach (var p in c.parameters)
                {
                    if (p == null || string.IsNullOrWhiteSpace(p.name))
                        continue;
                    if (typeFilter != null && !typeFilter.Contains(p.type))
                        continue;
                    set.Add(p.name);
                }
            }

            return set.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// 指定オブジェクトを含むアセットファイルだけを保存する（他の未保存アセットは巻き込まない）。
        /// サブアセットを渡した場合もメインアセットのファイルを保存する。
        /// </summary>
        private static void SaveOwningAssets(params Object[] objects)
        {
            if (objects == null)
                return;
            var savedPaths = new HashSet<string>();
            foreach (var o in objects)
            {
                if (o == null)
                    continue;
                var path = AssetDatabase.GetAssetPath(o);
                if (string.IsNullOrEmpty(path) || !savedPaths.Add(path))
                    continue;
                var main = AssetDatabase.LoadMainAssetAtPath(path);
                if (main == null)
                    continue;
                EditorUtility.SetDirty(main);
                AssetDatabase.SaveAssetIfDirty(main);
            }
        }

        /// <summary>
        /// ステート等を所有する AnimatorController を返す。アセット上のものはパスから読み込む。
        /// Play モード中はビルド済み / 複製されたコントローラーが使われ、アセットパスを持たないため、
        /// Animator ウィンドウやプレビュー Animator 側のコントローラーを返す。
        /// </summary>
        internal static AnimatorController ResolveOwningController(Object o)
        {
            if (o == null)
                return null;
            var path = AssetDatabase.GetAssetPath(o);
            if (!string.IsNullOrEmpty(path))
                return AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (!Application.isPlaying)
                return null;

            var active = AnimatorGraphAccess.ActiveController;
            if (active != null && ControllerContains(active, o))
                return active;

            var fromPreview = GetPreviewAnimatorController();
            if (fromPreview != null && !ReferenceEquals(fromPreview, active) && ControllerContains(fromPreview, o))
                return fromPreview;

            // Play 中は選択対象が Animator ウィンドウ上のもの前提。参照がずれる場合でも表示できるようにフォールバックする
            if (o is AnimatorState or AnimatorStateMachine or AnimatorTransitionBase)
                return active ?? fromPreview;
            return null;
        }

        private static AnimatorController GetPreviewAnimatorController()
        {
            var animator = AnimatorGraphAccess.PreviewAnimator;
            if (animator == null)
                return null;
            return animator.runtimeAnimatorController switch
            {
                AnimatorController c => c,
                AnimatorOverrideController oc => oc.runtimeAnimatorController as AnimatorController,
                _ => null
            };
        }

        private static bool ControllerContains(AnimatorController controller, Object target) =>
            controller.layers.Any(layer => StateMachineContains(layer.stateMachine, target));

        private static bool StateMachineContains(AnimatorStateMachine sm, Object target)
        {
            if (sm == null)
                return false;
            if (ReferenceEquals(sm, target))
                return true;
            foreach (var cs in sm.states)
            {
                if (ReferenceEquals(cs.state, target) || (cs.state != null && ContainsReference(cs.state.transitions, target)))
                    return true;
            }

            if (ContainsReference(sm.anyStateTransitions, target) || ContainsReference(sm.entryTransitions, target))
                return true;

            foreach (var child in sm.stateMachines)
            {
                if (StateMachineContains(child.stateMachine, target) ||
                    ContainsReference(sm.GetStateMachineTransitions(child.stateMachine), target))
                    return true;
            }

            return false;
        }

        private static bool ContainsReference(Object[] items, Object target) =>
            Array.Exists(items, o => ReferenceEquals(o, target));
    }
}
