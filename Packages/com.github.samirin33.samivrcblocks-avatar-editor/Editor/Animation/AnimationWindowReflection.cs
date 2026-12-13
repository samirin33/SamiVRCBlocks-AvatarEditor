#if UNITY_EDITOR
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// UnityのAnimationWindow内部APIへリフレクションでアクセスするヘルパー。
    /// </summary>
    internal static class AnimationWindowReflection
    {
        internal const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly Type AnimationWindowType = typeof(EditorWindow).Assembly.GetType("UnityEditor.AnimationWindow");
        private static EditorWindow _cachedAnimationWindow;

        public static EditorWindow GetAnimationWindow()
        {
            if (AnimationWindowType == null) return null;
            // FindObjectsOfTypeAll は高コスト。Hierarchy 行ごと等の頻出呼び出し向けにキャッシュする。
            if (_cachedAnimationWindow != null)
                return _cachedAnimationWindow;

            var windows = (EditorWindow[])Resources.FindObjectsOfTypeAll(AnimationWindowType);
            _cachedAnimationWindow = windows.Length > 0 ? windows[0] : null;
            return _cachedAnimationWindow;
        }

        public static bool TryGetAnimationWindowState(out object state)
        {
            state = null;
            var animEditor = GetFieldValue(GetAnimationWindow(), "m_AnimEditor");
            if (animEditor == null) return false;
            state = GetFieldValue(animEditor, "m_State");
            return state != null;
        }

        public static AnimationClip GetActiveAnimationClip(object state) =>
            GetPropertyValue(state, "activeAnimationClip") as AnimationClip;

        internal static GameObject GetActiveRootGameObject(object state) =>
            GetPropertyValue(state, "activeRootGameObject") as GameObject;

        public static bool TryGetStateTime(object state, out float time)
        {
            time = 0f;
            if (state == null) return false;
            var t = state.GetType();
            foreach (var name in new[] { "time", "currentTime" })
            {
                var prop = t.GetProperty(name, InstanceFlags);
                if (prop == null || (prop.PropertyType != typeof(float) && prop.PropertyType != typeof(double)))
                    continue;
                try
                {
                    time = Convert.ToSingle(prop.GetValue(state));
                    return true;
                }
                catch (Exception)
                {
                }
            }
            return false;
        }

        public static IEnumerable GetActiveCurves(object state) => GetPropertyValue(state, "activeCurves") as IEnumerable;

        public static string GetCurvePath(object curve) => GetPropertyValue(curve, "path") as string;

        public static string GetCurvePropertyName(object curve) => GetPropertyValue(curve, "propertyName") as string;

        public static IEnumerable GetCurveKeyframes(object curve) => GetFieldValue(curve, "m_Keyframes") as IEnumerable;

        public static void SetCurveKeyframesOrder(object curve, IList keyframeObjects)
        {
            if (curve == null || keyframeObjects == null) return;

            var keyframeList = GetFieldValue(curve, "m_Keyframes");
            if (keyframeList == null) return;

            var clearMethod = keyframeList.GetType().GetMethod("Clear");
            var addMethod = keyframeList.GetType().GetMethod("Add");
            if (clearMethod == null || addMethod == null) return;

            clearMethod.Invoke(keyframeList, null);
            foreach (var kf in keyframeObjects)
                addMethod.Invoke(keyframeList, new[] { kf });
        }

        public static float GetKeyframeTime(object keyframe) => GetFloatProperty(keyframe, "time");
        public static float GetKeyframeValue(object keyframe) => GetFloatProperty(keyframe, "value");
        public static void SetKeyframeValue(object keyframe, float value) => SetPropertyValue(keyframe, "value", value);
        public static float GetKeyframeInTangent(object keyframe) => GetFloatProperty(keyframe, "inTangent");
        public static void SetKeyframeInTangent(object keyframe, float value) => SetPropertyValue(keyframe, "inTangent", value);
        public static float GetKeyframeOutTangent(object keyframe) => GetFloatProperty(keyframe, "outTangent");
        public static void SetKeyframeOutTangent(object keyframe, float value) => SetPropertyValue(keyframe, "outTangent", value);
        public static float GetKeyframeInWeight(object keyframe) => GetFloatProperty(keyframe, "inWeight");
        public static void SetKeyframeInWeight(object keyframe, float value) => SetPropertyValue(keyframe, "inWeight", value);
        public static float GetKeyframeOutWeight(object keyframe) => GetFloatProperty(keyframe, "outWeight");
        public static void SetKeyframeOutWeight(object keyframe, float value) => SetPropertyValue(keyframe, "outWeight", value);
        public static void SetKeyframeWeightedMode(object keyframe, WeightedMode mode) => SetPropertyValue(keyframe, "weightedMode", mode);

        public static void SaveKeySelection(object state, string undoLabel)
        {
            if (state == null) return;
            state.GetType().GetMethod("SaveKeySelection", InstanceFlags)?.Invoke(state, new object[] { undoLabel });
        }

        public static void SaveCurve(object state, AnimationClip clip, object curve, string undoLabel)
        {
            if (state == null || clip == null || curve == null) return;
            foreach (var m in state.GetType().GetMethods(InstanceFlags))
            {
                if (m.Name == "SaveCurve" && m.GetParameters().Length == 3)
                {
                    m.Invoke(state, new object[] { clip, curve, undoLabel });
                    return;
                }
            }
        }

        public static void SaveCurves(object state, AnimationClip clip, ICollection curves, string undoLabel)
        {
            if (state == null || clip == null || curves == null || curves.Count == 0)
                return;

            foreach (var m in state.GetType().GetMethods(InstanceFlags))
            {
                if (m.Name != "SaveCurves")
                    continue;
                var ps = m.GetParameters();
                if (ps.Length != 3
                    || !typeof(AnimationClip).IsAssignableFrom(ps[0].ParameterType)
                    || !typeof(string).IsAssignableFrom(ps[2].ParameterType))
                    continue;

                // ICollection<AnimationWindowCurve> へ詰め替える
                object typedList = curves;
                if (ps[1].ParameterType.IsGenericType)
                {
                    var elemType = ps[1].ParameterType.GetGenericArguments()[0];
                    var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elemType));
                    foreach (var curve in curves)
                        list.Add(curve);
                    typedList = list;
                }

                m.Invoke(state, new object[] { clip, typedList, undoLabel });
                return;
            }

            foreach (var curve in curves)
                SaveCurve(state, clip, curve, undoLabel);
        }

        public static void ResampleAnimation(object state)
        {
            if (state == null) return;
            state.GetType().GetMethod("ResampleAnimation", InstanceFlags)?.Invoke(state, Array.Empty<object>());
        }

        public static void ClearSelectedKeysCache(object state)
        {
            if (state == null) return;
            state.GetType().GetField("m_SelectedKeysCache", InstanceFlags)?.SetValue(state, null);
        }

        /// <summary>
        /// Animation ウィンドウの階層で選択中の行から、ルート相対パスを得る。
        /// ルート自身が選ばれているときは空文字。
        /// </summary>
        public static bool TryGetSelectedHierarchyPath(object state, out string path)
        {
            path = null;
            var hierarchyState = GetPropertyValue(state, "hierarchyState");
            var hierarchyData = GetPropertyValue(state, "hierarchyData");
            if (hierarchyState == null || hierarchyData == null)
                return false;

            if (!(GetPropertyValue(hierarchyState, "selectedIDs") is IList ids) || ids.Count == 0)
                return false;

            MethodInfo findItem = null;
            foreach (var m in hierarchyData.GetType().GetMethods(InstanceFlags))
            {
                if (m.Name != "FindItem")
                    continue;
                var parameters = m.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(int))
                {
                    findItem = m;
                    break;
                }
            }

            if (findItem == null)
                return false;

            foreach (var idObj in ids)
            {
                if (!(idObj is int id))
                    continue;

                var item = findItem.Invoke(hierarchyData, new object[] { id });
                if (item == null)
                    continue;

                var pathField = item.GetType().GetField("path", InstanceFlags);
                var itemPath = pathField != null
                    ? pathField.GetValue(item) as string
                    : GetPropertyValue(item, "path") as string;
                if (itemPath == null)
                    continue;

                path = itemPath;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Animation ウィンドウのプレビューと再生を止める。
        /// </summary>
        public static void StopAnimationWindowPreview()
        {
            var window = GetAnimationWindow();
            if (window == null)
                return;

            SetBool(window, "playing", false, includeFields: false);
            SetBool(window, "previewing", false, includeFields: false);
            if (!AnimationMode.InAnimationMode())
                return;

            if (!TryGetAnimationWindowState(out var state))
                return;

            SetBool(state, "playing", false, includeFields: false);
            SetBool(state, "previewing", false, includeFields: false);
            if (!AnimationMode.InAnimationMode())
                return;

            SetBool(state, "recording", false, includeFields: false);
            SetBool(state, "previewing", false, includeFields: false);
        }

        /// <summary>bool プロパティ（無ければ同名 / m_ 接頭辞のフィールド）を読む。読めなければ false。</summary>
        internal static bool GetBool(object target, string name)
        {
            if (target == null) return false;
            var type = target.GetType();
            var prop = type.GetProperty(name, InstanceFlags);
            if (prop != null && prop.PropertyType == typeof(bool))
            {
                try { return (bool)prop.GetValue(target); }
                catch (Exception) { }
            }
            var field = FindBoolField(type, name);
            if (field != null)
            {
                try { return (bool)field.GetValue(target); }
                catch (Exception) { }
            }
            return false;
        }

        /// <summary>書き込み可能な bool プロパティへ設定する。includeFields なら失敗時に同名 / m_ 接頭辞のフィールドへ書く。</summary>
        internal static void SetBool(object target, string name, bool value, bool includeFields)
        {
            if (target == null) return;
            var type = target.GetType();
            var prop = type.GetProperty(name, InstanceFlags);
            if (prop != null && prop.PropertyType == typeof(bool) && prop.CanWrite)
            {
                try
                {
                    prop.SetValue(target, value);
                    return;
                }
                catch (Exception)
                {
                }
            }
            if (!includeFields) return;
            var field = FindBoolField(type, name);
            if (field != null)
            {
                try { field.SetValue(target, value); }
                catch (Exception) { }
            }
        }

        private static FieldInfo FindBoolField(Type type, string name)
        {
            var field = type.GetField(name, InstanceFlags)
                        ?? type.GetField("m_" + char.ToUpperInvariant(name[0]) + name.Substring(1), InstanceFlags);
            return field != null && field.FieldType == typeof(bool) ? field : null;
        }

        private static object GetPropertyValue(object target, string name) =>
            target?.GetType().GetProperty(name, InstanceFlags)?.GetValue(target);

        private static object GetFieldValue(object target, string name) =>
            target?.GetType().GetField(name, InstanceFlags)?.GetValue(target);

        private static float GetFloatProperty(object target, string name)
        {
            if (target == null) return 0;
            var prop = target.GetType().GetProperty(name, InstanceFlags);
            return prop != null ? (float)prop.GetValue(target) : 0;
        }

        private static void SetPropertyValue(object target, string name, object value)
        {
            if (target == null) return;
            target.GetType().GetProperty(name, InstanceFlags)?.SetValue(target, value);
        }
    }
}
#endif
