using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// VRC Animator Play Audio（VRChat SDK の VRC_AnimatorPlayAudioEditor）のパラメーター選択を、
    /// 拡張機能のカラム式ピッカー（テキスト入力 + 階層ポップアップ）へ差し替える。
    /// Playback Order が Parameter のとき、Int 候補を階層表示できるようにする。
    /// </summary>
    [InitializeOnLoad]
    internal static class VRCAnimatorPlayAudioPickerPatch
    {
        private static FieldInfo _namesField;
        private static Type _editorType;

        static VRCAnimatorPlayAudioPickerPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            _editorType = AccessTools.TypeByName("VRC_AnimatorPlayAudioEditor");
            if (_editorType == null)
                return;

            try
            {
                // SDK 側のメソッド名は DrawParamaterDropdown（Parameter の typo）
                var method = AccessTools.DeclaredMethod(_editorType, "DrawParamaterDropdown", new[] { typeof(SerializedProperty), typeof(string) });
                _namesField = AccessTools.Field(_editorType, "parameterNames");
                if (method == null || _namesField == null)
                {
                    Debug.LogWarning("[SamiVRCBlocks] AnimatorExtension: VRC_AnimatorPlayAudioEditor の構造が想定と異なるため、パラメーター選択の差し替えをスキップしました");
                    return;
                }

                harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(VRCAnimatorPlayAudioPickerPatch), nameof(DrawParameterDropdownPrefix))));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: VRC Animator Play Audio の patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        /// <summary>
        /// 開いている Play Audio Editor の候補キャッシュを、現在の AnimatorController.parameters から取り直す。
        /// SDK の UpdateParameters は Animator ウィンドウを GetWindow で前面に出すため使わない。
        /// </summary>
        internal static void RefreshOpenEditors()
        {
            if (_editorType == null || _namesField == null)
                return;

            var editors = Resources.FindObjectsOfTypeAll(_editorType);
            foreach (var editor in editors)
            {
                if (editor is UnityEditor.Editor e)
                    EnsureParametersUpToDate(e);
            }
        }

        /// <summary>
        /// SDK の GetCurrentController は <c>EditorWindow.GetWindow</c> で Animator を前面にし、
        /// 開いた直後の PopupWindow のフォーカスを奪って閉じさせてしまう。
        /// Parameter Driver と同様に Behaviour のコンテキストからコントローラーを取る。
        /// </summary>
        private static void EnsureParametersUpToDate(UnityEditor.Editor editor)
        {
            if (editor == null || _namesField == null)
                return;
            try
            {
                _namesField.SetValue(editor, CollectIntParameterNames(editor.target as StateMachineBehaviour));
            }
            catch (Exception)
            {
                // 破棄直後の Editor は無視
            }
        }

        private static string[] CollectIntParameterNames(StateMachineBehaviour behaviour)
        {
            AnimatorController controller = null;
            if (behaviour != null)
            {
                var contexts = AnimatorController.FindStateMachineBehaviourContext(behaviour);
                if (contexts != null && contexts.Length > 0)
                    controller = contexts[0].animatorController;
            }

            if (controller == null)
                controller = AnimatorGraphAccess.ActiveController;
            if (controller?.parameters == null)
                return Array.Empty<string>();

            return controller.parameters
                .Where(p => p != null && p.type == AnimatorControllerParameterType.Int && !string.IsNullOrEmpty(p.name))
                .Select(p => p.name)
                .ToArray();
        }

        // 引数名 (name / label) と __result は元メソッド int DrawParamaterDropdown(SerializedProperty name, string label) に合わせる
        private static bool DrawParameterDropdownPrefix(UnityEditor.Editor __instance, SerializedProperty name, string label, ref int __result)
        {
            EnsureParametersUpToDate(__instance);

            var names = _namesField.GetValue(__instance) as string[];
            int IndexOf(string n) => names != null ? Array.IndexOf(names, n) : -1;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(label);
                var nextText = SamirinUi.TextFieldMiddleEllipsis(name.stringValue ?? string.Empty);
                var picked = AnimatorParameterPickerField.DrawButtonLayout(
                    nextText,
                    names,
                    _ => AnimatorControllerParameterType.Int,
                    GUILayout.Width(120f));
                name.stringValue = picked ?? nextText;
            }

            var index = IndexOf(name.stringValue);
            if (index < 0)
                EditorGUILayout.HelpBox($"Parameter '{name.stringValue}' not found. Make sure you defined in the Animator window's Parameters tab.", MessageType.Warning);

            __result = index;
            return false;
        }
    }
}
