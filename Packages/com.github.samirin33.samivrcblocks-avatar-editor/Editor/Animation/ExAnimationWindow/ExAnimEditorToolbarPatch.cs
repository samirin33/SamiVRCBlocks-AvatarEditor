#if UNITY_EDITOR
using System;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Patching.Editor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// Animation ウィンドウのサンプリング速度の左に Loop トグルを出す。
    /// </summary>
    [InitializeOnLoad]
    internal static class ExAnimEditorToolbarPatch
    {
        private static FieldInfo _stateField;
        private static PropertyInfo _activeClipProp;
        private static PropertyInfo _selectionProp;
        private static PropertyInfo _animationIsEditableProp;
        private static PropertyInfo _showFrameRateProp;

        static ExAnimEditorToolbarPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var animEditorType = AnimationWindowInternalTypes.Require(
                    AnimationWindowInternalTypes.AnimEditor, "UnityEditor.AnimEditor");
                _stateField = AccessTools.Field(animEditorType, "m_State")
                              ?? AccessTools.Field(animEditorType, "state");

                var frameRate = AccessTools.DeclaredMethod(animEditorType, "FrameRateInputFieldOnGUI", Type.EmptyTypes);
                if (frameRate != null)
                    harmony.Patch(frameRate, prefix: AnimationWindowInternalTypes.Hook(
                        typeof(ExAnimEditorToolbarPatch), nameof(FrameRateInputFieldOnGUIPrefix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EXAnimationWindow] ツールバー patch 失敗 ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static void EnsureStateProps(Type stateType)
        {
            _activeClipProp ??= AccessTools.Property(stateType, "activeAnimationClip");
            _selectionProp ??= AccessTools.Property(stateType, "selection");
            if (_selectionProp != null)
                _animationIsEditableProp ??= AccessTools.Property(_selectionProp.PropertyType, "animationIsEditable");
            _showFrameRateProp ??= AccessTools.Property(stateType, "showFrameRate");
        }

        private static void FrameRateInputFieldOnGUIPrefix(object __instance)
        {
            if (!ExAnimationWindowSettings.Enabled)
                return;

            try
            {
                var state = _stateField?.GetValue(__instance);
                if (state == null)
                    return;

                EnsureStateProps(state.GetType());
                if (_showFrameRateProp != null && !(bool)_showFrameRateProp.GetValue(state))
                    return;

                var clip = _activeClipProp?.GetValue(state) as AnimationClip;
                if (clip == null)
                    return;

                bool editable = true;
                if (_selectionProp != null && _animationIsEditableProp != null)
                {
                    var selection = _selectionProp.GetValue(state);
                    if (selection != null)
                        editable = (bool)_animationIsEditableProp.GetValue(selection);
                }

                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                using (new EditorGUI.DisabledScope(!editable))
                {
                    EditorGUI.BeginChangeCheck();
                    bool loop = GUILayout.Toggle(
                        settings.loopTime,
                        new GUIContent("ループ", "AnimationClip の Loop Time"),
                        EditorStyles.toolbarButton,
                        GUILayout.Width(48f));
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(clip, "Toggle Animation Loop");
                        settings.loopTime = loop;
                        AnimationUtility.SetAnimationClipSettings(clip, settings);
                        EditorUtility.SetDirty(clip);
                    }
                }
            }
            catch
            {
                // ツールバー描画を止めない
            }
        }
    }
}
#endif
