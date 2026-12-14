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

            // ---- 2D の重み計算（Unity BlendSpaceUtility / Mecanim と同型） ----

            private const float InversePi = 1f / Mathf.PI;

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

                switch (type)
                {
                    case BlendTreeType.SimpleDirectional2D:
                        ComputeSimpleDirectional(w, children, p);
                        break;
                    case BlendTreeType.FreeformDirectional2D:
                        ComputeFreeformDirectional(w, children, p);
                        break;
                    default:
                        ComputeFreeformCartesian(w, children, p);
                        break;
                }

                return w;
            }

            /// <summary>Unity BlendSpaceUtility.ComputeBlendSpace2DSimpleDirectionalWeights 相当。</summary>
            private static void ComputeSimpleDirectional(float[] w, IReadOnlyList<ChildMotion> children, Vector2 input)
            {
                var n = children.Count;
                if (input.sqrMagnitude < 1e-12f)
                {
                    for (var i = 0; i < n; i++)
                    {
                        if (children[i].position.sqrMagnitude < 1e-12f)
                        {
                            w[i] = 1f;
                            return;
                        }
                    }

                    var shared = 1f / n;
                    for (var i = 0; i < n; i++)
                        w[i] = shared;
                    return;
                }

                var indexA = -1;
                var indexB = -1;
                var indexCenter = -1;
                var maxDotPos = float.NegativeInfinity;
                var maxDotNeg = float.NegativeInfinity;
                for (var i = 0; i < n; i++)
                {
                    var pos = children[i].position;
                    if (pos.sqrMagnitude < 1e-12f)
                    {
                        // 原点に複数あるとエンジン側と同様に全重み 0
                        if (indexCenter >= 0)
                            return;
                        indexCenter = i;
                        continue;
                    }

                    var dir = pos.normalized;
                    var dot = Vector2.Dot(dir, input);
                    var det = dir.x * input.y - dir.y * input.x;
                    if (det > 0f)
                    {
                        if (dot > maxDotPos)
                        {
                            maxDotPos = dot;
                            indexA = i;
                        }
                    }
                    else if (dot > maxDotNeg)
                    {
                        maxDotNeg = dot;
                        indexB = i;
                    }
                }

                var centerWeight = 0f;
                var inside = indexA >= 0 && indexB >= 0;
                float wA = 0f, wB = 0f;
                if (inside)
                {
                    var a = children[indexA].position;
                    var b = children[indexB].position;
                    var triangleDet = b.y * a.x - b.x * a.y;
                    inside = triangleDet > 0f;
                    if (inside)
                    {
                        wA = (b.y * input.x - b.x * input.y) / triangleDet;
                        wB = (a.x * input.y - a.y * input.x) / triangleDet;
                        centerWeight = 1f - wA - wB;
                        if (centerWeight < 0f)
                        {
                            centerWeight = 0f;
                            var sum = wA + wB;
                            if (sum > 1e-8f)
                            {
                                wA /= sum;
                                wB /= sum;
                            }
                        }
                        else if (centerWeight > 1f)
                        {
                            centerWeight = 1f;
                            wA = 0f;
                            wB = 0f;
                        }

                        w[indexA] = wA;
                        w[indexB] = wB;
                    }
                }

                if (!inside)
                    centerWeight = 1f;

                if (indexCenter >= 0)
                    w[indexCenter] = centerWeight;
                else
                {
                    var shared = centerWeight / n;
                    for (var i = 0; i < n; i++)
                        w[i] += shared;
                }
            }

            /// <summary>Unity Freeform Directional（極座標 Gradient Band + 180° 減衰）相当。</summary>
            private static void ComputeFreeformDirectional(float[] w, IReadOnlyList<ChildMotion> children, Vector2 input)
            {
                var n = children.Count;
                var magO = input.magnitude;
                // workspace[i] = (signedAngle(child→input), magO - magI)
                var workspace = new Vector2[n];
                var magnitudes = new float[n];
                for (var i = 0; i < n; i++)
                {
                    var pi = children[i].position;
                    magnitudes[i] = pi.magnitude;
                    if (input.sqrMagnitude < 1e-12f || pi.sqrMagnitude < 1e-12f)
                        workspace[i] = new Vector2(0f, magO - magnitudes[i]);
                    else
                        workspace[i] = new Vector2(SignedAngleRad(pi, input), magO - magnitudes[i]);
                }

                for (var i = 0; i < n; i++)
                {
                    // 例から 180° 離れるほど減衰
                    var value = 1f - Mathf.Abs(workspace[i].x) * InversePi;
                    for (var j = 0; j < n && value > 0f; j++)
                    {
                        if (i == j)
                            continue;
                        value = Mathf.Min(value, FreeformDirectionalPairWeight(i, j, children, magnitudes, workspace, input));
                    }

                    w[i] = Mathf.Max(0f, value);
                }

                NormalizeOrShareEvenly(w);
            }

            private static float FreeformDirectionalPairWeight(
                int i, int j, IReadOnlyList<ChildMotion> children, float[] magnitudes, Vector2[] workspace, Vector2 input)
            {
                var magI = magnitudes[i];
                var magJ = magnitudes[j];
                var magSum = magI + magJ;
                var avgMagInv = magSum > 0f ? 2f / magSum : 0f;
                var mag = (magJ - magI) * avgMagInv;

                Vector2 vecIJ;
                if (magI < 1e-12f || magJ < 1e-12f)
                    vecIJ = new Vector2(0f, mag);
                else
                    vecIJ = new Vector2(SignedAngleRad(children[i].position, children[j].position), mag);

                var vecIO = workspace[i];
                vecIO.y *= avgMagInv;

                if (children[i].position.sqrMagnitude < 1e-12f)
                    vecIJ.x = workspace[j].x;
                else if (children[j].position.sqrMagnitude < 1e-12f)
                    vecIJ.x = workspace[i].x;
                else if (Mathf.Abs(vecIJ.x) < 1e-12f || input.sqrMagnitude < 1e-12f)
                    vecIO.x = vecIJ.x;

                var denom = Vector2.Dot(vecIJ, vecIJ);
                return denom < 1e-12f ? 1f : 1f - Vector2.Dot(vecIJ, vecIO) / denom;
            }

            /// <summary>Unity Freeform Cartesian（直交 Gradient Band）相当。</summary>
            private static void ComputeFreeformCartesian(float[] w, IReadOnlyList<ChildMotion> children, Vector2 input)
            {
                var n = children.Count;
                for (var i = 0; i < n; i++)
                {
                    var pi = children[i].position;
                    var vecIO = input - pi;
                    var value = 1f;
                    for (var j = 0; j < n && value > 0f; j++)
                    {
                        if (i == j)
                            continue;
                        var delta = children[j].position - pi;
                        var len2 = delta.sqrMagnitude;
                        if (len2 < 1e-12f)
                            continue;
                        value = Mathf.Min(value, 1f - Vector2.Dot(delta, vecIO) / len2);
                    }

                    w[i] = Mathf.Max(0f, value);
                }

                NormalizeOrShareEvenly(w);
            }

            private static float SignedAngleRad(Vector2 from, Vector2 to)
            {
                if (from.sqrMagnitude < 1e-12f || to.sqrMagnitude < 1e-12f)
                    return 0f;
                var angle = Vector2.Angle(from, to) * Mathf.Deg2Rad;
                return from.x * to.y - from.y * to.x < 0f ? -angle : angle;
            }

            private static void NormalizeOrShareEvenly(float[] w)
            {
                var sum = 0f;
                for (var i = 0; i < w.Length; i++)
                    sum += w[i];
                if (sum > 1e-6f)
                {
                    var inv = 1f / sum;
                    for (var i = 0; i < w.Length; i++)
                        w[i] *= inv;
                    return;
                }

                // 中心にアニメが無い Directional など、どこも影響 0 のときは均等分配（Unity と同じ）
                var even = 1f / w.Length;
                for (var i = 0; i < w.Length; i++)
                    w[i] = even;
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
