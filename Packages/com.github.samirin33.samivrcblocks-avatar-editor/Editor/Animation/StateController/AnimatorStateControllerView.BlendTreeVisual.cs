using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>BlendTree プレビューを Unity 標準 BlendTree インスペクターと同じ見た目で描くための部品。</summary>
    internal sealed partial class AnimatorStateControllerView
    {
        private static class BtVis
        {
            public static Color BgColor => EditorGUIUtility.isProSkin ? new Color(0.2f, 0.2f, 0.2f) : new Color(0.95f, 0.95f, 1f);
            public static Color WeightColor => EditorGUIUtility.isProSkin ? new Color(0.65f, 0.75f, 1f, 0.65f) : new Color(0.5f, 0.6f, 0.9f, 0.8f);
            public static Color WeightShapeColor => EditorGUIUtility.isProSkin ? new Color(0.4f, 0.65f, 1f, 0.12f) : new Color(0.4f, 0.65f, 1f, 0.15f);
            public static Color WeightLineColor => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.6f) : new Color(0f, 0f, 0f, 0.3f);
            public static readonly Color PointColor = new Color(0.5f, 0.7f, 1f);
            public static Color PointEmptyColor => EditorGUIUtility.isProSkin ? new Color(0.6f, 0.6f, 0.6f) : new Color(0.8f, 0.8f, 0.8f);
            public static Color PointOverlayColor => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.4f) : new Color(0f, 0f, 0f, 0.2f);
            public static readonly Color SamplerColor = new Color(1f, 0.4f, 0.4f);

            private static GUIStyle _triangleLeft;
            private static GUIStyle _triangleRight;
            private static GUIStyle _blendPosition;
            private static Texture2D _pointIcon;
            private static Texture2D _pointIconSelected;
            private static Texture2D _pointIconOverlay;
            private static Texture2D _samplerIcon;

            public static GUIStyle TriangleLeft => _triangleLeft ??= "MeBlendTriangleLeft";
            public static GUIStyle TriangleRight => _triangleRight ??= "MeBlendTriangleRight";
            public static GUIStyle BlendPosition => _blendPosition ??= "MeBlendPosition";
            public static Texture2D PointIcon => _pointIcon ??= EditorGUIUtility.FindTexture("blendKey");
            public static Texture2D PointIconSelected => _pointIconSelected ??= EditorGUIUtility.FindTexture("blendKeySelected");
            public static Texture2D PointIconOverlay => _pointIconOverlay ??= EditorGUIUtility.FindTexture("blendKeyOverlay");
            public static Texture2D SamplerIcon => _samplerIcon ??= EditorGUIUtility.FindTexture("blendSampler");

            /// <summary>1D の各子の影響範囲（前の子のしきい値〜自身〜次の子）を三角形で描く。</summary>
            public static void Draw1DTriangles(Rect area, IReadOnlyList<float> screenX, IReadOnlyList<int> sortedOrder, int selected)
            {
                if (Event.current.type != EventType.Repaint || sortedOrder.Count < 2)
                    return;
                for (var k = 0; k < sortedOrder.Count; k++)
                {
                    var i = sortedOrder[k];
                    var val = screenX[i];
                    var min = k == 0 ? val : screenX[sortedOrder[k - 1]];
                    var max = k == sortedOrder.Count - 1 ? val : screenX[sortedOrder[k + 1]];
                    var on = i == selected;
                    TriangleLeft.Draw(new Rect(min, area.y, val - min, area.height), on, on, false, false);
                    TriangleRight.Draw(new Rect(val, area.y, max - val, area.height), on, on, false, false);
                }

                var prev = Handles.color;
                Handles.color = new Color(0f, 0f, 0f, 0.25f);
                Handles.DrawLine(new Vector3(area.x, area.yMax, 0f), new Vector3(area.xMax, area.yMax, 0f));
                Handles.color = prev;
            }

            /// <summary>現在の入力値での重みを、点を中心とした円の大きさで示す（pass 0: 塗り / 1: 輪郭）。</summary>
            public static void DrawWeightShape(Vector2 point, float weight, int pass)
            {
                if (weight <= 0f || Event.current.type != EventType.Repaint)
                    return;
                point.x = Mathf.Round(point.x);
                point.y = Mathf.Round(point.y);
                var radius = 20f * Mathf.Sqrt(weight);
                if (pass == 0)
                {
                    Handles.color = WeightShapeColor;
                    Handles.DrawSolidDisc(point + new Vector2(0.5f, 0.5f), -Vector3.forward, radius);
                    return;
                }

                const int segments = 32;
                var pts = new Vector3[segments + 1];
                for (var i = 0; i <= segments; i++)
                {
                    var a = i / (float)segments * 2f * Mathf.PI;
                    pts[i] = new Vector3(point.x + 0.5f + Mathf.Sin(a) * radius, point.y + 0.5f + Mathf.Cos(a) * radius, 0f);
                }

                Handles.color = WeightLineColor;
                Handles.DrawAAPolyLine(pts);
            }

            public static void DrawPoint(Vector2 center, bool selected, bool empty)
            {
                if (Event.current.type != EventType.Repaint)
                    return;
                var rect = new Rect(center.x - 6f, center.y - 6f, 13f, 13f);
                var prev = GUI.color;
                GUI.color = empty ? PointEmptyColor : PointColor;
                var tex = selected ? PointIconSelected : PointIcon;
                if (tex != null)
                    GUI.DrawTexture(rect, tex);
                else
                    EditorGUI.DrawRect(new Rect(center.x - 3f, center.y - 3f, 6f, 6f), GUI.color);
                if (selected && PointIconOverlay != null)
                {
                    GUI.color = PointOverlayColor;
                    GUI.DrawTexture(rect, PointIconOverlay);
                }

                GUI.color = prev;
            }

            public static void DrawSampler(Vector2 center)
            {
                if (Event.current.type != EventType.Repaint)
                    return;
                var prev = GUI.color;
                GUI.color = SamplerColor;
                var rect = new Rect(center.x - 5f, center.y - 5f, 11f, 11f);
                if (SamplerIcon != null)
                    GUI.DrawTexture(rect, SamplerIcon);
                else
                    EditorGUI.DrawRect(rect, SamplerColor);
                GUI.color = prev;
            }

            // ---- 2D の重み計算（Unity と同じ Gradient Band 補間） ----

            private const float DirectionalAngleScale = 2f;

            public static float[] ComputeWeights2D(BlendTreeType type, IReadOnlyList<ChildMotion> children, Vector2 p)
            {
                var n = children?.Count ?? 0;
                var w = new float[n];
                if (n == 0)
                    return w;
                if (n == 1)
                {
                    w[0] = 1f;
                    return w;
                }

                var polar = type != BlendTreeType.FreeformCartesian2D;
                var sum = 0f;
                for (var i = 0; i < n; i++)
                {
                    var pi = children[i].position;
                    var weight = 1f;
                    for (var j = 0; j < n && weight > 0f; j++)
                    {
                        if (i == j)
                            continue;
                        var pj = children[j].position;
                        float h;
                        if (polar)
                            h = PolarInfluence(pi, pj, p);
                        else
                        {
                            var ij = pj - pi;
                            var len2 = ij.sqrMagnitude;
                            h = len2 < 1e-8f ? 1f : 1f - Vector2.Dot(p - pi, ij) / len2;
                        }

                        weight = Mathf.Min(weight, Mathf.Clamp01(h));
                    }

                    w[i] = weight;
                    sum += weight;
                }

                if (sum > 1e-6f)
                {
                    for (var i = 0; i < n; i++)
                        w[i] /= sum;
                }

                return w;
            }

            private static float PolarInfluence(Vector2 pi, Vector2 pj, Vector2 p)
            {
                var magI = pi.magnitude;
                var magJ = pj.magnitude;
                var magP = p.magnitude;
                var avg = (magI + magJ) * 0.5f;
                if (avg < 1e-6f)
                    return 1f;
                // 原点にある子は方向を持たないため、角度差は相手側（またはサンプル点）の方向で測る
                float angleIJ, angleIP;
                if (magI < 1e-6f)
                {
                    angleIJ = 0f;
                    angleIP = 0f;
                }
                else
                {
                    angleIJ = magJ < 1e-6f ? 0f : Vector2.SignedAngle(pi, pj) * Mathf.Deg2Rad;
                    angleIP = magP < 1e-6f ? 0f : Vector2.SignedAngle(pi, p) * Mathf.Deg2Rad;
                }

                var vij = new Vector2((magJ - magI) / avg, angleIJ * DirectionalAngleScale);
                var vip = new Vector2((magP - magI) / avg, angleIP * DirectionalAngleScale);
                var len2 = vij.sqrMagnitude;
                return len2 < 1e-8f ? 1f : 1f - Vector2.Dot(vip, vij) / len2;
            }

            // ---- 選択中の子の重みマップ ----

            private const int WeightTexSize = 64;
            private static Texture2D _weightTex;
            private static int _weightTexSig;

            public static Texture2D GetWeightTexture(BlendTreeType type, IReadOnlyList<ChildMotion> children, int childIndex,
                float minX, float maxX, float minY, float maxY)
            {
                if (children == null || childIndex < 0 || childIndex >= children.Count)
                    return null;
                var sig = ComputeSignature(type, children, childIndex, minX, maxX, minY, maxY);
                if (_weightTex != null && sig == _weightTexSig)
                    return _weightTex;
                if (_weightTex == null)
                {
                    _weightTex = new Texture2D(WeightTexSize, WeightTexSize, TextureFormat.RGBA32, false)
                    {
                        hideFlags = HideFlags.HideAndDontSave,
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Bilinear
                    };
                }

                var pixels = new Color32[WeightTexSize * WeightTexSize];
                for (var y = 0; y < WeightTexSize; y++)
                {
                    var vy = Mathf.Lerp(minY, maxY, (y + 0.5f) / WeightTexSize);
                    for (var x = 0; x < WeightTexSize; x++)
                    {
                        var vx = Mathf.Lerp(minX, maxX, (x + 0.5f) / WeightTexSize);
                        var weight = ComputeWeights2D(type, children, new Vector2(vx, vy))[childIndex];
                        pixels[y * WeightTexSize + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(weight) * 255f));
                    }
                }

                _weightTex.SetPixels32(pixels);
                _weightTex.Apply(false);
                _weightTexSig = sig;
                return _weightTex;
            }

            private static int ComputeSignature(BlendTreeType type, IReadOnlyList<ChildMotion> children, int childIndex,
                float minX, float maxX, float minY, float maxY)
            {
                unchecked
                {
                    var h = (int)type * 397 ^ childIndex;
                    h = h * 31 + minX.GetHashCode();
                    h = h * 31 + maxX.GetHashCode();
                    h = h * 31 + minY.GetHashCode();
                    h = h * 31 + maxY.GetHashCode();
                    foreach (var c in children)
                        h = h * 31 + c.position.GetHashCode();
                    return h;
                }
            }
        }
    }
}
