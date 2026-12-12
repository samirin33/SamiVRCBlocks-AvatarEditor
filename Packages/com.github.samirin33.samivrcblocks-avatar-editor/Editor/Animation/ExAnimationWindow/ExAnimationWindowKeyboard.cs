#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Patching.Editor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// ドープシートで複数キー選択中に Shift+C でカーブパレットを開く。
    /// 素の C は Unity 標準のキー接線モード切替のため使わない。
    /// </summary>
    [InitializeOnLoad]
    internal static class ExAnimationWindowKeyboard
    {
        static ExAnimationWindowKeyboard()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var dopeSheetType = AnimationWindowInternalTypes.Require(
                    AnimationWindowInternalTypes.DopeSheetEditor, "DopeSheetEditor");

                // OnGUI の先頭で Shift+C を拾う（HandleKeyboard はコマンド系のみ）
                harmony.Patch(
                    AnimationWindowInternalTypes.RequireDeclaredMethod(dopeSheetType, "OnGUI", new[] { typeof(Rect), typeof(Vector2) }),
                    prefix: AnimationWindowInternalTypes.Hook(typeof(ExAnimationWindowKeyboard), nameof(OnGuiPrefix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EXAnimationWindow] キーボード patch 失敗 ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static void OnGuiPrefix()
        {
            if (!ExAnimationWindowSettings.Enabled)
                return;

            var evt = Event.current;
            if (evt == null || evt.type != EventType.KeyDown)
                return;
            // Unity 標準の C（接線モード切替）とぶつからないよう Shift 必須
            if (evt.keyCode != KeyCode.C || !evt.shift || evt.control || evt.alt || evt.command)
                return;
            if (EditorGUIUtility.editingTextField)
                return;

            if (!ExCurveApplyUtility.TryGetSelectedKeyCount(out var count) || count < 2)
                return;

            evt.Use();
            ExCurvePalettePopup.OpenNearMouse();
        }
    }
}
#endif
