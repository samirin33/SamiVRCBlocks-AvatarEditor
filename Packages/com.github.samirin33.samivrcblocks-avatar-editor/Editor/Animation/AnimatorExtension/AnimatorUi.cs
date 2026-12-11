using Samirin33.Editor;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator 拡張 UI の共通部品。実体は全ツール共通の <see cref="SamirinUi"/> にあり、ここは従来の呼び出し名を保つ薄い橋渡し。
    /// 新しいツールは <see cref="SamirinUi"/> を直接使う。
    /// </summary>
    internal static class AnimatorUi
    {
        private const string LogoPath =
            "Packages/com.github.samirin33.samivrcblocks-avatar-editor/Editor/Image/SamiVRCBlocks_ColorLogo_AvatarEditor.png";

        public static GUIContent Icon(string iconName, string tooltip) => SamirinUi.Icon(iconName, tooltip);

        /// <summary>拡張表示 / 従来表示の切替ボタンの「拡張」側。ロゴ画像が無ければ組み込みアイコンで代用する。</summary>
        public static GUIContent ExtendedModeIcon(string tooltip)
        {
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(LogoPath);
            return tex != null ? new GUIContent(tex, tooltip) : Icon("d_CustomTool", tooltip);
        }

        /// <summary>拡張表示 / 従来表示の切替ボタンの「従来」側。</summary>
        public static GUIContent LegacyModeIcon(string tooltip) => Icon("d_SceneAsset Icon", tooltip);

        public static bool IconButton(string iconName, string tooltip, float width = 24f) =>
            SamirinUi.IconButton(iconName, tooltip, width);

        public static bool IconButton(Rect rect, string iconName, string tooltip) =>
            SamirinUi.IconButton(rect, iconName, tooltip);

        public static bool IconToggle(bool value, string onIcon, string offIcon, string tooltip, float width = 24f) =>
            SamirinUi.IconToggle(value, onIcon, offIcon, tooltip, width);

        /// <summary>枠を描かずに上端の細線だけで区切るセクション（<see cref="EditorGUILayout.EndVertical"/> で閉じる）。</summary>
        public static void BeginSection() => SamirinUi.BeginSection();
    }
}
