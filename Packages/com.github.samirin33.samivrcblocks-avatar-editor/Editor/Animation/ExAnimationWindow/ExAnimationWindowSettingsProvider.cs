#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using Samirin33.Editor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    internal static class ExAnimationWindowSettingsProvider
    {
        private const string SettingsPath = "Preferences/Samirin Editor Tools/EX Animation Window";

        [SettingsProvider]
        public static SettingsProvider Create()
        {
            return new SettingsProvider(SettingsPath, SettingsScope.User)
            {
                label = "EX Animation Window",
                keywords = new HashSet<string>(new[]
                {
                    "EX", "Animation", "DopeSheet", "Easing", "カーブ", "ドープシート"
                }),
                guiHandler = OnGUI
            };
        }

        private static void OnGUI(string searchContext)
        {
            SamirinEditorStyleHelper.DrawWithBlueBackgroundForSettingsGui(() =>
            {
                EditorGUILayout.Space(4);
                SamirinUi.Message(
                    "Animation ウィンドウを拡張します。\n" +
                    "・キーを複数選択して C キー → イージング表（隣接キーのハンドル接線を変更）",
                    MessageType.Info);

                EditorGUI.BeginChangeCheck();
                bool enabled = EditorGUILayout.ToggleLeft("EX Animation Window を有効化", ExAnimationWindowSettings.Enabled);

                if (EditorGUI.EndChangeCheck())
                {
                    ExAnimationWindowSettings.Enabled = enabled;
                    AnimationWindowHelper.GetAnimationWindow()?.Repaint();
                }
            });
        }
    }
}
#endif
