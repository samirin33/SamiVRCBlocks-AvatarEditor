using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator のトランジションに対するキャプチャ・再作成・設定適用。
    /// <see cref="AnimatorTransitionMultiCopy"/> や <see cref="AnimatorStateControllerView"/>、
    /// Animator Binding（ショートカット）経由のコピー／ペーストと処理を共通化する。
    /// </summary>
    public static class AnimatorTransitionEditOperations
    {
        [Serializable]
        public sealed class TransitionSettings
        {
            public bool hasBlendSettings;
            public float duration;
            public float offset;
            public bool hasExitTime;
            public float exitTime;
            public bool hasFixedDuration;
            public TransitionInterruptionSource interruptionSource;
            public bool orderedInterruption;
            public bool canTransitionToSelf;
            /// <summary>コピー元が Any State からの遷移か（UI 表示用。旧クリップボードは false 扱い）。</summary>
            public bool isFromAnyState;
            public ConditionData[] conditions = Array.Empty<ConditionData>();
        }

        [Serializable]
        public struct ConditionData
        {
            public AnimatorConditionMode mode;
            public string parameter;
            public float threshold;
        }

        /// <summary>遷移の所在（保持しているステートマシンと遷移元の種別）。</summary>
        public sealed class TransitionLocation
        {
            public AnimatorController Controller;
            public AnimatorStateMachine StateMachine;
            public AnimatorState SourceState;
            public AnimatorStateMachine SourceStateMachine;
            public bool IsStateMachineNode;
            public bool IsAnyState;
            public bool IsEntry;
            public AnimatorTransitionBase Template;
        }

        public static TransitionSettings Capture(AnimatorTransitionBase t)
        {
            var conds = t.conditions;
            var cd = new ConditionData[conds.Length];
            for (var i = 0; i < conds.Length; i++)
            {
                cd[i] = new ConditionData
                {
                    mode = conds[i].mode,
                    parameter = conds[i].parameter,
                    threshold = conds[i].threshold
                };
            }

            if (!(t is AnimatorStateTransition st))
                return new TransitionSettings { hasBlendSettings = false, conditions = cd };

            return new TransitionSettings
            {
                hasBlendSettings = true,
                duration = st.duration,
                offset = st.offset,
                hasExitTime = st.hasExitTime,
                exitTime = st.exitTime,
                hasFixedDuration = st.hasFixedDuration,
                interruptionSource = st.interruptionSource,
                orderedInterruption = st.orderedInterruption,
                canTransitionToSelf = st.canTransitionToSelf,
                isFromAnyState = IsAnyStateTransition(st),
                conditions = cd
            };
        }

        public static void ApplyOverwrite(AnimatorTransitionBase t, TransitionSettings s)
        {
            while (t.conditions.Length > 0)
                t.RemoveCondition(t.conditions[0]);

            ApplyAdditiveConditionsOnly(t, s);

            if (!s.hasBlendSettings || !(t is AnimatorStateTransition st))
                return;

            st.duration = s.duration;
            st.offset = s.offset;
            st.hasExitTime = s.hasExitTime;
            st.exitTime = s.exitTime;
            st.hasFixedDuration = s.hasFixedDuration;
            st.interruptionSource = s.interruptionSource;
            st.orderedInterruption = s.orderedInterruption;
            if (IsAnyStateTransition(st))
                st.canTransitionToSelf = s.canTransitionToSelf;
        }

        /// <summary>この <see cref="AnimatorStateTransition"/> が Any State からの遷移かどうか。</summary>
        public static bool IsAnyStateTransition(AnimatorStateTransition transition)
        {
            if (transition == null) return false;
            var loc = FindTransitionLocation(transition, GetController(transition));
            return loc != null && loc.IsAnyState;
        }

        public static void ApplyAdditiveConditionsOnly(AnimatorTransitionBase t, TransitionSettings s)
        {
            foreach (var c in s.conditions)
                t.AddCondition(c.mode, c.threshold, c.parameter);
        }

        public static AnimatorController GetController(AnimatorTransitionBase t) =>
            AnimatorStateControllerView.ResolveOwningController(t);

        public static void MarkControllerDirty(AnimatorTransitionBase t)
        {
            var c = GetController(t);
            if (c != null)
                EditorUtility.SetDirty(c);
        }

        /// <summary>
        /// トランジションを Animator から削除する（Entry / Any State / ステート間）。
        /// </summary>
        public static bool TryDeleteTransition(AnimatorTransitionBase t, string undoLabel = "Delete Transition")
        {
            if (t == null)
                return false;

            var controller = GetController(t);
            var loc = FindTransitionLocation(t, controller);
            if (loc == null)
                return false;

            Undo.RegisterCompleteObjectUndo(controller, undoLabel);

            if (loc.IsEntry)
            {
                if (!(t is AnimatorTransition et))
                    return false;
                loc.StateMachine.RemoveEntryTransition(et);
            }
            else if (loc.IsAnyState)
            {
                if (!(t is AnimatorStateTransition ast))
                    return false;
                loc.StateMachine.RemoveAnyStateTransition(ast);
            }
            else if (loc.IsStateMachineNode)
            {
                if (loc.StateMachine == null || loc.SourceStateMachine == null || !(t is AnimatorTransition at))
                    return false;
                var list = new List<AnimatorTransition>(loc.StateMachine.GetStateMachineTransitions(loc.SourceStateMachine));
                if (!list.Remove(at))
                    return false;
                loc.StateMachine.SetStateMachineTransitions(loc.SourceStateMachine, list.ToArray());
            }
            else if (loc.SourceState != null && t is AnimatorStateTransition st)
            {
                loc.SourceState.RemoveTransition(st);
            }
            else
            {
                return false;
            }

            EditorUtility.SetDirty(controller);
            return true;
        }

        public static TransitionLocation FindTransitionLocation(AnimatorTransitionBase target, AnimatorController controller)
        {
            if (controller == null || target == null) return null;
            foreach (var layer in controller.layers)
            {
                var loc = FindInStateMachine(layer.stateMachine, target, controller);
                if (loc != null)
                    return loc;
            }

            return null;
        }

        private static TransitionLocation FindInStateMachine(AnimatorStateMachine sm, AnimatorTransitionBase target, AnimatorController controller)
        {
            TransitionLocation Found() => new TransitionLocation { Controller = controller, StateMachine = sm, Template = target };

            if (Array.IndexOf(sm.entryTransitions, target) >= 0)
            {
                var loc = Found();
                loc.IsEntry = true;
                return loc;
            }

            if (Array.IndexOf(sm.anyStateTransitions, target) >= 0)
            {
                var loc = Found();
                loc.IsAnyState = true;
                return loc;
            }

            foreach (var child in sm.states)
            {
                if (Array.IndexOf(child.state.transitions, target) < 0) continue;
                var loc = Found();
                loc.SourceState = child.state;
                return loc;
            }

            // 親が保持する子サブステート（StateMachine ブロック）を起点にした遷移
            foreach (var sub in sm.stateMachines)
            {
                if (sub.stateMachine == null)
                    continue;
                if (Array.IndexOf(sm.GetStateMachineTransitions(sub.stateMachine), target) < 0) continue;
                var loc = Found();
                loc.IsStateMachineNode = true;
                loc.SourceStateMachine = sub.stateMachine;
                return loc;
            }

            foreach (var sub in sm.stateMachines)
            {
                var loc = FindInStateMachine(sub.stateMachine, target, controller);
                if (loc != null)
                    return loc;
            }

            return null;
        }

        /// <summary>既存の <see cref="TransitionLocation.Template"/> と同一トポロジでトランジションを追加する。</summary>
        public static AnimatorTransitionBase TryCreateParallelTransition(TransitionLocation loc)
        {
            if (loc == null) return null;

            var template = loc.Template;

            if (loc.IsEntry)
            {
                if (template.destinationState != null)
                    return loc.StateMachine.AddEntryTransition(template.destinationState);
                if (template.destinationStateMachine != null)
                    return loc.StateMachine.AddEntryTransition(template.destinationStateMachine);
                return null;
            }

            if (loc.IsAnyState)
            {
                if (!(template is AnimatorStateTransition ast)) return null;
                if (ast.destinationState != null)
                    return loc.StateMachine.AddAnyStateTransition(ast.destinationState);
                if (ast.destinationStateMachine != null)
                    return loc.StateMachine.AddAnyStateTransition(ast.destinationStateMachine);
                return null;
            }

            if (loc.IsStateMachineNode)
            {
                if (loc.StateMachine == null || loc.SourceStateMachine == null)
                    return null;
                if (template is AnimatorStateTransition { isExit: true })
                    return loc.StateMachine.AddStateMachineExitTransition(loc.SourceStateMachine);
                if (template.destinationState != null)
                    return loc.StateMachine.AddStateMachineTransition(loc.SourceStateMachine, template.destinationState);
                if (template.destinationStateMachine != null)
                    return loc.StateMachine.AddStateMachineTransition(loc.SourceStateMachine, template.destinationStateMachine);
                return null;
            }

            if (loc.SourceState == null || !(template is AnimatorStateTransition st)) return null;

            if (st.isExit)
                return loc.SourceState.AddExitTransition();
            if (st.destinationStateMachine != null)
                return loc.SourceState.AddTransition(st.destinationStateMachine);
            if (st.destinationState != null)
                return loc.SourceState.AddTransition(st.destinationState);
            return null;
        }

        /// <summary>
        /// 同一ステート上の遷移配列を、<paramref name="userOrderedSelection"/> の順に並べ替える（他の遷移の位置は維持）。
        /// 遷移オブジェクトを作り直さないため、選択・Mute/Solo・参照はそのまま残る。
        /// </summary>
        public static bool TryReorderStateTransitions(
            AnimatorState state,
            IReadOnlyList<AnimatorStateTransition> userOrderedSelection,
            string undoLabel) =>
            state != null &&
            TryApplyReordered(state, state.transitions, userOrderedSelection, undoLabel, built => state.transitions = built);

        public static bool TryReorderAnyStateTransitions(
            AnimatorStateMachine stateMachine,
            IReadOnlyList<AnimatorStateTransition> userOrderedSelection,
            string undoLabel) =>
            stateMachine != null &&
            TryApplyReordered(stateMachine, stateMachine.anyStateTransitions, userOrderedSelection, undoLabel,
                built => stateMachine.anyStateTransitions = built);

        public static bool TryReorderEntryTransitions(
            AnimatorStateMachine stateMachine,
            IReadOnlyList<AnimatorTransition> userOrderedSelection,
            string undoLabel) =>
            stateMachine != null &&
            TryApplyReordered(stateMachine, stateMachine.entryTransitions, userOrderedSelection, undoLabel,
                built => stateMachine.entryTransitions = built);

        public static bool TryReorderStateMachineNodeTransitions(
            AnimatorStateMachine parentStateMachine,
            AnimatorStateMachine sourceStateMachineNode,
            IReadOnlyList<AnimatorTransition> userOrderedSelection,
            string undoLabel) =>
            parentStateMachine != null && sourceStateMachineNode != null &&
            TryApplyReordered(parentStateMachine, parentStateMachine.GetStateMachineTransitions(sourceStateMachineNode),
                userOrderedSelection, undoLabel,
                built => parentStateMachine.SetStateMachineTransitions(sourceStateMachineNode, built));

        private static bool TryApplyReordered<T>(
            UnityEngine.Object owner,
            T[] original,
            IReadOnlyList<T> ordered,
            string undoLabel,
            Action<T[]> assign) where T : UnityEngine.Object
        {
            if (!TryBuildReordered(original, ordered, out var built))
                return false;

            Undo.RegisterCompleteObjectUndo(owner, undoLabel);
            assign(built);
            EditorUtility.SetDirty(owner);
            AnimatorGraphAccess.RebuildGraph();
            return true;
        }

        /// <summary>
        /// original 内で ordered に含まれる要素が占めていた位置へ、ordered の順で詰め直した配列を作る。
        /// 並びが変わらない場合は false。
        /// </summary>
        private static bool TryBuildReordered<T>(T[] original, IReadOnlyList<T> ordered, out T[] built) where T : UnityEngine.Object
        {
            built = null;
            if (original == null || ordered == null || ordered.Count < 2)
                return false;

            var orderedIds = new HashSet<int>();
            foreach (var t in ordered)
            {
                if (t == null || !orderedIds.Add(t.GetInstanceID()))
                    return false;
            }

            var result = new T[original.Length];
            var ci = 0;
            var changed = false;
            for (var i = 0; i < original.Length; i++)
            {
                var tr = original[i];
                if (tr != null && orderedIds.Contains(tr.GetInstanceID()))
                {
                    if (ci >= ordered.Count)
                        return false;
                    result[i] = ordered[ci++];
                    if (!ReferenceEquals(result[i], tr))
                        changed = true;
                }
                else
                {
                    result[i] = tr;
                }
            }

            if (ci != ordered.Count || !changed)
                return false;

            built = result;
            return true;
        }
    }
}
