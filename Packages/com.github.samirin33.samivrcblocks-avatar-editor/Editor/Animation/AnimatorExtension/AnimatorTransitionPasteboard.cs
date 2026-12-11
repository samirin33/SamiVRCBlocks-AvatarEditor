using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Unity 標準の遷移コピー（Inspector の遷移一覧の右クリック「Copy Transition Parameters」等）と同じペーストボードを使う。
    /// </summary>
    internal static class AnimatorTransitionPasteboard
    {
        public static bool HasData => Unsupported.HasStateMachineTransitionDataInPasteboard();

        public static void Copy(AnimatorTransitionBase transition)
        {
            var controller = GetController(transition);
            if (transition == null || controller == null)
                return;
            Unsupported.CopyStateMachineTransitionParametersToPasteboard(transition, controller);
        }

        /// <param name="conditions">遷移条件を貼り付ける。</param>
        /// <param name="settings">Has Exit Time / Duration などの設定を貼り付ける。</param>
        /// <param name="notifyInspectors">false なら呼び出し側で Inspector を更新する（行選択を保ちたい拡張表示用）。</param>
        public static void Paste(IReadOnlyList<AnimatorTransitionBase> transitions, bool conditions, bool settings, bool notifyInspectors = true)
        {
            if (transitions == null || transitions.Count == 0 || !HasData)
                return;

            if (conditions)
            {
                var missing = new HashSet<string>();
                foreach (var t in transitions)
                {
                    var list = new List<string>();
                    var controller = GetController(t);
                    if (controller != null && !Unsupported.AreAllParametersInDestination(t, controller, list))
                        missing.UnionWith(list);
                }

                if (missing.Count > 0 && !EditorUtility.DisplayDialog(
                        "遷移条件のペースト",
                        "貼り付ける条件の一部が、このコントローラーに無いパラメーターを使っています。貼り付けますか？\n\n不足パラメーター:\n- " + string.Join("\n- ", missing),
                        "貼り付ける", "キャンセル"))
                    return;
            }

            Undo.RecordObjects(transitions.Where(t => t != null).ToArray(), "Paste Transition");
            foreach (var t in transitions)
            {
                var controller = GetController(t);
                if (t == null || controller == null)
                    continue;
                Unsupported.PasteToStateMachineTransitionParametersFromPasteboard(t, controller, conditions, settings);
                EditorUtility.SetDirty(t);
            }

            if (notifyInspectors)
                NotifyTransitionsChanged();
        }

        /// <summary>拡張 / 従来どちらの Inspector も、遷移の内容が外部から変わったことを反映する。</summary>
        public static void NotifyTransitionsChanged()
        {
            AnimatorStateControllerInspectorPatch.NotifyExternalChange();
            InternalEditorUtility.RepaintAllViews();
        }

        private static AnimatorController GetController(AnimatorTransitionBase t)
        {
            var path = t != null ? AssetDatabase.GetAssetPath(t) : null;
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }
    }
}
