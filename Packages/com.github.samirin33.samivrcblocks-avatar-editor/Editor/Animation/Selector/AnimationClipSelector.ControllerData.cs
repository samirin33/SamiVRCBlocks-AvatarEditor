#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>Controller からのクリップ収集・グループ化・レイヤー間競合の解析。</summary>
    public partial class AnimationClipSelector
    {
        internal static Animator GetAnimatorFromRoot(GameObject root)
        {
            if (root == null) return null;
            var animator = root.GetComponentInParent<Animator>();
            return animator != null ? animator : root.GetComponentInChildren<Animator>();
        }

        /// <summary>指定 Controller を使用している GameObject をシーンから検索（Auto Live Link 用）</summary>
        private static GameObject FindGameObjectWithController(RuntimeAnimatorController controller)
        {
            if (controller == null) return null;
            foreach (var animator in UnityEngine.Object.FindObjectsOfType<Animator>())
            {
                var rac = animator.runtimeAnimatorController;
                if (rac == controller || (rac is AnimatorOverrideController ov && ov.runtimeAnimatorController == controller))
                    return animator.gameObject;
            }
            return null;
        }

        /// <summary>OverrideController ならその元 Controller、AnimatorController ならそのまま返す。</summary>
        internal static AnimatorController GetBaseController(RuntimeAnimatorController controller) =>
            controller is AnimatorOverrideController ov
                ? ov.runtimeAnimatorController as AnimatorController
                : controller as AnimatorController;

        internal static string GetControllerPath(RuntimeAnimatorController controller)
        {
            var animController = GetBaseController(controller);
            return animController != null ? AssetDatabase.GetAssetPath(animController) : null;
        }

        private static List<KeyValuePair<AnimationClip, AnimationClip>> GetOverrides(AnimatorOverrideController overrideController)
        {
            var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>(overrideController.overridesCount);
            overrideController.GetOverrides(overrides);
            return overrides;
        }

        /// <summary>元 Controller と、OverrideController の場合は差し替え済みクリップの対応表（差し替えなしは含めない）を返す。</summary>
        private static AnimatorController ResolveBaseController(
            RuntimeAnimatorController controller,
            out Dictionary<AnimationClip, AnimationClip> overrideMap)
        {
            overrideMap = null;
            if (!(controller is AnimatorOverrideController overrideController))
                return controller as AnimatorController;

            var baseController = overrideController.runtimeAnimatorController as AnimatorController;
            if (baseController == null) return null;

            overrideMap = new Dictionary<AnimationClip, AnimationClip>();
            foreach (var kv in GetOverrides(overrideController))
            {
                if (kv.Value != null)
                    overrideMap[kv.Key] = kv.Value;
            }
            return baseController;
        }

        private static AnimationClip ResolveClip(AnimationClip clip, Dictionary<AnimationClip, AnimationClip> overrideMap)
        {
            if (clip == null) return null;
            return overrideMap != null && overrideMap.TryGetValue(clip, out var ov) ? ov : clip;
        }

        internal static List<AnimationClip> GetAllAnimationClips(RuntimeAnimatorController controller)
        {
            var clips = new HashSet<AnimationClip>();
            if (controller is AnimatorOverrideController overrideController)
            {
                if (overrideController.runtimeAnimatorController is AnimatorController)
                {
                    foreach (var kv in GetOverrides(overrideController))
                        clips.Add(kv.Value != null ? kv.Value : kv.Key);
                }
            }
            else if (controller is AnimatorController animController)
            {
                clips.UnionWith(animController.animationClips);
            }
            return new List<AnimationClip>(clips);
        }

        /// <summary>
        /// 指定コントローラーの全クリップについて、他レイヤーと競合するパス＋属性の一覧を構築する（キーは Clip の InstanceID、競合なしは空配列）。
        /// 無効化・Undo後の再計算や詳細ウィンドウの更新に利用。
        /// </summary>
        internal static Dictionary<int, ConflictEntry[]> BuildPathConflictCache(RuntimeAnimatorController controller)
        {
            var cache = new Dictionary<int, ConflictEntry[]>();
            if (controller == null) return cache;
            var capturedClips = GetAllAnimationClips(controller);
            try
            {
                var baseController = ResolveBaseController(controller, out var overrideMap);
                if (baseController == null) return cache;

                var layers = baseController.layers;
                var controllerAssetPath = AssetDatabase.GetAssetPath(baseController);
                var selectorSettings = AssetDatabase.LoadAssetAtPath<AnimationClipSelectorSettings>(SettingsAssetPath);

                var clipBindingKeyMap = new Dictionary<AnimationClip, HashSet<string>>();
                foreach (var c in capturedClips)
                {
                    if (c == null) continue;
                    var keys = new HashSet<string>();
                    foreach (var b in AnimationUtility.GetCurveBindings(c).Concat(AnimationUtility.GetObjectReferenceCurveBindings(c)))
                        keys.Add($"{b.path}|{b.propertyName}|{(b.type != null ? b.type.Name : "Unknown")}");
                    clipBindingKeyMap[c] = keys;
                }

                var bindingKeyUsage = new Dictionary<string, Dictionary<int, HashSet<AnimationClip>>>();
                for (int i = 0; i < layers.Length; i++)
                    CollectPathLayerUsage(layers[i].stateMachine, i, overrideMap, clipBindingKeyMap, bindingKeyUsage);

                string LayerName(int index) =>
                    index >= 0 && index < layers.Length ? layers[index].name : $"Layer {index}";

                foreach (var kv in clipBindingKeyMap)
                {
                    var clip = kv.Key;
                    var entries = new List<ConflictEntry>();

                    foreach (var key in kv.Value)
                    {
                        if (string.IsNullOrEmpty(key)) continue;
                        if (!bindingKeyUsage.TryGetValue(key, out var perLayer) || perLayer == null)
                            continue;

                        var selfLayers = new HashSet<int>(perLayer
                            .Where(p => p.Value != null && p.Value.Contains(clip))
                            .Select(p => p.Key));
                        var otherLayerEntries = perLayer
                            .Where(p => !selfLayers.Contains(p.Key) && p.Value != null && p.Value.Count > 0)
                            .ToList();
                        if (otherLayerEntries.Count == 0) continue;

                        var parts = key.Split('|');
                        var path = parts.Length > 0 ? parts[0] : "";
                        var property = parts.Length > 1 ? parts[1] : "";
                        var typeName = parts.Length > 2 ? parts[2] : "";
                        if (selectorSettings != null && selectorSettings.IsIgnoredConflict(controllerAssetPath, path, property, typeName))
                            continue;

                        var entry = new ConflictEntry
                        {
                            Path = path,
                            LastObjectName = string.IsNullOrEmpty(path) ? "" : path.Split('/').LastOrDefault() ?? path,
                            PropertyName = property,
                            TypeName = typeName
                        };
                        foreach (var layerIndex in selfLayers)
                        {
                            if (!perLayer.TryGetValue(layerIndex, out var selfClips) || selfClips == null || selfClips.Count == 0)
                                continue;
                            entry.SelfTargets.Add(new ConflictTargetInfo
                            {
                                LayerName = LayerName(layerIndex),
                                Clips = selfClips.Where(x => x != null).ToList()
                            });
                        }
                        foreach (var other in otherLayerEntries)
                        {
                            entry.Targets.Add(new ConflictTargetInfo
                            {
                                LayerName = LayerName(other.Key),
                                Clips = other.Value.Where(x => x != null).ToList()
                            });
                        }
                        entries.Add(entry);
                    }

                    cache[clip.GetInstanceID()] = entries.ToArray();
                }
            }
            catch
            {
                // 解析途中で失敗しても、構築済みの分だけで表示を続ける
            }

            return cache;
        }

        /// <summary>指定クリップの競合エントリ一覧を取得。root から Controller を解決してキャッシュを構築する。Undo 後の詳細ウィンドウ更新用。</summary>
        internal static ConflictEntry[] GetConflictEntriesForClip(AnimationClip clip, GameObject root)
        {
            if (clip == null || root == null) return Array.Empty<ConflictEntry>();
            var animator = GetAnimatorFromRoot(root);
            var controller = animator != null ? animator.runtimeAnimatorController : null;
            if (controller == null) return Array.Empty<ConflictEntry>();
            return BuildPathConflictCache(controller).TryGetValue(clip.GetInstanceID(), out var entries)
                ? entries
                : Array.Empty<ConflictEntry>();
        }

        /// <summary>
        /// ステートマシン全体を走査し、「Transformパス＋属性キー」ごとに
        /// どのレイヤーのどのクリップがそのキーを制御しているかを収集する。
        /// </summary>
        private static void CollectPathLayerUsage(
            AnimatorStateMachine sm,
            int layerIndex,
            Dictionary<AnimationClip, AnimationClip> overrideMap,
            Dictionary<AnimationClip, HashSet<string>> clipBindingKeyMap,
            Dictionary<string, Dictionary<int, HashSet<AnimationClip>>> bindingKeyUsage)
        {
            if (sm == null) return;

            foreach (var child in sm.states)
            {
                if (child.state?.motion == null) continue;

                var clips = new HashSet<AnimationClip>();
                CollectClipsFromMotion(child.state.motion, clips, overrideMap);

                foreach (var clip in clips)
                {
                    if (clip == null || !clipBindingKeyMap.TryGetValue(clip, out var keys) || keys == null) continue;

                    foreach (var key in keys)
                    {
                        if (string.IsNullOrEmpty(key)) continue;

                        if (!bindingKeyUsage.TryGetValue(key, out var perLayer))
                            bindingKeyUsage[key] = perLayer = new Dictionary<int, HashSet<AnimationClip>>();
                        if (!perLayer.TryGetValue(layerIndex, out var clipsInLayer))
                            perLayer[layerIndex] = clipsInLayer = new HashSet<AnimationClip>();

                        clipsInLayer.Add(clip);
                    }
                }
            }

            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine != null)
                    CollectPathLayerUsage(child.stateMachine, layerIndex, overrideMap, clipBindingKeyMap, bindingKeyUsage);
            }
        }

        private static void CollectClipsFromMotion(Motion motion, HashSet<AnimationClip> clips, Dictionary<AnimationClip, AnimationClip> overrideMap)
        {
            if (motion == null) return;
            if (motion is AnimationClip clip)
            {
                var resolved = ResolveClip(clip, overrideMap);
                if (resolved != null) clips.Add(resolved);
            }
            else if (motion is BlendTree blendTree)
            {
                foreach (var child in blendTree.children)
                    CollectClipsFromMotion(child.motion, clips, overrideMap);
            }
        }

        #region クリップのグループ化

        /// <summary>
        /// レイヤー毎にクリップをグループ化（サブステートマシン階層を保持）。OverrideControllerのオーバーライドを適用。
        /// </summary>
        internal static List<KeyValuePair<string, ClipGroup>> GetClipsByGroupedLayer(RuntimeAnimatorController controller, bool showBlendTreeNested)
        {
            var result = new List<KeyValuePair<string, ClipGroup>>();
            var baseController = ResolveBaseController(controller, out var overrideMap);
            if (baseController == null) return result;

            foreach (var layer in baseController.layers)
            {
                var root = BuildClipGroupFromStateMachine(layer.stateMachine, layer.name, overrideMap, showBlendTreeNested);
                result.Add(new KeyValuePair<string, ClipGroup>(layer.name, root));
            }
            return result;
        }

        private static ClipGroup BuildClipGroupFromStateMachine(
            AnimatorStateMachine stateMachine,
            string pathPrefix,
            Dictionary<AnimationClip, AnimationClip> overrideMap,
            bool showBlendTreeNested)
        {
            var group = new ClipGroup
            {
                Name = stateMachine != null ? stateMachine.name : "",
                FullPath = pathPrefix,
                AnimatorScopePath = pathPrefix
            };
            if (stateMachine == null) return group;

            var clipsSet = new HashSet<AnimationClip>();
            foreach (var child in stateMachine.states)
            {
                if (child.state == null || child.state.motion == null) continue;

                if (child.state.motion is AnimationClip motionClip)
                {
                    var resolved = ResolveClip(motionClip, overrideMap);
                    if (resolved != null)
                        clipsSet.Add(resolved);
                }
                else if (child.state.motion is BlendTree motionBlendTree)
                {
                    if (showBlendTreeNested)
                    {
                        var blendTreePath = pathPrefix + "|" + child.state.name + ": " + motionBlendTree.name;
                        AddIfNotEmpty(group, BuildClipGroupFromBlendTree(motionBlendTree, overrideMap, child.state.name, pathPrefix, blendTreePath));
                    }
                    else
                    {
                        CollectClipsFromMotion(motionBlendTree, clipsSet, overrideMap);
                    }
                }
            }
            group.Clips = clipsSet.ToList();

            foreach (var child in stateMachine.stateMachines)
            {
                if (child.stateMachine == null) continue;
                var childPath = pathPrefix + "|" + child.stateMachine.name;
                AddIfNotEmpty(group, BuildClipGroupFromStateMachine(child.stateMachine, childPath, overrideMap, showBlendTreeNested));
            }
            return group;
        }

        private static ClipGroup BuildClipGroupFromBlendTree(
            BlendTree blendTree,
            Dictionary<AnimationClip, AnimationClip> overrideMap,
            string stateName,
            string animatorScopePath,
            string fullPath)
        {
            var group = new ClipGroup
            {
                Name = blendTree != null ? $"{stateName}: {blendTree.name}" : "",
                FullPath = fullPath,
                AnimatorScopePath = animatorScopePath
            };
            if (blendTree == null) return group;

            // BlendTree.children の登録順を保つ（名前ソートしない）
            var clips = new List<AnimationClip>();
            var seenClips = new HashSet<AnimationClip>();
            var ordered = new List<ClipGroupOrderedItem>();
            foreach (var child in blendTree.children)
            {
                if (child.motion == null) continue;

                if (child.motion is AnimationClip motionClip)
                {
                    var resolved = ResolveClip(motionClip, overrideMap);
                    if (resolved == null || !seenClips.Add(resolved))
                        continue;
                    clips.Add(resolved);
                    ordered.Add(new ClipGroupOrderedItem { Clip = resolved });
                }
                else if (child.motion is BlendTree childBlendTree)
                {
                    var childFullPath = fullPath + "|" + stateName + ": " + childBlendTree.name;
                    var childGroup = BuildClipGroupFromBlendTree(
                        childBlendTree, overrideMap, stateName, animatorScopePath, childFullPath);
                    if (childGroup == null || (childGroup.Clips.Count == 0 && childGroup.Children.Count == 0))
                        continue;
                    group.Children.Add(childGroup);
                    ordered.Add(new ClipGroupOrderedItem { Child = childGroup });
                }
            }

            group.Clips = clips;
            group.OrderedItems = ordered;
            return group;
        }

        private static void AddIfNotEmpty(ClipGroup parent, ClipGroup child)
        {
            if (child != null && (child.Clips.Count > 0 || child.Children.Count > 0))
                parent.Children.Add(child);
        }

        #endregion

        #region フォールダウン・検索

        internal static void SetAllFoldouts(List<KeyValuePair<string, ClipGroup>> clipsByLayer, string controllerPath, bool expanded, Dictionary<string, bool> foldoutState)
        {
            foreach (var kvp in clipsByLayer)
                SetGroupFoldouts(kvp.Value, controllerPath, kvp.Key, expanded, foldoutState);
        }

        private static void SetGroupFoldouts(ClipGroup group, string controllerPath, string pathPrefix, bool expanded, Dictionary<string, bool> foldoutState)
        {
            foldoutState[controllerPath + "|" + pathPrefix] = expanded;
            foreach (var child in group.Children)
                SetGroupFoldouts(child, controllerPath, pathPrefix + "|" + child.Name, expanded, foldoutState);
        }

        internal static bool ContainsClip(ClipGroup group, AnimationClip clip) =>
            group.Clips.Contains(clip) || group.Children.Any(c => ContainsClip(c, clip));

        private static bool ClipMatchesSearch(AnimationClip clip, string searchFilter) =>
            clip == null || string.IsNullOrEmpty(searchFilter)
            || clip.name.IndexOf(searchFilter, StringComparison.OrdinalIgnoreCase) >= 0;

        internal static int GetMatchingClipCount(ClipGroup group, string searchFilter)
        {
            if (string.IsNullOrEmpty(searchFilter)) return group.TotalClipCount;
            var count = group.Clips.Count(c => c != null && ClipMatchesSearch(c, searchFilter));
            foreach (var child in group.Children)
                count += GetMatchingClipCount(child, searchFilter);
            return count;
        }

        #endregion
    }
}
#endif
