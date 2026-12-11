using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.AvatarEditor.Animation.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator 下部バー左に、新規遷移条件と BlendTree 初期パラメーターの指定 UI を描く。
    /// </summary>
    internal static class AnimatorCreationDefaultsFooter
    {
        private const float Height = 16f;
        private const float LabelW = 28f;
        private const float ParamW = 96f;
        private const float ModeW = 56f;
        private const float ValueW = 36f;
        private const float Gap = 4f;
        private const float ClearW = 18f;

        private static readonly GUIContent ConditionLabel = new GUIContent("条件", "新規トランジション作成時・条件追加時に使う既定の遷移条件");
        private static readonly GUIContent BlendLabel = new GUIContent("BT", "新規 BlendTree の初期パラメーター（1D / Direct 先頭 / 2D 切替時の X・Y）");
        private static readonly GUIContent ClearCondition = new GUIContent("×", "遷移条件の既定をクリア");
        private static readonly GUIContent ClearBlend = new GUIContent("×", "BlendTree 初期パラメーターをクリア");

        /// <summary>現在の編集画面向けコントロールの必要幅（描画前のレイアウト用）。</summary>
        public static float PreferredWidth =>
            AnimatorGraphAccess.CurrentBlendTreeRoot != null ? BlendClusterWidth : ConditionClusterWidth;

        private static float ConditionClusterWidth =>
            LabelW + Gap + ParamW + Gap + ModeW + Gap + ValueW + Gap + ClearW + 8f;

        private static float BlendClusterWidth =>
            LabelW + Gap + ParamW + Gap + ClearW + 8f;

        /// <summary>
        /// 下部バー左に描画し、使った幅を返す。
        /// BlendTree 編集中は初期パラメーター、ステートマシン編集中は遷移条件を出す。
        /// </summary>
        public static float Draw(Rect nameRect) =>
            AnimatorGraphAccess.CurrentBlendTreeRoot != null
                ? DrawBlendTreeDefaults(nameRect)
                : DrawConditionDefaults(nameRect);

        /// <summary>見出しラベルを描き、その右の描画開始位置を返す。</summary>
        private static float BeginCluster(Rect nameRect, GUIContent label, out float y)
        {
            y = nameRect.y + (nameRect.height - Height) * 0.5f;
            var x = nameRect.x + 4f;
            GUI.Label(new Rect(x, y, LabelW, Height), label, EditorStyles.miniLabel);
            return x + LabelW + Gap;
        }

        private static float DrawConditionDefaults(Rect nameRect)
        {
            var controller = AnimatorGraphAccess.ActiveController;
            var x = BeginCluster(nameRect, ConditionLabel, out var y);

            var condParam = AnimatorDefaultSetting.DefaultConditionParameter;
            var pickedCond = AnimatorParameterPickerField.DrawButton(
                new Rect(x, y, ParamW, Height), condParam, CollectNames(controller, null), name => ResolveType(controller, name));
            if (pickedCond != null && pickedCond != condParam)
            {
                AnimatorDefaultSetting.DefaultConditionParameter = pickedCond;
                ApplyTypeDefaultsForCondition(controller, pickedCond);
                condParam = pickedCond;
            }

            x += ParamW + Gap;

            var pType = ResolveType(controller, condParam);
            var allowed = GetAllowedModes(pType);
            var mode = AnimatorDefaultSetting.DefaultConditionMode;
            if (!allowed.Contains(mode))
                mode = allowed[0];
            var modeIdx = Mathf.Max(0, Array.IndexOf(allowed, mode));
            var modeLabels = allowed.Select(m => new GUIContent(FormatMode(m))).ToArray();

            using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(condParam)))
            {
                EditorGUI.BeginChangeCheck();
                var nextIdx = EditorGUI.Popup(new Rect(x, y, ModeW, Height), modeIdx, modeLabels);
                if (EditorGUI.EndChangeCheck() && nextIdx >= 0 && nextIdx < allowed.Length)
                {
                    mode = allowed[nextIdx];
                    AnimatorDefaultSetting.DefaultConditionMode = mode;
                    AnimatorDefaultSetting.DefaultConditionThreshold =
                        SanitizeThreshold(pType, mode, AnimatorDefaultSetting.DefaultConditionThreshold);
                }

                x += ModeW + Gap;

                var threshold = AnimatorDefaultSetting.DefaultConditionThreshold;
                if (DrawValueField(new Rect(x, y, ValueW, Height), pType, ref mode, ref threshold))
                {
                    AnimatorDefaultSetting.DefaultConditionMode = mode;
                    AnimatorDefaultSetting.DefaultConditionThreshold = SanitizeThreshold(pType, mode, threshold);
                }

                x += ValueW + Gap;
            }

            if (GUI.Button(new Rect(x, y, ClearW, Height), ClearCondition, EditorStyles.miniButton))
            {
                AnimatorDefaultSetting.DefaultConditionParameter = "";
                AnimatorDefaultSetting.DefaultConditionMode = AnimatorConditionMode.If;
                AnimatorDefaultSetting.DefaultConditionThreshold = 0f;
            }

            return ConditionClusterWidth;
        }

        private static float DrawBlendTreeDefaults(Rect nameRect)
        {
            var controller = AnimatorGraphAccess.ActiveController;
            var x = BeginCluster(nameRect, BlendLabel, out var y);

            var blend = AnimatorDefaultSetting.DefaultBlendTreeParameter;
            var picked = AnimatorParameterPickerField.DrawButton(
                new Rect(x, y, ParamW, Height), blend, CollectNames(controller, AnimatorControllerParameterType.Float), name => ResolveType(controller, name));
            if (picked != null && picked != blend)
                AnimatorDefaultSetting.DefaultBlendTreeParameter = picked;
            x += ParamW + Gap;

            if (GUI.Button(new Rect(x, y, ClearW, Height), ClearBlend, EditorStyles.miniButton))
                AnimatorDefaultSetting.DefaultBlendTreeParameter = "";

            return BlendClusterWidth;
        }

        private static void ApplyTypeDefaultsForCondition(AnimatorController controller, string parameter)
        {
            var p = FindParameter(controller, parameter);
            if (p == null)
                return;
            AnimatorConditionMode? mode = p.type switch
            {
                AnimatorControllerParameterType.Bool or AnimatorControllerParameterType.Trigger => AnimatorConditionMode.If,
                AnimatorControllerParameterType.Float => AnimatorConditionMode.Greater,
                AnimatorControllerParameterType.Int => AnimatorConditionMode.Equals,
                _ => null,
            };
            if (!mode.HasValue)
                return;
            AnimatorDefaultSetting.DefaultConditionMode = mode.Value;
            AnimatorDefaultSetting.DefaultConditionThreshold = 0f;
        }

        private static bool DrawValueField(Rect r, AnimatorControllerParameterType? pType,
            ref AnimatorConditionMode mode, ref float threshold)
        {
            switch (pType)
            {
                case AnimatorControllerParameterType.Bool:
                {
                    var on = mode == AnimatorConditionMode.If;
                    EditorGUI.BeginChangeCheck();
                    var t = EditorGUI.Toggle(new Rect(r.x, r.y, 18f, r.height), on);
                    if (!EditorGUI.EndChangeCheck())
                        return false;
                    mode = t ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot;
                    threshold = t ? 1f : 0f;
                    return true;
                }
                case AnimatorControllerParameterType.Trigger:
                    GUI.Label(r, "—", EditorStyles.miniLabel);
                    return false;
                case AnimatorControllerParameterType.Int:
                {
                    EditorGUI.BeginChangeCheck();
                    var iv = EditorGUI.IntField(r, Mathf.RoundToInt(threshold));
                    if (!EditorGUI.EndChangeCheck())
                        return false;
                    threshold = iv;
                    return true;
                }
                default:
                {
                    EditorGUI.BeginChangeCheck();
                    var fv = EditorGUI.FloatField(r, threshold);
                    if (!EditorGUI.EndChangeCheck())
                        return false;
                    threshold = fv;
                    return true;
                }
            }
        }

        private static List<string> CollectNames(AnimatorController controller, AnimatorControllerParameterType? onlyType)
        {
            var list = new List<string>();
            // Unity 破棄済みオブジェクトは C# null ではないため ?. では検知できない
            if (controller == null)
                return list;
            var parameters = controller.parameters;
            if (parameters == null)
                return list;
            foreach (var p in parameters)
            {
                if (p == null || string.IsNullOrWhiteSpace(p.name))
                    continue;
                if (onlyType.HasValue && p.type != onlyType.Value)
                    continue;
                list.Add(p.name);
            }

            return list;
        }

        private static AnimatorControllerParameterType? ResolveType(AnimatorController controller, string name) =>
            FindParameter(controller, name)?.type;

        private static AnimatorControllerParameter FindParameter(AnimatorController controller, string name)
        {
            // Unity 破棄済みオブジェクトは C# null ではないため ?. では検知できない
            if (controller == null || string.IsNullOrEmpty(name))
                return null;
            var parameters = controller.parameters;
            if (parameters == null)
                return null;
            foreach (var p in parameters)
            {
                if (p != null && p.name == name)
                    return p;
            }

            return null;
        }

        private static string FormatMode(AnimatorConditionMode m) => m switch
        {
            AnimatorConditionMode.If => "True",
            AnimatorConditionMode.IfNot => "False",
            AnimatorConditionMode.NotEqual => "NotEq",
            _ => m.ToString(),
        };

        private static AnimatorConditionMode[] GetAllowedModes(AnimatorControllerParameterType? pType)
        {
            switch (pType)
            {
                case AnimatorControllerParameterType.Bool:
                case AnimatorControllerParameterType.Trigger:
                    return new[] { AnimatorConditionMode.If, AnimatorConditionMode.IfNot };
                case AnimatorControllerParameterType.Float:
                    return new[] { AnimatorConditionMode.Greater, AnimatorConditionMode.Less };
                case AnimatorControllerParameterType.Int:
                    return new[]
                    {
                        AnimatorConditionMode.Greater,
                        AnimatorConditionMode.Less,
                        AnimatorConditionMode.Equals,
                        AnimatorConditionMode.NotEqual
                    };
                default:
                    return new[]
                    {
                        AnimatorConditionMode.If,
                        AnimatorConditionMode.IfNot,
                        AnimatorConditionMode.Greater,
                        AnimatorConditionMode.Less,
                        AnimatorConditionMode.Equals,
                        AnimatorConditionMode.NotEqual
                    };
            }
        }

        private static float SanitizeThreshold(AnimatorControllerParameterType? pType, AnimatorConditionMode mode, float threshold)
        {
            if (pType == AnimatorControllerParameterType.Bool || pType == AnimatorControllerParameterType.Trigger)
                return mode == AnimatorConditionMode.If ? 1f : 0f;
            if (pType == AnimatorControllerParameterType.Int)
                return Mathf.Round(threshold);
            return threshold;
        }
    }
}
