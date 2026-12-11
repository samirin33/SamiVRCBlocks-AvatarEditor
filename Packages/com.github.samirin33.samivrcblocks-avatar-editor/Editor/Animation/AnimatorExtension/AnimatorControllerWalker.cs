using System.Collections.Generic;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>AnimatorController / ステートマシン / BlendTree の再帰列挙。</summary>
    internal static class AnimatorControllerWalker
    {
        public static IEnumerable<AnimatorState> EnumerateStates(AnimatorStateMachine sm)
        {
            if (sm == null)
                yield break;
            foreach (var cs in sm.states)
            {
                if (cs.state != null)
                    yield return cs.state;
            }

            foreach (var child in sm.stateMachines)
            {
                foreach (var st in EnumerateStates(child.stateMachine))
                    yield return st;
            }
        }

        public static IEnumerable<(AnimatorState state, AnimatorControllerLayer layer)> EnumerateStates(AnimatorController controller)
        {
            if (controller == null)
                yield break;
            foreach (var layer in controller.layers)
            {
                foreach (var st in EnumerateStates(layer.stateMachine))
                    yield return (st, layer);
            }
        }

        public static IEnumerable<BlendTree> EnumerateBlendTrees(Motion motion)
        {
            if (motion is not BlendTree tree)
                yield break;
            yield return tree;
            foreach (var child in tree.children)
            {
                foreach (var sub in EnumerateBlendTrees(child.motion))
                    yield return sub;
            }
        }
    }
}
