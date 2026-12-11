using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public partial class TransformWiggleSquishWindow
    {
        private const float GraphHeight = 112f;

        private static readonly Color32[] CurveColors =
        {
            new Color32(255, 96, 96, 255),
            new Color32(88, 220, 130, 255),
            new Color32(96, 170, 255, 255)
        };

        private static readonly string[] AxisNames = { "X", "Y", "Z" };

        private Texture2D _graphTexture;
        private GUIStyle _graphLabelStyle;
        private string _graphMinLabel = "";
        private string _graphMaxLabel = "";

        private void DrawLegend()
        {
            EditorGUILayout.BeginHorizontal();
            for (int axis = 0; axis < 3; axis++)
            {
                Rect rect = GUILayoutUtility.GetRect(12f, 16f, GUILayout.Width(12f), GUILayout.Height(16f));
                EditorGUI.DrawRect(new Rect(rect.x, rect.y + 3f, 10f, 10f), CurveColors[axis]);
                GUILayout.Label(AxisNames[axis], GUILayout.Width(18f));
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.LabelField("0 がベース", EditorStyles.miniLabel, GUILayout.Width(80f));
            EditorGUILayout.EndHorizontal();
        }

        private void DrawGraph(float duration)
        {
            Rect rect = GUILayoutUtility.GetRect(10f, GraphHeight, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint)
                return;

            int width = Mathf.Max(8, Mathf.RoundToInt(rect.width));
            int height = Mathf.Max(8, Mathf.RoundToInt(rect.height));
            EnsureGraphTexture(width, height);
            if (_graphDirty)
                PaintGraph(width, height, duration);

            GUI.DrawTexture(rect, _graphTexture, ScaleMode.StretchToFill, true);

            if (_previewing && duration > 0.0001f)
            {
                float shown = Mathf.Clamp(_previewTime, 0f, duration);
                float x = Mathf.Lerp(rect.x, rect.xMax - 1f, shown / duration);
                EditorGUI.DrawRect(new Rect(x, rect.y, 1f, rect.height), new Color(1f, 1f, 1f, 0.9f));
            }

            _graphLabelStyle ??= new GUIStyle(EditorStyles.miniLabel)
            {
                normal = { textColor = new Color(0.9f, 0.9f, 0.9f) }
            };
            GUI.Label(new Rect(rect.x + 4f, rect.y + 2f, 160f, 16f), _graphMaxLabel, _graphLabelStyle);
            GUI.Label(new Rect(rect.x + 4f, rect.yMax - 16f, 160f, 16f), _graphMinLabel, _graphLabelStyle);
        }

        private void EnsureGraphTexture(int width, int height)
        {
            if (_graphTexture != null && _graphTexture.width == width && _graphTexture.height == height)
                return;

            DestroyGraphTexture();
            _graphTexture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            _graphDirty = true;
        }

        private void PaintGraph(int width, int height, float duration)
        {
            var pixels = new Color32[width * height];
            var background = new Color32(18, 20, 26, 255);
            for (int i = 0; i < pixels.Length; i++)
                pixels[i] = background;

            var samples = new Vector3[width];
            float min = float.PositiveInfinity;
            float max = float.NegativeInfinity;
            float safeDuration = Mathf.Max(duration, 0.0001f);
            for (int x = 0; x < width; x++)
            {
                float time = safeDuration * x / (width - 1);
                var sample = new Vector3(
                    TransformWiggleSquishUtility.EvaluateDelta(_settings, 0, time),
                    TransformWiggleSquishUtility.EvaluateDelta(_settings, 1, time),
                    TransformWiggleSquishUtility.EvaluateDelta(_settings, 2, time));
                samples[x] = sample;
                min = Mathf.Min(min, sample.x, sample.y, sample.z);
                max = Mathf.Max(max, sample.x, sample.y, sample.z);
            }

            if (float.IsInfinity(min) || float.IsInfinity(max) || Mathf.Approximately(min, max))
            {
                min -= 1f;
                max += 1f;
            }
            else
            {
                float pad = (max - min) * 0.08f;
                min -= pad;
                max += pad;
            }

            if (min < 0f && max > 0f)
            {
                int zeroY = ValueToPixel(0f, min, max, height);
                var grid = new Color32(70, 74, 88, 255);
                for (int x = 0; x < width; x++)
                    pixels[zeroY * width + x] = grid;
            }

            for (int axis = 0; axis < 3; axis++)
                DrawSeries(pixels, width, height, samples, axis, min, max, CurveColors[axis]);

            _graphTexture.SetPixels32(pixels);
            _graphTexture.Apply(false, false);
            _graphMinLabel = min.ToString("0.###");
            _graphMaxLabel = max.ToString("0.###");
            _graphDirty = false;
        }

        private static void DrawSeries(Color32[] pixels, int width, int height, Vector3[] samples, int axis, float min, float max, Color32 color)
        {
            int previousY = ValueToPixel(TransformWiggleSquishUtility.GetAxis(samples[0], axis), min, max, height);
            for (int x = 1; x < width; x++)
            {
                int y = ValueToPixel(TransformWiggleSquishUtility.GetAxis(samples[x], axis), min, max, height);
                DrawLine(pixels, width, height, x - 1, previousY, x, y, color);
                previousY = y;
            }
        }

        private static int ValueToPixel(float value, float min, float max, int height)
        {
            float u = Mathf.InverseLerp(min, max, value);
            return Mathf.Clamp(Mathf.RoundToInt(u * (height - 1)), 0, height - 1);
        }

        private static void DrawLine(Color32[] pixels, int width, int height, int x0, int y0, int x1, int y1, Color32 color)
        {
            int dx = Mathf.Abs(x1 - x0);
            int dy = Mathf.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;
            while (true)
            {
                Plot(pixels, width, height, x0, y0, color);
                if (x0 == x1 && y0 == y1)
                    break;

                int doubled = err * 2;
                if (doubled > -dy)
                {
                    err -= dy;
                    x0 += sx;
                }

                if (doubled < dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        private static void Plot(Color32[] pixels, int width, int height, int x, int y, Color32 color)
        {
            if ((uint)x >= (uint)width || (uint)y >= (uint)height)
                return;

            pixels[y * width + x] = color;
            if (y + 1 < height)
                pixels[(y + 1) * width + x] = color;
        }

        private void DestroyGraphTexture()
        {
            if (_graphTexture == null)
                return;
            DestroyImmediate(_graphTexture);
            _graphTexture = null;
        }
    }
}
