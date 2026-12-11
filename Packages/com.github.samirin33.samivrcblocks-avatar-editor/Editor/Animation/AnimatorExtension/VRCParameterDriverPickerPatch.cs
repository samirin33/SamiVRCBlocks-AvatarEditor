using System;
using System.Reflection;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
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

        static VRCParameterDriverPickerPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            // VRChat SDK 未導入のプロジェクトでは型が無いので何もしない
            var type = AccessTools.TypeByName("AvatarParameterDriverEditor");
            if (type == null)
                return;

            try
            {
                var method = AccessTools.DeclaredMethod(type, "DrawParameterDropdown", new[] { typeof(SerializedProperty), typeof(string) });
                _namesField = AccessTools.Field(type, "parameterNames");
                _typesField = AccessTools.Field(type, "parameterTypes");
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

        // 引数名 (name / label) と __result は元メソッド int DrawParameterDropdown(SerializedProperty name, string label) に合わせる
        private static bool DrawParameterDropdownPrefix(UnityEditor.Editor __instance, SerializedProperty name, string label, ref int __result)
        {
            var names = _namesField.GetValue(__instance) as string[];
            var types = _typesField.GetValue(__instance) as AnimatorControllerParameterType[];
            int IndexOf(string n) => names != null ? Array.IndexOf(names, n) : -1;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel(label);
                var nextText = EditorGUILayout.TextField(name.stringValue ?? string.Empty);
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
