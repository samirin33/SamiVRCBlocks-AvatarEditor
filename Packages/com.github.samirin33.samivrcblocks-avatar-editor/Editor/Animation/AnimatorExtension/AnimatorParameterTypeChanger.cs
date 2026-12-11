using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterUsageFinder;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// パラメーターの型を変更し、遷移条件を新しい型で表せる形へ書き換える。
    /// 変更前に、書き換わる条件・使えなくなる参照（BlendTree / ステートの Speed 等）を一覧で確認させる。
    /// </summary>
    internal static class AnimatorParameterTypeChanger
    {
        private const int MaxListedChanges = 25;

        /// <summary>複数のパラメーターの型をまとめて変更する。確認ダイアログは 1 回だけ表示し、Undo も 1 操作にまとめる。</summary>
        public static void ChangeTypes(AnimatorController controller, IReadOnlyList<string> parameterNames, AnimatorControllerParameterType newType)
        {
            if (controller == null || parameterNames == null)
                return;
            var targets = parameterNames
                .Where(n => controller.parameters.Any(p => p.name == n && p.type != newType))
                .Distinct()
                .ToList();
            if (targets.Count == 0)
                return;
            if (targets.Count == 1)
            {
                ChangeType(controller, targets[0], newType);
                return;
            }

            var message = $"{targets.Count} 個のパラメーターの型を {newType} に変更します。\n遷移条件・BlendTree などの使用箇所も新しい型に合わせて書き換わります。\n\n" +
                          BulletList(targets, MaxListedChanges);
            if (!EditorUtility.DisplayDialog("パラメーターの型を変更", message, "変更", "キャンセル"))
                return;

            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            foreach (var n in targets)
                ChangeType(controller, n, newType, confirm: false);
            Undo.CollapseUndoOperations(group);
        }

        public static void ChangeType(AnimatorController controller, string parameterName, AnimatorControllerParameterType newType, bool confirm = true)
        {
            if (controller == null || string.IsNullOrEmpty(parameterName))
                return;
            var parameters = controller.parameters;
            var idx = Array.FindIndex(parameters, p => p.name == parameterName);
            if (idx < 0)
                return;
            var oldType = parameters[idx].type;
            if (oldType == newType)
                return;

            var report = new List<string>();
            var edits = new List<(AnimatorTransitionBase transition, AnimatorCondition[] conditions)>();
            foreach (var (transition, label) in EnumerateTransitions(controller))
            {
                var changed = false;
                var next = new List<AnimatorCondition>();
                foreach (var c in transition.conditions)
                {
                    if (c.parameter != parameterName)
                    {
                        next.Add(c);
                        continue;
                    }

                    if (TryConvert(c, newType, out var converted))
                    {
                        next.Add(converted);
                        if (converted.mode != c.mode || !Mathf.Approximately(converted.threshold, c.threshold))
                        {
                            changed = true;
                            report.Add($"{label}：{Describe(c, oldType)} → {Describe(converted, newType)}");
                        }
                    }
                    else
                    {
                        changed = true;
                        report.Add($"{label}：{Describe(c, oldType)} → 削除（{newType} では表せません）");
                    }
                }

                if (changed)
                    edits.Add((transition, next.ToArray()));
            }

            report.AddRange(CollectReferenceWarnings(controller, parameterName, newType));

            var message = $"パラメーター「{parameterName}」の型を {oldType} から {newType} に変更します。" +
                          (report.Count == 0
                              ? "\n\n使用箇所への影響はありません。"
                              : $"\n\n次の {report.Count} 件の使用箇所が影響を受けます:\n" + BulletList(report, MaxListedChanges));
            if (confirm && !EditorUtility.DisplayDialog("パラメーターの型を変更", message, "変更", "キャンセル"))
                return;

            var undoObjects = new List<Object> { controller };
            undoObjects.AddRange(edits.Select(e => (Object)e.transition));
            Undo.RegisterCompleteObjectUndo(undoObjects.Distinct().ToArray(), "Change Parameter Type");

            var p = parameters[idx];
            ConvertDefault(p, oldType, newType);
            p.type = newType;
            controller.parameters = parameters;
            foreach (var (transition, conditions) in edits)
            {
                transition.conditions = conditions;
                EditorUtility.SetDirty(transition);
            }

            EditorUtility.SetDirty(controller);
            AnimatorGraphAccess.RebuildGraph();
            AnimatorTransitionPasteboard.NotifyTransitionsChanged();
        }

        private static void ConvertDefault(AnimatorControllerParameter p, AnimatorControllerParameterType from, AnimatorControllerParameterType to)
        {
            var asFloat = from switch
            {
                AnimatorControllerParameterType.Float => p.defaultFloat,
                AnimatorControllerParameterType.Int => p.defaultInt,
                _ => p.defaultBool ? 1f : 0f
            };
            switch (to)
            {
                case AnimatorControllerParameterType.Float:
                    p.defaultFloat = asFloat;
                    break;
                case AnimatorControllerParameterType.Int:
                    p.defaultInt = Mathf.RoundToInt(asFloat);
                    break;
                case AnimatorControllerParameterType.Bool:
                    p.defaultBool = !Mathf.Approximately(asFloat, 0f);
                    break;
                case AnimatorControllerParameterType.Trigger:
                    p.defaultBool = false;
                    break;
            }
        }

        /// <summary>条件を新しい型の同等な条件へ変換する（表せない場合は false）。</summary>
        private static bool TryConvert(AnimatorCondition c, AnimatorControllerParameterType to, out AnimatorCondition result)
        {
            result = c;
            var t = c.threshold;
            switch (to)
            {
                case AnimatorControllerParameterType.Float:
                    switch (c.mode)
                    {
                        case AnimatorConditionMode.Greater:
                        case AnimatorConditionMode.Less:
                            return true;
                        case AnimatorConditionMode.If:
                            result.mode = AnimatorConditionMode.Greater;
                            result.threshold = 0.5f;
                            return true;
                        case AnimatorConditionMode.IfNot:
                            result.mode = AnimatorConditionMode.Less;
                            result.threshold = 0.5f;
                            return true;
                        default:
                            return false;
                    }
                case AnimatorControllerParameterType.Int:
                    switch (c.mode)
                    {
                        case AnimatorConditionMode.Greater:
                            result.threshold = Mathf.Floor(t);
                            return true;
                        case AnimatorConditionMode.Less:
                            result.threshold = Mathf.Ceil(t);
                            return true;
                        case AnimatorConditionMode.Equals:
                        case AnimatorConditionMode.NotEqual:
                            result.threshold = Mathf.Round(t);
                            return true;
                        case AnimatorConditionMode.If:
                            result.mode = AnimatorConditionMode.NotEqual;
                            result.threshold = 0f;
                            return true;
                        case AnimatorConditionMode.IfNot:
                            result.mode = AnimatorConditionMode.Equals;
                            result.threshold = 0f;
                            return true;
                        default:
                            return false;
                    }
                case AnimatorControllerParameterType.Bool:
                    result.threshold = 0f;
                    result.mode = IsTruthy(c) ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot;
                    return true;
                case AnimatorControllerParameterType.Trigger:
                    result.threshold = 0f;
                    result.mode = AnimatorConditionMode.If;
                    return IsTruthy(c);
                default:
                    return false;
            }
        }

        /// <summary>「値が 0 でない / 真」を判定する条件か。</summary>
        private static bool IsTruthy(AnimatorCondition c) => c.mode switch
        {
            AnimatorConditionMode.If => true,
            AnimatorConditionMode.IfNot => false,
            AnimatorConditionMode.Greater => true,
            AnimatorConditionMode.Less => false,
            AnimatorConditionMode.Equals => !Mathf.Approximately(c.threshold, 0f),
            AnimatorConditionMode.NotEqual => Mathf.Approximately(c.threshold, 0f),
            _ => true
        };

        private static string Describe(AnimatorCondition c, AnimatorControllerParameterType type)
        {
            if (c.mode is AnimatorConditionMode.If or AnimatorConditionMode.IfNot)
                return type == AnimatorControllerParameterType.Trigger ? "Trigger" : c.mode == AnimatorConditionMode.If ? "true" : "false";
            var op = c.mode switch
            {
                AnimatorConditionMode.Greater => ">",
                AnimatorConditionMode.Less => "<",
                AnimatorConditionMode.Equals => "==",
                AnimatorConditionMode.NotEqual => "!=",
                _ => c.mode.ToString()
            };
            var value = type == AnimatorControllerParameterType.Int
                ? Mathf.RoundToInt(c.threshold).ToString(CultureInfo.InvariantCulture)
                : c.threshold.ToString("0.###", CultureInfo.InvariantCulture);
            return $"{op} {value}";
        }

        private static IEnumerable<string> CollectReferenceWarnings(AnimatorController controller, string name, AnimatorControllerParameterType newType)
        {
            var seenTrees = new HashSet<BlendTree>();
            foreach (var (state, layer) in AnimatorControllerWalker.EnumerateStates(controller))
            {
                var where = $"{layer.name}/{state.name}";
                if (newType != AnimatorControllerParameterType.Float)
                {
                    if (state.speedParameterActive && state.speedParameter == name)
                        yield return $"{where}：Speed の Multiplier は Float のみ有効です";
                    if (state.timeParameterActive && state.timeParameter == name)
                        yield return $"{where}：Motion Time は Float のみ有効です";
                    if (state.cycleOffsetParameterActive && state.cycleOffsetParameter == name)
                        yield return $"{where}：Cycle Offset は Float のみ有効です";
                }

                if (newType != AnimatorControllerParameterType.Bool && state.mirrorParameterActive && state.mirrorParameter == name)
                    yield return $"{where}：Mirror は Bool のみ有効です";

                if (newType == AnimatorControllerParameterType.Float)
                    continue;
                foreach (var tree in AnimatorControllerWalker.EnumerateBlendTrees(state.motion))
                {
                    if (!seenTrees.Add(tree))
                        continue;
                    var usesDirect = tree.blendType == BlendTreeType.Direct && tree.children.Any(ch => ch.directBlendParameter == name);
                    if (tree.blendParameter == name || tree.blendParameterY == name || usesDirect)
                        yield return $"BlendTree「{tree.name}」：Float 以外のパラメーターは使えません（参照は残ります）";
                }
            }
        }

        /// <summary>"- " 始まりの箇条書き。max 件を超えた分は件数だけ示す。</summary>
        internal static string BulletList(IReadOnlyCollection<string> items, int max) =>
            "- " + string.Join("\n- ", items.Take(max)) + (items.Count > max ? $"\n…ほか {items.Count - max} 件" : "");

        /// <summary>コントローラー内のすべての遷移と、確認ダイアログ用の「遷移元 → 遷移先」表記。</summary>
        private static IEnumerable<(AnimatorTransitionBase transition, string label)> EnumerateTransitions(AnimatorController controller)
        {
            var seen = new HashSet<AnimatorTransitionBase>();
            foreach (var layer in controller.layers)
            {
                foreach (var item in EnumerateTransitions(layer.stateMachine, layer.name))
                {
                    if (item.transition != null && seen.Add(item.transition))
                        yield return item;
                }
            }
        }

        private static IEnumerable<(AnimatorTransitionBase transition, string label)> EnumerateTransitions(AnimatorStateMachine sm, string layerName)
        {
            if (sm == null)
                yield break;
            foreach (var cs in sm.states)
            {
                if (cs.state == null)
                    continue;
                foreach (var t in cs.state.transitions)
                    yield return (t, $"[{layerName}] {cs.state.name} → {Dest(t)}");
            }

            foreach (var t in sm.anyStateTransitions)
                yield return (t, $"[{layerName}] Any State → {Dest(t)}");
            foreach (var t in sm.entryTransitions)
                yield return (t, $"[{layerName}] Entry ({sm.name}) → {Dest(t)}");
            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine == null)
                    continue;
                foreach (var t in sm.GetStateMachineTransitions(child.stateMachine))
                    yield return (t, $"[{layerName}] {child.stateMachine.name} → {Dest(t)}");
                foreach (var item in EnumerateTransitions(child.stateMachine, layerName))
                    yield return item;
            }
        }
    }
}
