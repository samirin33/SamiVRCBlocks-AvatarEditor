using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using AnimatorControllerParameterType = UnityEngine.AnimatorControllerParameterType;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private static List<string> GetFloatParameterNames(AnimatorController controller)
        {
            if (controller == null || controller.parameters == null)
                return new List<string>();
            return controller.parameters
                .Where(p => p != null && p.type == AnimatorControllerParameterType.Float && !string.IsNullOrEmpty(p.name))
                .Select(p => p.name)
                .ToList();
        }

        /// <summary>
        /// 指定ステートを、所属する非ルートのサブステートマシンのデフォルトにできるとき true。
        /// グラフ右クリックメニューの表示判定と実行に使う。
        /// </summary>
        internal static bool CanSetAsSubStateDefault(AnimatorState selectedState) =>
            TryGetSubStateDefaultActionContextForState(selectedState, out var ctx) &&
            ctx.parentStateMachine.defaultState != ctx.selectedState;

        /// <summary>
        /// サブステートマシン内のデフォルトステートを変更し、グラフを即時再構築する。
        /// </summary>
        internal static void SetSubStateMachineDefaultStateAndRefresh(AnimatorState selectedState)
        {
            if (!TryGetSubStateDefaultActionContextForState(selectedState, out var ctx))
                return;
            if (ctx.parentStateMachine.defaultState == ctx.selectedState)
                return;

            var states = ctx.parentStateMachine.states;
            var selectedIndex = Array.FindIndex(states, s => s.state == ctx.selectedState);
            if (selectedIndex < 0)
                return;

            Undo.RecordObject(ctx.parentStateMachine, "Set SubStateMachine Default State");

            // デフォルトにしたステートを配列先頭へ寄せる（従来挙動）
            if (selectedIndex > 0)
            {
                ctx.parentStateMachine.states = states
                    .Where((_, i) => i == selectedIndex)
                    .Concat(states.Where((_, i) => i != selectedIndex))
                    .ToArray();
            }

            ctx.parentStateMachine.defaultState = ctx.selectedState;
            SaveOwningAssets(ctx.controller);
            // Entry からのオレンジ矢印は RebuildGraph しないと差し替わらない
            AnimatorGraphAccess.RebuildGraph();
        }

        /// <summary>
        /// 指定ステートがレイヤールート直下ではないサブステートマシン内にあるとき、その親コンテキストを返す。
        /// </summary>
        private static bool TryGetSubStateDefaultActionContextForState(AnimatorState selectedState, out SubStateDefaultActionContext ctx)
        {
            ctx = null;
            var controller = ResolveOwningController(selectedState);
            if (controller == null)
                return false;

            foreach (var layer in controller.layers)
            {
                var root = layer.stateMachine;
                if (root == null || !TryFindContainingStateMachine(root, selectedState, out var parentStateMachine))
                    continue;

                if (ReferenceEquals(parentStateMachine, root))
                    return false;

                ctx = new SubStateDefaultActionContext
                {
                    controller = controller,
                    parentStateMachine = parentStateMachine,
                    selectedState = selectedState
                };
                return true;
            }

            return false;
        }

        private static bool TryFindContainingStateMachine(
            AnimatorStateMachine stateMachine,
            AnimatorState state,
            out AnimatorStateMachine parentStateMachine)
        {
            parentStateMachine = null;
            if (stateMachine == null || state == null)
                return false;

            if (stateMachine.states.Any(child => child.state == state))
            {
                parentStateMachine = stateMachine;
                return true;
            }

            foreach (var sub in stateMachine.stateMachines)
            {
                if (TryFindContainingStateMachine(sub.stateMachine, state, out parentStateMachine))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// ステートが選ばれておらず、Animator のトランジションが選ばれているとき true（一覧見出しを「選択トランジション」にする）。
        /// </summary>
        private static bool IsSelectionTransitionOnly() =>
            !HasSelectionOfType<AnimatorState>() &&
            !HasSelectionOfType<AnimatorStateMachine>() &&
            HasSelectionOfType<AnimatorTransitionBase>();
    }
}
