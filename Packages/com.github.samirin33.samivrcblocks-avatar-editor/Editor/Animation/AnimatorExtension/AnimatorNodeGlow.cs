using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// ステートや BlendTree のカードに色を載せる「内側光彩」の描画。
    /// ステートのノードと BlendTree のカードで同じ見た目になるよう、描画と色の決め方をここにまとめている。
    /// </summary>
    internal static class AnimatorNodeGlow
    {
        private static GUIStyle _style;

        /// <summary>角丸矩形の内側の縁ほど不透明になる光彩を <paramref name="color"/> で描く。</summary>
        public static void Draw(Rect rect, Color color, float horizontalInset)
        {
            EnsureStyle();
            rect.xMin += horizontalInset;
            rect.xMax -= horizontalInset;
            var prev = GUI.backgroundColor;
            GUI.backgroundColor = new Color(color.r, color.g, color.b, 1f);
            _style.Draw(rect, false, false, false, false);
            GUI.backgroundColor = prev;
        }

        /// <summary>明度（HSV の V）だけを <paramref name="factor"/> 倍にした色。</summary>
        public static Color ScaleValue(Color color, float factor)
        {
            Color.RGBToHSV(color, out var h, out var s, out var v);
            var c = Color.HSVToRGB(h, s, Mathf.Clamp01(v * factor));
            c.a = color.a;
            return c;
        }

        /// <summary>直前の色から色相を少しだけずらした色。彩度と明度は派手になり過ぎない範囲に収める。</summary>
        public static Color ShiftHue(Color previous, float hueStep)
        {
            Color.RGBToHSV(previous, out var h, out var s, out var v);
            h = Mathf.Repeat(h + hueStep, 1f);
            return Color.HSVToRGB(h, Mathf.Clamp(s, 0.45f, 0.8f), Mathf.Clamp(v, 0.8f, 1f));
        }

        private static void EnsureStyle()
        {
            if (_style?.normal.background != null)
                return;
            _style = new GUIStyle
            {
                normal = { background = CreateGlowTexture() },
                border = new RectOffset(14, 14, 14, 14),
            };
        }

        /// <summary>角丸矩形の内側の縁ほど不透明になるテクスチャ（9 スライスで任意サイズに伸ばす）。</summary>
        private static Texture2D CreateGlowTexture()
        {
            const int size = 32;
            const float radius = 6f;
            const float glowWidth = 11f;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    var q = new Vector2(Mathf.Abs(p.x - size * 0.5f), Mathf.Abs(p.y - size * 0.5f)) - new Vector2(size * 0.5f - radius, size * 0.5f - radius);
                    var outside = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - radius;
                    var depth = -outside;
                    var a = depth < 0f ? 0f : Mathf.Pow(1f - Mathf.Clamp01(depth / glowWidth), 1.8f) * 0.85f;
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply();
            return tex;
        }
    }
}
