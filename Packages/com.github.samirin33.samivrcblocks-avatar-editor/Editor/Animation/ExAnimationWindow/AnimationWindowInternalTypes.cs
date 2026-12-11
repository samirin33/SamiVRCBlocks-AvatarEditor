#if UNITY_EDITOR
using System;
using System.Reflection;
using HarmonyLib;
using UnityEditor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>Animation ウィンドウ内部型のキャッシュと Harmony パッチ用の小ヘルパー。</summary>
    internal static class AnimationWindowInternalTypes
    {
        private static readonly Assembly EditorAssembly = typeof(EditorWindow).Assembly;

        public static readonly Type AnimEditor = EditorAssembly.GetType("UnityEditor.AnimEditor");
        public static readonly Type DopeSheetEditor = EditorAssembly.GetType("UnityEditorInternal.DopeSheetEditor");
        public static readonly Type State = EditorAssembly.GetType("UnityEditorInternal.AnimationWindowState");
        public static readonly Type WindowCurve = EditorAssembly.GetType("UnityEditorInternal.AnimationWindowCurve");
        public static readonly Type WindowKeyframe = EditorAssembly.GetType("UnityEditorInternal.AnimationWindowKeyframe");

        public static Type Require(Type type, string name) => type ?? throw new TypeLoadException(name);

        public static MethodInfo RequireDeclaredMethod(Type type, string name, Type[] parameters) =>
            AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

        public static HarmonyMethod Hook(Type owner, string methodName) =>
            new HarmonyMethod(AccessTools.Method(owner, methodName));
    }
}
#endif
