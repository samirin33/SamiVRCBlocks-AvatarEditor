using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>'/' 区切りのパラメーター名をフォルダ階層として扱う処理（階層表示とカラム式ピッカーで共有）。</summary>
    internal static class AnimatorParameterPathUtil
    {
        private const float TypeGradientBrightness = 0.35f;
        private const float TypeGradientSaturation = 0.5f;
        private const float TypeGradientWidthRatio = 0.6f;

        private static Texture2D _leftGradientTexture;
        private static Texture2D _rightGradientTexture;

        public static string FolderIconName => EditorGUIUtility.isProSkin ? "d_Folder Icon" : "Folder Icon";

        public static GUIContent FolderIcon => EditorGUIUtility.IconContent(FolderIconName);

        /// <summary>パラメーター型の識別色（Float=ピンク / Int=黄 / Bool=青 / Trigger=緑）。</summary>
        public static bool TryGetParameterTypeColor(AnimatorControllerParameterType type, out Color color)
        {
            switch (type)
            {
                case AnimatorControllerParameterType.Float:
                    color = new Color(1f, 0.45f, 0.75f);
                    return true;
                case AnimatorControllerParameterType.Int:
                    color = new Color(1f, 0.85f, 0.2f);
                    return true;
                case AnimatorControllerParameterType.Bool:
                    color = new Color(0.35f, 0.65f, 1f);
                    return true;
                case AnimatorControllerParameterType.Trigger:
                    color = new Color(0.35f, 0.9f, 0.45f);
                    return true;
                default:
                    color = default;
                    return false;
            }
        }

        /// <summary>型色を、行の右端から左へ向かって透明になるグラデーションで描く。</summary>
        public static void DrawParameterTypeGradient(Rect row, AnimatorControllerParameterType type)
        {
            if (!TryGetParameterTypeColor(type, out var color))
                return;
            DrawRowColorGradient(row, color, fromRight: true);
        }

        /// <summary>彩度・明るさを落とした色で、行の左または右から幅 60% のグラデーションを描く。</summary>
        public static void DrawRowColorGradient(Rect row, Color color, bool fromRight)
        {
            Color.RGBToHSV(color, out var h, out var s, out var v);
            var tone = Color.HSVToRGB(h, s * TypeGradientSaturation, v * TypeGradientBrightness);
            var width = row.width * TypeGradientWidthRatio;
            var dest = fromRight
                ? new Rect(row.xMax - width, row.y, width, row.height)
                : new Rect(row.x, row.y, width, row.height);
            var prev = GUI.color;
            GUI.color = new Color(tone.r, tone.g, tone.b, 1f);
            GUI.DrawTexture(dest, fromRight ? RightGradientTexture : LeftGradientTexture, ScaleMode.StretchToFill, true);
            GUI.color = prev;
        }

        private static Texture2D LeftGradientTexture =>
            _leftGradientTexture ??= CreateHorizontalGradientTexture(opaqueOnLeft: true);

        private static Texture2D RightGradientTexture =>
            _rightGradientTexture ??= CreateHorizontalGradientTexture(opaqueOnLeft: false);

        private static Texture2D CreateHorizontalGradientTexture(bool opaqueOnLeft)
        {
            const int width = 64;
            var tex = new Texture2D(width, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            for (var x = 0; x < width; x++)
            {
                var t = x / (width - 1f);
                tex.SetPixel(x, 0, new Color(1f, 1f, 1f, opaqueOnLeft ? 1f - t : t));
            }

            tex.Apply();
            return tex;
        }

        public static string GetFolderPath(string name)
        {
            var i = name.LastIndexOf('/');
            return i < 0 ? "" : name.Substring(0, i);
        }

        public static string GetLeaf(string name)
        {
            var i = name.LastIndexOf('/');
            return i < 0 ? name : name.Substring(i + 1);
        }

        public static string Combine(string folder, string name) =>
            string.IsNullOrEmpty(folder) ? name : folder + "/" + name;

        /// <summary>空白区切りの検索語（小文字化済み）。</summary>
        public static string[] SplitSearchTokens(string search) =>
            search.ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        public static bool MatchesAllTokens(string name, string[] tokens)
        {
            var lower = name.ToLowerInvariant();
            return tokens.All(lower.Contains);
        }
    }
}
