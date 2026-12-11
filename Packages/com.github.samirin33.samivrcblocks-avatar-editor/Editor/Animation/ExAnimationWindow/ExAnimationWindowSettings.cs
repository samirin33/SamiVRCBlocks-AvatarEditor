#if UNITY_EDITOR
using UnityEditor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>EXAnimationWindow（Animation ウィンドウ拡張）の有効状態。</summary>
    internal static class ExAnimationWindowSettings
    {
        private const string EnabledKey = "Samirin33.AvatarEditor.ExAnimationWindow.Enabled";

        public static bool Enabled
        {
            get => ProjectScopedEditorSettings.GetBool(EnabledKey, true);
            set => ProjectScopedEditorSettings.SetBool(EnabledKey, value);
        }
    }
}
#endif
