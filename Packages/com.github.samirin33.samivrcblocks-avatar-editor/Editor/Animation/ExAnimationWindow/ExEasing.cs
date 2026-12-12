#if UNITY_EDITOR
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    internal enum ExEaseFamily
    {
        Linear = 0,
        Ease = 1, // Sine
        Quad = 2,
        Cubic = 3,
        Quart = 4,
        Quint = 5,
        Expo = 6,
        Circ = 7,
        Over = 8, // Back
    }

    internal enum ExEaseVariant
    {
        In = 0,
        Out = 1,
        InOut = 2,
        OutIn = 3,
    }

    /// <summary>Robert Penner 系イージング。プレビューとキー適用で共有する。</summary>
    internal static class ExEasing
    {
        public const float BackOvershoot = 1.70158f;

        public static readonly ExEaseFamily[] Families =
        {
            ExEaseFamily.Linear,
            ExEaseFamily.Ease,
            ExEaseFamily.Quad,
            ExEaseFamily.Cubic,
            ExEaseFamily.Quart,
            ExEaseFamily.Quint,
            ExEaseFamily.Expo,
            ExEaseFamily.Circ,
            ExEaseFamily.Over,
        };

        public static readonly ExEaseVariant[] Variants =
        {
            ExEaseVariant.In,
            ExEaseVariant.Out,
            ExEaseVariant.InOut,
            ExEaseVariant.OutIn,
        };

        public static string FamilyLabel(ExEaseFamily family)
        {
            switch (family)
            {
                case ExEaseFamily.Linear: return "Linear";
                case ExEaseFamily.Ease: return "Ease";
                case ExEaseFamily.Quad: return "Quad";
                case ExEaseFamily.Cubic: return "Cubic";
                case ExEaseFamily.Quart: return "Quart";
                case ExEaseFamily.Quint: return "Quint";
                case ExEaseFamily.Expo: return "Expo";
                case ExEaseFamily.Circ: return "Circ";
                case ExEaseFamily.Over: return "Over";
                default: return family.ToString();
            }
        }

        public static string VariantLabel(ExEaseVariant variant)
        {
            switch (variant)
            {
                case ExEaseVariant.In: return "In";
                case ExEaseVariant.Out: return "Out";
                case ExEaseVariant.InOut: return "InOut";
                case ExEaseVariant.OutIn: return "OutIn";
                default: return variant.ToString();
            }
        }

        public static bool HasVariants(ExEaseFamily family) => family != ExEaseFamily.Linear;

        public static float Evaluate(ExEaseFamily family, ExEaseVariant variant, float t)
        {
            t = Mathf.Clamp01(t);
            if (family == ExEaseFamily.Linear)
                return t;

            switch (variant)
            {
                case ExEaseVariant.In:
                    return EaseIn(family, t);
                case ExEaseVariant.Out:
                    return EaseOut(family, t);
                case ExEaseVariant.InOut:
                    return EaseInOut(family, t);
                case ExEaseVariant.OutIn:
                    return t < 0.5f
                        ? EaseOut(family, t * 2f) * 0.5f
                        : EaseIn(family, (t - 0.5f) * 2f) * 0.5f + 0.5f;
                default:
                    return t;
            }
        }

        public static float EvaluateDerivative(ExEaseFamily family, ExEaseVariant variant, float t)
        {
            const float eps = 1e-4f;
            t = Mathf.Clamp01(t);
            float lo = Mathf.Max(0f, t - eps);
            float hi = Mathf.Min(1f, t + eps);
            float dt = hi - lo;
            return dt > 1e-8f ? (Evaluate(family, variant, hi) - Evaluate(family, variant, lo)) / dt : 0f;
        }

        /// <summary>
        /// 単位時間のイージング f(t) を、Unity Weighted ハンドル用の立方ベジエ (x1,y1,x2,y2) で近似する。
        /// 端点は (0,0)→(1,1)。CSS cubic-bezier と同じ解釈。
        /// </summary>
        public static void ApproximateCubicBezier(
            ExEaseFamily family,
            ExEaseVariant variant,
            out float x1,
            out float y1,
            out float x2,
            out float y2)
        {
            if (family == ExEaseFamily.Linear)
            {
                x1 = y1 = 1f / 3f;
                x2 = y2 = 2f / 3f;
                return;
            }

            // 粗い格子で x1/x2 を探し、各候補では y1/y2 を最小二乗で解く
            float bestError = float.MaxValue;
            x1 = 0.25f;
            y1 = 0f;
            x2 = 0.75f;
            y2 = 1f;

            const int samples = 20;
            for (int ix = 1; ix <= 9; ix++)
            {
                float candX1 = ix * 0.1f;
                for (int jx = ix + 1; jx <= 9; jx++)
                {
                    float candX2 = jx * 0.1f;
                    if (!TrySolveBezierY(family, variant, candX1, candX2, samples, out float candY1, out float candY2, out float error))
                        continue;
                    if (error >= bestError)
                        continue;
                    bestError = error;
                    x1 = candX1;
                    y1 = candY1;
                    x2 = candX2;
                    y2 = candY2;
                }
            }

            // 最良点の近傍を細かく再探索
            float refineX1 = x1;
            float refineX2 = x2;
            for (int ix = -2; ix <= 2; ix++)
            {
                float candX1 = Mathf.Clamp(refineX1 + ix * 0.02f, 0.02f, 0.95f);
                for (int jx = -2; jx <= 2; jx++)
                {
                    float candX2 = Mathf.Clamp(refineX2 + jx * 0.02f, candX1 + 0.02f, 0.98f);
                    if (!TrySolveBezierY(family, variant, candX1, candX2, samples, out float candY1, out float candY2, out float error))
                        continue;
                    if (error >= bestError)
                        continue;
                    bestError = error;
                    x1 = candX1;
                    y1 = candY1;
                    x2 = candX2;
                    y2 = candY2;
                }
            }

            x1 = Mathf.Clamp(x1, 0.0001f, 1f);
            x2 = Mathf.Clamp(x2, 0.0001f, 1f);
            if (x2 <= x1)
                x2 = Mathf.Min(1f, x1 + 0.0001f);
        }

        private static bool TrySolveBezierY(
            ExEaseFamily family,
            ExEaseVariant variant,
            float x1,
            float x2,
            int samples,
            out float y1,
            out float y2,
            out float error)
        {
            y1 = 0f;
            y2 = 1f;
            error = float.MaxValue;

            // By(s) - base(s) = A1(s)*y1 + A2(s)*y2 の正規方程式
            float s11 = 0f, s12 = 0f, s22 = 0f, b1 = 0f, b2 = 0f;
            for (int i = 1; i < samples; i++)
            {
                float t = i / (float)samples;
                float s = SolveBezierTime(t, x1, x2);
                float omt = 1f - s;
                float a1 = 3f * omt * omt * s;
                float a2 = 3f * omt * s * s;
                float target = Evaluate(family, variant, t) - (omt * omt * omt * 0f) - (s * s * s * 1f);
                s11 += a1 * a1;
                s12 += a1 * a2;
                s22 += a2 * a2;
                b1 += a1 * target;
                b2 += a2 * target;
            }

            float det = s11 * s22 - s12 * s12;
            if (Mathf.Abs(det) < 1e-10f)
                return false;

            y1 = (b1 * s22 - b2 * s12) / det;
            y2 = (s11 * b2 - s12 * b1) / det;

            error = 0f;
            for (int i = 1; i < samples; i++)
            {
                float t = i / (float)samples;
                float approx = EvaluateCubicBezier(t, x1, y1, x2, y2);
                float d = approx - Evaluate(family, variant, t);
                error += d * d;
            }

            return true;
        }

        /// <summary>CSS cubic-bezier と同じく、時刻 t に対する Y を返す。</summary>
        public static float EvaluateCubicBezier(float t, float x1, float y1, float x2, float y2)
        {
            t = Mathf.Clamp01(t);
            float s = SolveBezierTime(t, x1, x2);
            return Bernstein(s, 0f, y1, y2, 1f);
        }

        private static float SolveBezierTime(float t, float x1, float x2)
        {
            if (t <= 0f)
                return 0f;
            if (t >= 1f)
                return 1f;

            float s = t;
            for (int i = 0; i < 10; i++)
            {
                float x = Bernstein(s, 0f, x1, x2, 1f);
                float dx = BernsteinDerivative(s, 0f, x1, x2, 1f);
                float err = x - t;
                if (Mathf.Abs(err) <= 1e-6f)
                    return s;
                if (Mathf.Abs(dx) < 1e-6f)
                    break;
                s = Mathf.Clamp01(s - err / dx);
            }

            float lo = 0f;
            float hi = 1f;
            for (int i = 0; i < 20; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (Bernstein(mid, 0f, x1, x2, 1f) < t)
                    lo = mid;
                else
                    hi = mid;
            }

            return (lo + hi) * 0.5f;
        }

        private static float Bernstein(float u, float p0, float p1, float p2, float p3)
        {
            float s = 1f - u;
            float ss = s * s;
            float uu = u * u;
            return (ss * s * p0) + (3f * ss * u * p1) + (3f * s * uu * p2) + (uu * u * p3);
        }

        private static float BernsteinDerivative(float u, float p0, float p1, float p2, float p3)
        {
            float s = 1f - u;
            return (3f * s * s * (p1 - p0)) + (6f * s * u * (p2 - p1)) + (3f * u * u * (p3 - p2));
        }

        private static float EaseIn(ExEaseFamily family, float t)
        {
            switch (family)
            {
                case ExEaseFamily.Ease: return 1f - Mathf.Cos(t * Mathf.PI * 0.5f);
                case ExEaseFamily.Quad: return t * t;
                case ExEaseFamily.Cubic: return t * t * t;
                case ExEaseFamily.Quart: return t * t * t * t;
                case ExEaseFamily.Quint: return t * t * t * t * t;
                case ExEaseFamily.Expo: return t <= 0f ? 0f : Mathf.Pow(2f, 10f * (t - 1f));
                case ExEaseFamily.Circ: return 1f - Mathf.Sqrt(Mathf.Max(0f, 1f - t * t));
                case ExEaseFamily.Over: return t * t * ((BackOvershoot + 1f) * t - BackOvershoot);
                default: return t;
            }
        }

        private static float EaseOut(ExEaseFamily family, float t) => 1f - EaseIn(family, 1f - t);

        private static float EaseInOut(ExEaseFamily family, float t) =>
            t < 0.5f ? EaseIn(family, t * 2f) * 0.5f : EaseOut(family, (t - 0.5f) * 2f) * 0.5f + 0.5f;
    }
}
#endif
