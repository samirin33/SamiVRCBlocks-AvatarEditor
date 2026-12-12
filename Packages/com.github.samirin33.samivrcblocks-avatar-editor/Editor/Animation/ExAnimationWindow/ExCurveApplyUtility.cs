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
    /// 選択キー間のイージングを、キー追加ではなく両端ハンドル（接線）の変更で適用する。
    /// AnimationWindowCurve → SaveCurves を正本にし、CurveEditor の CurveWrapper も同期する。
    /// </summary>
    internal static class ExCurveApplyUtility
    {
        private const float TimeEps = 1e-5f;
        private const string UndoLabel = "EX Apply Easing Handles";
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static PropertyInfo _keyTimeProp;
        private static PropertyInfo _keyCurveProp;
        private static PropertyInfo _curveBindingProp;
        private static PropertyInfo _curveClipProp;
        private static PropertyInfo _curveIsPptrProp;
        private static PropertyInfo _selectedKeysProp;
        private static MethodInfo _loadKeyframesFromClipMethod;
        private static MethodInfo _loadKeyframesFromCurveMethod;
        private static FieldInfo _keyframesField;

        public static bool TryGetSelectedKeyCount(out int count)
        {
            count = 0;
            if (!AnimationWindowReflection.TryGetAnimationWindowState(out var state))
                return false;

            EnsureReflection();
            if (!(_selectedKeysProp?.GetValue(state) is ICollection selected))
                return false;
            count = selected.Count;
            return true;
        }

        public static bool ApplyToSelectedKeys(ExEaseFamily family, ExEaseVariant variant, out string message)
        {
            message = null;
            if (!AnimationWindowReflection.TryGetAnimationWindowState(out var state))
            {
                message = "Animation ウィンドウの状態を取得できません。";
                return false;
            }

            EnsureReflection();
            if (!(_selectedKeysProp?.GetValue(state) is IEnumerable selected))
            {
                message = "選択キーを取得できません。";
                return false;
            }

            var selectedTimesByCurve = new Dictionary<object, HashSet<float>>();
            AnimationClip clip = null;
            foreach (var key in selected)
            {
                if (key == null)
                    continue;
                var curve = _keyCurveProp.GetValue(key);
                if (curve == null)
                    continue;
                if (_curveIsPptrProp != null && (bool)_curveIsPptrProp.GetValue(curve))
                    continue;

                clip = clip ?? (_curveClipProp.GetValue(curve) as AnimationClip);
                if (!selectedTimesByCurve.TryGetValue(curve, out var times))
                {
                    times = new HashSet<float>();
                    selectedTimesByCurve[curve] = times;
                }

                times.Add((float)_keyTimeProp.GetValue(key));
            }

            if (selectedTimesByCurve.Count == 0)
            {
                message = "フロートカーブのキーを2つ以上選択してください。";
                return false;
            }

            if (clip == null)
            {
                message = "クリップを編集できません。";
                return false;
            }

            if (!LoopKeyUtility.IsEditable(clip, out string blocked))
            {
                message = blocked ?? "クリップを編集できません。";
                return false;
            }

            var modifiedCurves = new List<object>();
            var modifiedBindings = new HashSet<EditorCurveBinding>();
            int appliedSegments = 0;

            foreach (var kv in selectedTimesByCurve)
            {
                var curveObj = kv.Key;
                var selectedTimes = kv.Value;
                if (selectedTimes.Count < 2)
                    continue;

                var binding = GetBinding(curveObj);
                // CurveEditor 表示中は wrapper 側のカーブを正本にする（古い wrapper の書き戻しを防ぐ）
                var animCurve = TryGetCurveEditorCurve(state, curveObj, binding)
                                ?? AnimationUtility.GetEditorCurve(clip, binding);
                if (animCurve == null || animCurve.length < 2)
                    continue;

                bool changed = false;
                for (int i = 0; i < animCurve.length - 1; i++)
                {
                    if (!ContainsTime(selectedTimes, animCurve[i].time) || !ContainsTime(selectedTimes, animCurve[i + 1].time))
                        continue;

                    if (ApplySegmentHandles(animCurve, i, i + 1, family, variant))
                    {
                        changed = true;
                        appliedSegments++;
                    }
                }

                if (!changed)
                    continue;

                ReplaceAnimationWindowKeyframes(curveObj, animCurve);
                modifiedCurves.Add(curveObj);
                modifiedBindings.Add(binding);
                WriteCurveEditorWrapper(state, binding, animCurve);
            }

            if (appliedSegments == 0 || modifiedCurves.Count == 0)
            {
                message = "隣接する選択キー区間がありません。連続するキーを2つ以上選んでください。";
                return false;
            }

            AnimationWindowReflection.SaveKeySelection(state, UndoLabel);
            AnimationWindowReflection.SaveCurves(state, clip, modifiedCurves, UndoLabel);

            // SaveCurves 後の実クリップ内容で AW / CurveEditor を揃える
            foreach (var curveObj in modifiedCurves)
            {
                ReplaceAnimationWindowKeyframesFromClip(curveObj, clip);
                var binding = GetBinding(curveObj);
                WriteSavedCurveToWrapper(state, clip, binding);
            }

            EditorUtility.SetDirty(clip);
            FinalizeCurveEditorSync(state, modifiedBindings);
            AnimationWindowReflection.ResampleAnimation(state);

            message = $"{appliedSegments} 区間のハンドルに {ExEasing.FamilyLabel(family)}" +
                      (ExEasing.HasVariants(family) ? $" {ExEasing.VariantLabel(variant)}" : "") +
                      " を適用しました。";
            return true;
        }

        private static EditorCurveBinding GetBinding(object curveObj) =>
            (EditorCurveBinding)_curveBindingProp.GetValue(curveObj);

        private static bool ContainsTime(HashSet<float> times, float time)
        {
            if (times.Contains(time))
                return true;
            foreach (var t in times)
            {
                if (Mathf.Abs(t - time) <= TimeEps)
                    return true;
            }

            return false;
        }

        private const float WeightMin = 0.0001f;

        private static bool ApplySegmentHandles(
            AnimationCurve curve,
            int i0,
            int i1,
            ExEaseFamily family,
            ExEaseVariant variant)
        {
            if (i0 < 0 || i1 <= i0 || i1 >= curve.length)
                return false;

            float dt = curve[i1].time - curve[i0].time;
            if (dt <= TimeEps)
                return false;

            float dv = curve[i1].value - curve[i0].value;
            float slopeScale = dv / dt;

            ExEasing.ApproximateCubicBezier(family, variant, out float x1, out float y1, out float x2, out float y2);

            // Unity Weighted: P1=(outWeight, outWeight*outTangent*dt), P2 は in 側
            float outWeight = Mathf.Clamp(x1, WeightMin, 1f);
            float inWeight = Mathf.Clamp(1f - x2, WeightMin, 1f);
            float outTangent;
            float inTangent;
            if (Mathf.Abs(dv) <= 1e-8f)
            {
                outTangent = 0f;
                inTangent = 0f;
            }
            else
            {
                outTangent = slopeScale * (y1 / outWeight);
                inTangent = slopeScale * ((1f - y2) / inWeight);
                if (float.IsNaN(outTangent) || float.IsInfinity(outTangent))
                    outTangent = 0f;
                if (float.IsNaN(inTangent) || float.IsInfinity(inTangent))
                    inTangent = 0f;
            }

            SetWeightedHandle(curve, i0, outgoing: true, outTangent, outWeight);
            SetWeightedHandle(curve, i1, outgoing: false, inTangent, inWeight);
            return true;
        }

        private static void SetWeightedHandle(AnimationCurve curve, int index, bool outgoing, float tangent, float weight)
        {
            if (index < 0 || index >= curve.length)
                return;

            // SetKey*TangentMode は接線・Weight を潰すので、先に両側を退避する
            var preserved = curve[index];
            AnimationUtility.SetKeyLeftTangentMode(curve, index, AnimationUtility.TangentMode.Free);
            AnimationUtility.SetKeyRightTangentMode(curve, index, AnimationUtility.TangentMode.Free);
            AnimationUtility.SetKeyBroken(curve, index, true);

            var key = curve[index];
            key.inTangent = preserved.inTangent;
            key.outTangent = preserved.outTangent;
            key.inWeight = preserved.inWeight;
            key.outWeight = preserved.outWeight;
            key.weightedMode = preserved.weightedMode;

            weight = Mathf.Clamp(weight, WeightMin, 1f);
            if (outgoing)
            {
                key.outTangent = tangent;
                key.outWeight = weight;
                key.weightedMode |= WeightedMode.Out;
            }
            else
            {
                key.inTangent = tangent;
                key.inWeight = weight;
                key.weightedMode |= WeightedMode.In;
            }

            curve.MoveKey(index, key);
        }

        private static void ReplaceAnimationWindowKeyframes(object curveObj, AnimationCurve animCurve)
        {
            if (curveObj == null || animCurve == null || _keyframesField == null || _loadKeyframesFromCurveMethod == null)
                return;

            try
            {
                _keyframesField.SetValue(curveObj, Activator.CreateInstance(_keyframesField.FieldType));
                _loadKeyframesFromCurveMethod.Invoke(curveObj, new object[] { animCurve });
            }
            catch
            {
            }
        }

        private static void ReplaceAnimationWindowKeyframesFromClip(object curveObj, AnimationClip clip)
        {
            if (curveObj == null || clip == null)
                return;

            try
            {
                if (_loadKeyframesFromClipMethod != null)
                    _loadKeyframesFromClipMethod.Invoke(curveObj, new object[] { clip });
                else
                    ReplaceAnimationWindowKeyframes(curveObj, AnimationUtility.GetEditorCurve(clip, GetBinding(curveObj)));
            }
            catch
            {
            }
        }

        private static AnimationCurve TryGetCurveEditorCurve(object state, object awCurve, EditorCurveBinding binding)
        {
            try
            {
                var wrappers = GetActiveCurveWrappers(state);
                if (wrappers == null)
                    return null;

                int awId = awCurve.GetHashCode();
                foreach (var wrapper in wrappers)
                {
                    if (wrapper == null)
                        continue;

                    int id = (int)wrapper.GetType().GetField("id").GetValue(wrapper);
                    if (id != awId && !WrapperMatchesBinding(wrapper, binding))
                        continue;

                    return GetWrapperCurve(wrapper);
                }
            }
            catch
            {
            }

            return null;
        }

        private static void WriteSavedCurveToWrapper(object state, AnimationClip clip, EditorCurveBinding binding)
        {
            var saved = AnimationUtility.GetEditorCurve(clip, binding);
            if (saved != null)
                WriteCurveEditorWrapper(state, binding, saved);
        }

        private static void WriteCurveEditorWrapper(object state, EditorCurveBinding binding, AnimationCurve source)
        {
            if (source == null)
                return;

            try
            {
                var wrappers = GetActiveCurveWrappers(state);
                if (wrappers == null)
                    return;

                foreach (var wrapper in wrappers)
                {
                    if (wrapper == null || !WrapperMatchesBinding(wrapper, binding))
                        continue;

                    var dst = GetWrapperCurve(wrapper);
                    if (dst == null)
                        continue;

                    CopyAnimationCurve(source, dst);
                    SetWrapperUnchanged(wrapper);
                    var renderer = wrapper.GetType().GetProperty("renderer")?.GetValue(wrapper);
                    renderer?.GetType().GetMethod("FlushCache")?.Invoke(renderer, null);
                }
            }
            catch
            {
            }
        }

        private static bool WrapperMatchesBinding(object wrapper, EditorCurveBinding binding)
        {
            var bindField = wrapper.GetType().GetField("binding");
            if (bindField == null)
                return false;
            var wb = (EditorCurveBinding)bindField.GetValue(wrapper);
            return wb.path == binding.path && wb.propertyName == binding.propertyName && wb.type == binding.type;
        }

        private static AnimationCurve GetWrapperCurve(object wrapper) =>
            wrapper.GetType().GetProperty("curve")?.GetValue(wrapper) as AnimationCurve;

        private static void SetWrapperUnchanged(object wrapper) =>
            wrapper.GetType().GetProperty("changed")?.SetValue(wrapper, false);

        private static void CopyAnimationCurve(AnimationCurve source, AnimationCurve destination)
        {
            // SetKey*TangentMode は接線を潰すので、モード → 接線の順で書き戻す
            destination.keys = source.keys;
            for (int i = 0; i < source.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(destination, i, AnimationUtility.GetKeyLeftTangentMode(source, i));
                AnimationUtility.SetKeyRightTangentMode(destination, i, AnimationUtility.GetKeyRightTangentMode(source, i));
                AnimationUtility.SetKeyBroken(destination, i, AnimationUtility.GetKeyBroken(source, i));

                var src = source[i];
                var dst = destination[i];
                dst.inTangent = src.inTangent;
                dst.outTangent = src.outTangent;
                dst.inWeight = src.inWeight;
                dst.outWeight = src.outWeight;
                dst.weightedMode = src.weightedMode;
                destination.MoveKey(i, dst);
            }
        }

        private static Array GetActiveCurveWrappers(object state)
        {
            return state?.GetType().GetProperty("activeCurveWrappers", AnyInstance)?.GetValue(state) as Array;
        }

        private static void FinalizeCurveEditorSync(object state, HashSet<EditorCurveBinding> modifiedBindings)
        {
            if (state == null)
                return;

            var stateType = state.GetType();
            try
            {
                stateType.GetMethod("ClearCurveWrapperCache", AnyInstance)?.Invoke(state, null);
                AnimationWindowReflection.ClearSelectedKeysCache(state);
                stateType.GetField("m_ActiveKeyframeCache", AnyInstance)?.SetValue(state, null);
                stateType.GetField("m_SelectionBoundsCache", AnyInstance)?.SetValue(state, null);
                stateType.GetField("m_ActiveCurveWrappersCache", AnyInstance)?.SetValue(state, null);

                // CurvesOnly。Everything は LoadKeyframes を呼ばない
                var refreshProp = stateType.GetProperty("refresh", AnyInstance);
                if (refreshProp != null)
                    refreshProp.SetValue(state, Enum.Parse(refreshProp.PropertyType, "CurvesOnly"));

                // OnGUI を待たず Refresh を走らせ、wrapper をクリップ同期済み AW から再生成
                stateType.GetMethod("Refresh", AnyInstance, null, Type.EmptyTypes, null)?.Invoke(state, null);

                var window = AnimationWindowHelper.GetAnimationWindow();
                var animEditor = window?.GetType().GetField("m_AnimEditor", AnyInstance)?.GetValue(window);
                animEditor?.GetType().GetMethod("UpdateCurveEditorData", AnyInstance)?.Invoke(animEditor, null);

                // 再生成後の wrapper にも保存済みカーブを書き込み、changed を落とす
                var activeClip = AnimationWindowReflection.GetActiveAnimationClip(state);
                foreach (var binding in modifiedBindings)
                    WriteSavedCurveToWrapper(state, activeClip, binding);

                var wrappers = GetActiveCurveWrappers(state);
                if (wrappers != null)
                {
                    foreach (var wrapper in wrappers)
                    {
                        if (wrapper != null)
                            SetWrapperUnchanged(wrapper);
                    }
                }
            }
            catch
            {
            }

            var repaintWindow = AnimationWindowHelper.GetAnimationWindow();
            if (repaintWindow != null)
                repaintWindow.Repaint();
        }

        private static void EnsureReflection()
        {
            if (_selectedKeysProp != null)
                return;

            _selectedKeysProp = AnimationWindowInternalTypes.State?.GetProperty("selectedKeys", AnyInstance);

            var keyType = AnimationWindowInternalTypes.WindowKeyframe;
            _keyTimeProp = keyType?.GetProperty("time");
            _keyCurveProp = keyType?.GetProperty("curve");

            var curveType = AnimationWindowInternalTypes.WindowCurve;
            _curveBindingProp = curveType?.GetProperty("binding");
            _curveClipProp = curveType?.GetProperty("clip");
            _curveIsPptrProp = curveType?.GetProperty("isPPtrCurve");
            _keyframesField = curveType?.GetField("m_Keyframes", AnyInstance);
            _loadKeyframesFromClipMethod = curveType?.GetMethod("LoadKeyframes", AnyInstance, null, new[] { typeof(AnimationClip) }, null);
            _loadKeyframesFromCurveMethod = curveType?.GetMethod("LoadKeyframes", AnyInstance, null, new[] { typeof(AnimationCurve) }, null);
        }
    }
}
#endif
