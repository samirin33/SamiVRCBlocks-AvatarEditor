#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using AnimatorGraphAccess = Samirin33.AvatarEditor.Tools.Editor.AnimatorGraphAccess;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>クリップを使用している AnimatorState の検索と、Animator ウィンドウでの選択。</summary>
    public partial class AnimationClipSelector
    {
        private struct StateUsage
        {
            public AnimatorState State;
            public int LayerIndex;
            /// <summary>レイヤーのルートからステートを含むステートマシンまで。</summary>
            public List<AnimatorStateMachine> StateMachinePath;
        }

        /// <summary>
        /// クリップを使用しているAnimatorStateを検索し、Animatorウィンドウで選択する。
        /// scopePath 指定時はそのサブステート内のみで検索する（例: "Base Layer|Locomotion" なら Locomotion 内のみ）。
        /// Auto Live Link のため、Controller を使っている GameObject を選択してから Animator ウィンドウを同期させる。
        /// </summary>
        private static void SelectUsageInAnimator(GameObject animatorRoot, RuntimeAnimatorController controller, AnimationClip clip, string scopePath)
        {
            if (controller == null || clip == null) return;

            var usages = FindAllStatesUsingClipInScope(controller, clip, scopePath);
            if (usages.Count == 0)
            {
                Debug.LogWarning($"[AnimationClipSelector] クリップ「{clip.name}」を使用しているAnimatorStateが見つかりませんでした。");
                return;
            }

            var baseController = GetBaseController(controller);
            if (baseController == null) return;

            var root = animatorRoot != null ? animatorRoot : FindGameObjectWithController(controller);
            var first = usages[0];
            var states = usages.Select(x => x.State).ToArray();

            void SelectRootOrController()
            {
                if (root != null)
                    Selection.activeGameObject = root;
                else
                    Selection.activeObject = baseController;
            }

            SelectRootOrController();
            EditorApplication.ExecuteMenuItem("Window/Animation/Animator");

            // Animator ウィンドウの生成と、選択による Controller 同期が終わるまで 2 回遅らせる
            EditorApplication.delayCall += () =>
            {
                EditorApplication.delayCall += () =>
                {
                    SelectRootOrController();

                    if (AnimatorGraphAccess.ToolType != null)
                        EditorWindow.FocusWindowIfItsOpen(AnimatorGraphAccess.ToolType);
                    if (AnimatorGraphAccess.Tool != null)
                    {
                        if (AnimatorGraphAccess.ActiveController != baseController)
                            AnimatorGraphAccess.TrySetAnimatorController(baseController);
                        AnimatorGraphAccess.TryNavigateTo(first.LayerIndex, first.StateMachinePath, null);
                    }

                    var context = root != null ? (UnityEngine.Object)root : baseController;
                    if (states.Length == 1)
                        Selection.SetActiveObjectWithContext(states[0], context);
                    else
                        Selection.objects = states;
                    EditorGUIUtility.PingObject(states[0]);
                };
            };
        }

        /// <summary>scopePath で指定したスコープ内でクリップを使用している全ステートを検索。サブステート内の場合はそのサブステート内のみ。</summary>
        private static List<StateUsage> FindAllStatesUsingClipInScope(RuntimeAnimatorController controller, AnimationClip targetClip, string scopePath)
        {
            var results = new List<StateUsage>();
            var baseController = ResolveBaseController(controller, out var overrideMap);
            if (baseController == null) return results;

            var pathParts = string.IsNullOrEmpty(scopePath) ? Array.Empty<string>() : scopePath.Split('|');
            var layerName = pathParts.Length > 0 ? pathParts[0] : null;

            var layers = baseController.layers;
            for (int i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                if (!string.IsNullOrEmpty(layerName) && layer.name != layerName)
                    continue;

                var scopeStateMachine = pathParts.Length <= 1
                    ? layer.stateMachine
                    : ResolveStateMachineAtPath(layer.stateMachine, pathParts, 1);
                if (scopeStateMachine == null && pathParts.Length > 1) continue;

                CollectStatesUsingClip(scopeStateMachine, targetClip, overrideMap, i, layer.stateMachine, results);
            }
            return results;
        }

        private static AnimatorStateMachine ResolveStateMachineAtPath(AnimatorStateMachine root, string[] pathParts, int startIndex)
        {
            if (root == null || startIndex >= pathParts.Length) return root;
            var targetName = pathParts[startIndex];
            foreach (var child in root.stateMachines)
            {
                if (child.stateMachine == null || child.stateMachine.name != targetName) continue;
                return startIndex + 1 >= pathParts.Length
                    ? child.stateMachine
                    : ResolveStateMachineAtPath(child.stateMachine, pathParts, startIndex + 1);
            }
            return null;
        }

        private static void CollectStatesUsingClip(
            AnimatorStateMachine sm,
            AnimationClip targetClip,
            Dictionary<AnimationClip, AnimationClip> overrideMap,
            int layerIndex,
            AnimatorStateMachine rootStateMachine,
            List<StateUsage> results)
        {
            if (sm == null) return;

            foreach (var child in sm.states)
            {
                if (child.state == null) continue;
                var motion = child.state.motion;
                if (motion == null) continue;

                if (ResolveClip(motion as AnimationClip, overrideMap) == targetClip
                    || (motion is BlendTree blendTree && BlendTreeUsesClip(blendTree, targetClip, overrideMap)))
                {
                    results.Add(new StateUsage
                    {
                        State = child.state,
                        LayerIndex = layerIndex,
                        StateMachinePath = BuildStateMachinePath(rootStateMachine, sm)
                    });
                }
            }
            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine != null)
                    CollectStatesUsingClip(child.stateMachine, targetClip, overrideMap, layerIndex, rootStateMachine, results);
            }
        }

        private static List<AnimatorStateMachine> BuildStateMachinePath(AnimatorStateMachine root, AnimatorStateMachine target)
        {
            if (root == null || target == null || root == target)
                return new List<AnimatorStateMachine> { target ?? root };

            var path = new List<AnimatorStateMachine>();
            return BuildStateMachinePathRecursive(root, target, path) ? path : new List<AnimatorStateMachine> { target };
        }

        private static bool BuildStateMachinePathRecursive(AnimatorStateMachine current, AnimatorStateMachine target, List<AnimatorStateMachine> path)
        {
            path.Add(current);
            if (current == target) return true;
            foreach (var child in current.stateMachines)
            {
                if (child.stateMachine != null && BuildStateMachinePathRecursive(child.stateMachine, target, path))
                    return true;
            }
            path.RemoveAt(path.Count - 1);
            return false;
        }

        private static bool BlendTreeUsesClip(BlendTree blendTree, AnimationClip targetClip, Dictionary<AnimationClip, AnimationClip> overrideMap)
        {
            if (blendTree == null) return false;
            foreach (var child in blendTree.children)
            {
                if (child.motion is AnimationClip c)
                {
                    if (ResolveClip(c, overrideMap) == targetClip) return true;
                }
                else if (child.motion is BlendTree childTree && BlendTreeUsesClip(childTree, targetClip, overrideMap))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
#endif
