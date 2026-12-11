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
