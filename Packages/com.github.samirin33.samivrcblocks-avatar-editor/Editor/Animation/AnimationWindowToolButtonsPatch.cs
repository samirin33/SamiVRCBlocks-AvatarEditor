#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Patching.Editor;
using Samirin33.SamirinVRCUtility.AvatarEditor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// Animation ウィンドウ左下（Dopesheet / Curves タブ行）に Tools ドロップダウンを追加する。
    /// 個別ボタンを並べると左ペイン最小幅が膨らみ、パスリストの幅調整を阻害するため集約する。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimationWindowToolButtonsPatch
    {
        static AnimationWindowToolButtonsPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var animEditorType = AnimationWindowInternalTypes.Require(
                    AnimationWindowInternalTypes.AnimEditor, "UnityEditor.AnimEditor");
                harmony.Patch(
                    AnimationWindowInternalTypes.RequireDeclaredMethod(animEditorType, "TabSelectionOnGUI", Type.EmptyTypes),
                    prefix: AnimationWindowInternalTypes.Hook(typeof(AnimationWindowToolButtonsPatch), nameof(TabSelectionOnGuiPrefix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"[SamiVRCBlocks] AnimationWindow ツールボタンの patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        // FlexibleSpace より前に描画して左寄せする
        private static void TabSelectionOnGuiPrefix()
        {
            var toolsContent = EditorGUIUtility.TrTextContent("Tools", "SamiVRCBlocks Animation ツール");
            var height = GUILayout.Height(EditorGUIUtility.singleLineHeight);
            var rect = GUILayoutUtility.GetRect(toolsContent, EditorStyles.toolbarDropDown, GUILayout.Width(52f), height);
            if (EditorGUI.DropdownButton(rect, toolsContent, FocusType.Passive, EditorStyles.toolbarDropDown))
            {
                var menu = new GenericMenu();
                menu.AddItem(new GUIContent("パス置換"), false, OpenBindingPathReplace);
                // GenericMenu は '/' を階層区切りにするので使わない
                menu.AddItem(new GUIContent("Wiggle Squish"), false, TransformWiggleSquishWindow.Open);
                menu.AddItem(new GUIContent("ループキー"), false, LoopKeyWindow.Open);
                menu.AddSeparator("");
                menu.AddItem(new GUIContent("EX Curve Palette"), false, ExCurvePaletteWindow.Open);
                menu.DropDown(rect);
            }
        }

        private static void OpenBindingPathReplace()
        {
            if (AnimationWindowHelper.TryGetAnimationWindowStateUnfocused(out var root, out var clip, out _)
                && clip != null)
            {
                string pathFrom = AnimationWindowReflection.TryGetAnimationWindowState(out var state)
                                  && AnimationWindowReflection.TryGetSelectedHierarchyPath(state, out var selectedPath)
                    ? selectedPath
                    : null;

                AnimationClipBindingPathReplaceEditor.OpenWithReplaceContext(
                    new[] { clip },
                    pathFrom ?? "",
                    root != null ? root.transform : null);
                return;
            }

            AnimationClipBindingPathReplaceEditor.Open();
        }
    }
}
#endif
