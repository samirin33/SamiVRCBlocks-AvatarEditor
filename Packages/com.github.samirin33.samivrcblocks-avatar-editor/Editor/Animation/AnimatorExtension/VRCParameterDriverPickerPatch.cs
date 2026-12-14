using System;
using System.Reflection;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using Samirin33.Editor;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// VRC Parameter Driver（VRChat SDK の AvatarParameterDriverEditor）のパラメーター選択を、
    /// 拡張機能のカラム式ピッカー（テキスト入力 + 階層ポップアップ）へ差し替える。
    /// SDK 標準の Popup は '/' 区切りの名前を階層表示できず、候補が多いと探しにくいため。
    /// </summary>
    [InitializeOnLoad]
    internal static class VRCParameterDriverPickerPatch
    {
        private static FieldInfo _namesField;
        private static FieldInfo _typesField;
        private static MethodInfo _updateParametersMethod;
        private static Type _editorType;

        static VRCParameterDriverPickerPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            // VRChat SDK 未導入のプロジェクトでは型が無いので何もしない
            _editorType = AccessTools.TypeByName("AvatarParameterDriverEditor");
            if (_editorType == null)
                return;

            try
            {
                var method = AccessTools.DeclaredMethod(_editorType, "DrawParameterDropdown", new[] { typeof(SerializedProperty), typeof(string) });
                _namesField = AccessTools.Field(_editorType, "parameterNames");
                _typesField = AccessTools.Field(_editorType, "parameterTypes");
                _updateParametersMethod = AccessTools.DeclaredMethod(_editorType, "UpdateParameters", Type.EmptyTypes);
                if (method == null || _namesField == null || _typesField == null)
                {
                    Debug.LogWarning("[SamiVRCBlocks] AnimatorExtension: AvatarParameterDriverEditor の構造が想定と異なるため、パラメーター選択の差し替えをスキップしました");
                    return;
                }

                harmony.Patch(method, prefix: new HarmonyMethod(AccessTools.Method(typeof(VRCParameterDriverPickerPatch), nameof(DrawParameterDropdownPrefix))));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: VRC Parameter Driver の patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        /// <summary>
        /// 開いている AvatarParameterDriverEditor の候補キャッシュを、現在の AnimatorController.parameters から取り直す。
        /// 拡張インスペクタは Behaviour 用 Editor を保持し続けるため、OnEnable だけでは改名後に更新されない。
        /// </summary>
        internal static void RefreshOpenEditors()
        {
            if (_editorType == null || _updateParametersMethod == null)
                return;

            var editors = Resources.FindObjectsOfTypeAll(_editorType);
            foreach (var editor in editors)
            {
                if (editor == null)
                    continue;
                try
                {
                    _updateParametersMethod.Invoke(editor, null);
                }
                catch (Exception)
                {
                    // 破棄直後の Editor は無視
                }
            }
        }

        private static void EnsureParametersUpToDate(UnityEditor.Editor editor)
        {
            if (editor == null || _updateParametersMethod == null)
                return;
            try
            {
                _updateParametersMethod.Invoke(editor, null);
            }
            catch (Exception)
            {
                // UpdateParameters 内でコントローラーが取れない場合はそのまま描画する
            }
        }

        // 引数名 (name / label) と __result は元メソッド int DrawParameterDropdown(SerializedProperty name, string label) に合わせる
        private static bool DrawParameterDropdownPrefix(UnityEditor.Editor __instance, SerializedProperty name, string label, ref int __result)
        {
            // 拡張インスペクタのキャッシュ Editor でも、毎回コントローラーから候補を取り直す
            EnsureParametersUpToDate(__instance);

            var names = _namesField.GetValue(__instance) as string[];
            var types = _typesField.GetValue(__instance) as AnimatorControllerParameterType[];
            int IndexOf(string n) => names != null ? Array.IndexOf(names, n) : -1;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(label);
                var nextText = SamirinUi.TextFieldMiddleEllipsis(name.stringValue ?? string.Empty);
                var picked = AnimatorParameterPickerField.DrawButtonLayout(
                    nextText,
                    names,
                    n =>
                    {
                        var i = IndexOf(n);
                        return i >= 0 && types != null && i < types.Length ? types[i] : (AnimatorControllerParameterType?)null;
                    },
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
