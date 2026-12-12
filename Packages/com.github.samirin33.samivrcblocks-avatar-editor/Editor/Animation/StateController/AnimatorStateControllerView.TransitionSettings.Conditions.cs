using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using AnimatorControllerParameter = UnityEngine.AnimatorControllerParameter;
using AnimatorControllerParameterType = UnityEngine.AnimatorControllerParameterType;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private void DrawConditionListEditor(List<AnimatorTransitionBase> transitions)
        {
            if (transitions == null || transitions.Count == 0)
                return;

            var menuControllers = GetControllersForParameterMenu();
            if (menuControllers.Count == 0)
                menuControllers = CollectAnimatorControllers(transitions);

            _conditionEditTargetTransitions = transitions;
            _conditionEditMenuControllers = menuControllers;

            EnsureConditionReorderableList();
            _reorderConditions.DoLayoutList();

            bool addCondition;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                addCondition = AnimatorUi.IconButton(SamirinUi.Icons.Add, "条件を追加", 28f);
            }

            if (!addCondition)
                return;

            RegisterUndoTransitions(transitions, "Add Animator Condition");
            var transitionCtrls = CollectAnimatorControllers(transitions);
            var newRow = CreateConditionRowOnAdd(menuControllers, transitionCtrls, _conditionBuffer);
            var pType = ResolveParameterType(menuControllers.Count > 0 ? menuControllers : transitionCtrls, newRow.parameter);
            if (!string.IsNullOrEmpty(newRow.parameter))
                newRow.threshold = SanitizeThresholdForMode(pType, newRow.mode, newRow.threshold);
            _conditionBuffer.Add(newRow);
            ApplyConditionBufferToTransitions(transitions);
        }

        /// <summary>条件バッファの内容で各トランジションの条件を置き換え、コントローラーを保存対象にする。Undo 登録は呼び出し側で行う。</summary>
        private void ApplyConditionBufferToTransitions(List<AnimatorTransitionBase> transitions)
        {
            foreach (var t in transitions)
            {
                if (t == null) continue;
                while (t.conditions.Length > 0)
                    t.RemoveCondition(t.conditions[0]);

                foreach (var r in _conditionBuffer)
                    t.AddCondition(r.mode, r.threshold, r.parameter);
            }

            MarkTransitionsDirty(transitions);
        }

        private void SyncConditionBufferFromTransition(AnimatorTransitionBase t)
        {
            _conditionBuffer.Clear();
            if (t?.conditions == null)
                return;
            _conditionBuffer.AddRange(t.conditions.Select(c => new ConditionEditRow
            {
                mode = c.mode,
                parameter = c.parameter,
                threshold = c.threshold
            }));
        }

        private void EnsureConditionReorderableList()
        {
            if (_reorderConditions != null && ReferenceEquals(_reorderConditions.list, _conditionBuffer))
            {
                ApplyReorderableListCompactChrome(_reorderConditions);
                return;
            }

            _reorderConditions = new ReorderableList(_conditionBuffer, typeof(ConditionEditRow), true, false, false, false)
            {
                drawElementCallback = DrawConditionReorderElement,
                elementHeightCallback = _ => EditorGUIUtility.singleLineHeight + 4f
            };

            ApplyReorderableListCompactChrome(_reorderConditions);

            _reorderConditions.onReorderCallbackWithDetails = (_, oldIndex, newIndex) =>
            {
                if (oldIndex == newIndex)
                    return;
                var tr = _conditionEditTargetTransitions;
                if (tr == null || tr.Count == 0)
                    return;
                RegisterUndoTransitions(tr, "Reorder Animator Conditions");
                ApplyConditionBufferToTransitions(tr);
            };
        }

        /// <summary>
        /// ReorderableList 要素は GUILayout ではなく EditorGUI（Rect 指定）のみで描画する（表示されない問題の回避）。
        /// </summary>
        private void DrawConditionReorderElement(Rect outer, int idx, bool isActive, bool isFocused)
        {
            var transitions = _conditionEditTargetTransitions;
            if (transitions == null || idx < 0 || idx >= _conditionBuffer.Count)
                return;
            var menuControllers = _conditionEditMenuControllers ?? new List<AnimatorController>();

            var row = _conditionBuffer[idx];
            var newMode = row.mode;
            var newTh = row.threshold;

            var pType = ResolveParameterType(menuControllers, row.parameter);
            var allowedModes = GetAllowedModes(pType);
            if (!allowedModes.Contains(newMode))
                newMode = allowedModes[0];

            var modeLabels = allowedModes.Select(m => new GUIContent(FormatConditionModeDisplay(m))).ToArray();
            var modeIdx = Mathf.Max(0, Array.IndexOf(allowedModes, newMode));

            const float pad = 2f;
            var lineH = EditorGUIUtility.singleLineHeight;
            var inner = new Rect(outer.x + pad, outer.y + pad, outer.width - pad * 2f, outer.height - pad * 2f);
            if (inner.width < 10f || inner.height < lineH)
                return;

            EditorGUI.DrawRect(new Rect(outer.x + 1f, outer.y + 1f, outer.width - 2f, outer.height - 2f),
                EditorGUIUtility.isProSkin ? new Color(0.18f, 0.18f, 0.18f, 0.35f) : new Color(0.85f, 0.85f, 0.85f, 0.5f));

            const float modeW = 64f;
            const float delW = 22f;
            const float gap = 4f;
            const float valueClusterW = 70f;
            var y = inner.y + (inner.height - lineH) * 0.5f;

            var rDel = new Rect(inner.xMax - delW, y, delW, lineH);
            var rVal = new Rect(rDel.x - gap - valueClusterW, y, valueClusterW, lineH);
            var rMode = new Rect(rVal.x - gap - modeW, y, modeW, lineH);
            var rParam = new Rect(inner.x, y, Mathf.Max(32f, rMode.x - gap - inner.x), lineH);

            EditorGUI.BeginChangeCheck();
            var newParam = DrawTextOrSelectFieldInlineRect(rParam, row.parameter, CollectSortedParameterNames(menuControllers));
            var paramChanged = EditorGUI.EndChangeCheck();
            if (paramChanged)
            {
                pType = ResolveParameterType(menuControllers, newParam);
                allowedModes = GetAllowedModes(pType);
                if (!allowedModes.Contains(newMode))
                    newMode = allowedModes[0];
            }

            EditorGUI.BeginChangeCheck();
            var picked = EditorGUI.Popup(rMode, modeIdx, modeLabels);
            var modePopupChanged = EditorGUI.EndChangeCheck();
            if (modePopupChanged && picked >= 0 && picked < allowedModes.Length)
                newMode = allowedModes[picked];

            var valueChanged = DrawConditionValueFieldRect(rVal, pType, ref newMode, ref newTh);

            if (GUI.Button(rDel, SamirinUi.Icon(SamirinUi.Icons.Delete, "削除")))
            {
                EditorApplication.delayCall += () =>
                {
                    if (idx >= _conditionBuffer.Count)
                        return;
                    RegisterUndoTransitions(transitions, "Remove Animator Condition");
                    _conditionBuffer.RemoveAt(idx);
                    ApplyConditionBufferToTransitions(transitions);
                };
            }

            if (modePopupChanged || paramChanged || valueChanged || newMode != row.mode ||
                !string.Equals(newParam, row.parameter) || Mathf.Abs(newTh - row.threshold) > 0.0001f)
            {
                _conditionBuffer[idx] = new ConditionEditRow
                {
                    mode = newMode,
                    parameter = newParam,
                    threshold = SanitizeThresholdForMode(pType, newMode, newTh)
                };
                RegisterUndoTransitions(transitions, "Edit Animator Condition");
                ApplyConditionBufferToTransitions(transitions);
            }
        }

        private static bool DrawConditionValueFieldRect(Rect r, AnimatorControllerParameterType? pType,
            ref AnimatorConditionMode mode, ref float threshold)
        {
            var lineH = EditorGUIUtility.singleLineHeight;
            if (pType == AnimatorControllerParameterType.Trigger)
            {
                GUI.Label(new Rect(r.x, r.y, 18f, lineH), "—");
                return false;
            }

            EditorGUI.BeginChangeCheck();
            switch (pType)
            {
                case AnimatorControllerParameterType.Bool:
                {
                    var on = EditorGUI.Toggle(new Rect(r.x, r.y, 28f, lineH), mode == AnimatorConditionMode.If);
                    if (!EditorGUI.EndChangeCheck())
                        return false;
                    mode = on ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot;
                    threshold = on ? 1f : 0f;
                    return true;
                }
                case AnimatorControllerParameterType.Int:
                {
                    var iv = EditorGUI.IntField(new Rect(r.x, r.y, 36f, lineH), Mathf.RoundToInt(threshold));
                    if (!EditorGUI.EndChangeCheck())
                        return false;
                    threshold = iv;
                    return true;
                }
                default:
                {
                    var fv = EditorGUI.FloatField(new Rect(r.x, r.y, 36f, lineH), threshold);
                    if (!EditorGUI.EndChangeCheck())
                        return false;
                    threshold = fv;
                    return true;
                }
            }
        }

        /// <summary>
        /// 1 件目: コントローラー先頭パラメーターに「真」と 0 相当のしきい値（型に応じたモード）。
        /// 2 件目以降: 直前の行を複製。
        /// </summary>
        private static ConditionEditRow CreateConditionRowOnAdd(
            List<AnimatorController> menuControllers,
            List<AnimatorController> transitionControllers,
            List<ConditionEditRow> buffer)
        {
            if (buffer.Count > 0)
                return buffer[buffer.Count - 1];

            var fallback = new ConditionEditRow { mode = AnimatorConditionMode.Equals, parameter = "", threshold = 0f };
            var ctrls = menuControllers != null && menuControllers.Count > 0 ? menuControllers : transitionControllers;
            if (ctrls == null)
                return fallback;

            if (Samirin33.AvatarEditor.Animation.Editor.AnimatorDefaultSetting.TryGetPreferredConditionSeed(
                    ctrls, out var preferredParam, out var preferredMode, out var preferredThreshold))
            {
                return new ConditionEditRow
                {
                    mode = preferredMode,
                    parameter = preferredParam,
                    threshold = preferredThreshold
                };
            }

            var first = ctrls.FirstOrDefault(c => c?.parameters != null && c.parameters.Length > 0);
            return first != null ? BuildConditionFromAnimatorParameter(first.parameters[0]) : fallback;
        }

        /// <summary>
        /// Bool: If・しきい値 0（適用時に Sanitize で真として整合）。Float: Greater・0。Int: Equals・0。Trigger: If・0。
        /// </summary>
        private static ConditionEditRow BuildConditionFromAnimatorParameter(AnimatorControllerParameter p) =>
            new ConditionEditRow
            {
                mode = p.type switch
                {
                    AnimatorControllerParameterType.Bool or AnimatorControllerParameterType.Trigger => AnimatorConditionMode.If,
                    AnimatorControllerParameterType.Float => AnimatorConditionMode.Greater,
                    _ => AnimatorConditionMode.Equals
                },
                parameter = p.name,
                threshold = 0f
            };

        private List<AnimatorController> GetControllersForParameterMenu() =>
            _outgoing.Concat(_incoming)
                .Select(row => row.group?.controller)
                .Where(c => c != null)
                .Distinct()
                .ToList();

        private static AnimatorControllerParameterType? ResolveParameterType(
            IReadOnlyList<AnimatorController> controllers,
            string parameterName)
        {
            if (string.IsNullOrEmpty(parameterName) || controllers == null)
                return null;

            foreach (var c in controllers)
            {
                if (c == null)
                    continue;
                foreach (var p in c.parameters)
                {
                    if (p.name == parameterName)
                        return p.type;
                }
            }

            return null;
        }

        /// <summary>
        /// If / IfNot は UI 上「Equals」「Not Equals」。数値の Equals / NotEqual は「==」「!=」で If 系と区別する。
        /// </summary>
        private static string FormatConditionModeDisplay(AnimatorConditionMode m) => m switch
        {
            AnimatorConditionMode.If => "True",
            AnimatorConditionMode.IfNot => "False",
            AnimatorConditionMode.Equals => "Equals",
            AnimatorConditionMode.NotEqual => "Not Equals",
            _ => m.ToString()
        };

        private static AnimatorConditionMode[] GetAllowedModes(AnimatorControllerParameterType? pType) => pType switch
        {
            AnimatorControllerParameterType.Bool or AnimatorControllerParameterType.Trigger =>
                new[] { AnimatorConditionMode.If, AnimatorConditionMode.IfNot },
            AnimatorControllerParameterType.Float =>
                new[] { AnimatorConditionMode.Greater, AnimatorConditionMode.Less },
            AnimatorControllerParameterType.Int =>
                new[] { AnimatorConditionMode.Greater, AnimatorConditionMode.Less, AnimatorConditionMode.Equals, AnimatorConditionMode.NotEqual },
            _ => (AnimatorConditionMode[])Enum.GetValues(typeof(AnimatorConditionMode))
        };

        private static float SanitizeThresholdForMode(AnimatorControllerParameterType? pType, AnimatorConditionMode mode,
            float threshold) => pType switch
        {
            AnimatorControllerParameterType.Int => Mathf.Round(threshold),
            AnimatorControllerParameterType.Bool => mode == AnimatorConditionMode.If ? 1f : 0f,
            _ => threshold
        };
    }
}
