using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using ReorderableList = UnityEditorInternal.ReorderableList;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator レイヤーのコピー／ペースト用クリップボード。
    /// 複数レイヤーをまとめて扱え、別の AnimatorController へも貼り付けられる。
    /// </summary>
    internal static class AnimatorLayerClipboard
    {
        private const string PasteUndoName = "Paste Animator Layer";

        private sealed class ClipboardEntry
        {
            public int SourceIndex;
            public bool CopiedFromBase;
            public AnimatorControllerLayer Layer;
        }

        private static readonly List<ClipboardEntry> Entries = new List<ClipboardEntry>();
        private static AnimatorController _sourceController;

        // レイヤー一覧の複数選択（Unity 標準は単一選択のため独自に保持）
        private static object _selectionView;
        private static int _selectionControllerId;
        private static readonly HashSet<int> SelectedIndices = new HashSet<int>();
        private static int _anchorIndex = -1;

        public static bool HasData =>
            Entries.Count > 0 && _sourceController != null && Entries.All(e => e.Layer?.stateMachine != null);

        public static string CopiedSummary =>
            !HasData ? null : Entries.Count == 1 ? Entries[0].Layer.name : $"{Entries.Count} レイヤー";

        public static bool IsSelected(object layerControllerView, int index) =>
            OwnsSelection(layerControllerView) && SelectedIndices.Contains(index);

        public static IReadOnlyCollection<int> GetSelectedIndices(object layerControllerView) =>
            OwnsSelection(layerControllerView) ? (IReadOnlyCollection<int>)SelectedIndices : Array.Empty<int>();

        public static void EnsureSelectionSynced(object layerControllerView)
        {
            if (layerControllerView == null)
                return;
            EnsureSelectionOwner(layerControllerView);

            var list = GetLayerList(layerControllerView);
            if (list == null)
                return;

            // 削除などで範囲外になった選択を落とす
            SelectedIndices.RemoveWhere(i => i < 0 || i >= list.count);
            if (SelectedIndices.Count == 0 && list.index >= 0 && list.index < list.count)
            {
                SelectedIndices.Add(list.index);
                _anchorIndex = list.index;
            }
        }

        public static void SelectOnly(object layerControllerView, int index)
        {
            EnsureSelectionOwner(layerControllerView);
            SelectedIndices.Clear();
            if (index >= 0)
            {
                SelectedIndices.Add(index);
                _anchorIndex = index;
            }
        }

        public static void ToggleSelect(object layerControllerView, int index)
        {
            EnsureSelectionOwner(layerControllerView);
            if (SelectedIndices.Contains(index))
            {
                if (SelectedIndices.Count > 1)
                    SelectedIndices.Remove(index);
            }
            else
            {
                SelectedIndices.Add(index);
            }

            _anchorIndex = index;
        }

        public static void SelectRange(object layerControllerView, int toIndex)
        {
            EnsureSelectionOwner(layerControllerView);
            var list = GetLayerList(layerControllerView);
            if (list == null || toIndex < 0 || toIndex >= list.count)
                return;

            if (_anchorIndex < 0 || _anchorIndex >= list.count)
                _anchorIndex = list.index >= 0 ? list.index : toIndex;

            var min = Mathf.Min(_anchorIndex, toIndex);
            var max = Mathf.Max(_anchorIndex, toIndex);
            SelectedIndices.Clear();
            for (var i = min; i <= max; i++)
                SelectedIndices.Add(i);
        }

        /// <summary>コピー対象インデックス（昇順）。右クリック先が選択外ならその 1 件にする。</summary>
        private static List<int> ResolveCopyIndices(object layerControllerView, int clickedIndex = -1)
        {
            EnsureSelectionSynced(layerControllerView);
            var list = GetLayerList(layerControllerView);
            if (list == null)
                return new List<int>();

            if (clickedIndex >= 0 && clickedIndex < list.count && !SelectedIndices.Contains(clickedIndex))
                SelectOnly(layerControllerView, clickedIndex);

            if (SelectedIndices.Count == 0)
            {
                var fallback = clickedIndex >= 0 ? clickedIndex : list.index;
                if (fallback >= 0 && fallback < list.count)
                    return new List<int> { fallback };
                return new List<int>();
            }

            return SelectedIndices.OrderBy(i => i).ToList();
        }

        public static bool TryCopy(object layerControllerView, int layerIndex = -1)
        {
            if (layerControllerView == null || AnimatorGraphAccess.LiveLink)
                return false;

            var controller = GetController(layerControllerView);
            var list = GetLayerList(layerControllerView);
            if (controller == null || list == null)
                return false;

            var indices = ResolveCopyIndices(layerControllerView, layerIndex);
            if (indices.Count == 0)
                return false;

            Entries.Clear();
            foreach (var index in indices)
            {
                if (!(list.list[index] is AnimatorControllerLayer layer) || layer.stateMachine == null)
                    continue;

                var snapshot = new AnimatorControllerLayer
                {
                    name = layer.name,
                    stateMachine = layer.stateMachine,
                    avatarMask = layer.avatarMask,
                    blendingMode = layer.blendingMode,
                    defaultWeight = layer.defaultWeight,
                    iKPass = layer.iKPass,
                    syncedLayerIndex = layer.syncedLayerIndex,
                    syncedLayerAffectsTiming = layer.syncedLayerAffectsTiming,
                };
                ApplyOverrides(snapshot, layer, layer.stateMachine);
                if (layer.syncedLayerIndex >= 0 && layer.syncedLayerIndex < controller.layers.Length)
                    ApplyOverrides(snapshot, layer, controller.layers[layer.syncedLayerIndex].stateMachine);

                Entries.Add(new ClipboardEntry
                {
                    SourceIndex = index,
                    CopiedFromBase = index == 0,
                    Layer = snapshot,
                });
            }

            if (Entries.Count == 0)
                return false;

            _sourceController = controller;
            var primary = indices[indices.Count - 1];
            if (list.index != primary)
                list.index = primary;
            return true;
        }

        public static bool TryPaste(object layerControllerView)
        {
            if (!HasData || layerControllerView == null || AnimatorGraphAccess.LiveLink)
                return false;

            var controller = GetController(layerControllerView);
            var list = GetLayerList(layerControllerView);
            if (controller == null)
                return false;

            var insertIndex = list != null && list.index >= 0
                ? Mathf.Clamp(list.index + 1, 0, controller.layers.Length)
                : controller.layers.Length;

            Undo.RegisterCompleteObjectUndo(controller, Entries.Count > 1 ? "Paste Animator Layers" : PasteUndoName);

            var usedParameters = new HashSet<string>();
            var sourceIndicesInBatch = new HashSet<int>(Entries.Select(e => e.SourceIndex));
            var sourceToDest = new Dictionary<int, int>();
            var cloneMaps = new Dictionary<int, Dictionary<Object, Object>>();
            var layers = controller.layers.ToList();
            var writeIndex = insertIndex;
            var firstPasted = -1;

            foreach (var entry in Entries.OrderBy(e => e.SourceIndex))
            {
                var syncMode = ResolveSyncMode(entry, controller, sourceIndicesInBatch);
                var map = new Dictionary<Object, Object>();
                var sourceSm = ResolveSourceStateMachine(entry, syncMode);
                if (sourceSm == null)
                    continue;

                var newSm = CloneObject(sourceSm, controller, map, usedParameters) as AnimatorStateMachine;
                if (newSm == null)
                    continue;

                newSm.name = controller.MakeUniqueLayerName(entry.Layer.name);
                cloneMaps[entry.SourceIndex] = map;

                // バッチ内同期は後で張り直す。それ以外の同期はここで確定する
                var syncedIndex = syncMode == SyncMode.KeepExternal ? entry.Layer.syncedLayerIndex : -1;
                var newLayer = new AnimatorControllerLayer
                {
                    name = newSm.name,
                    stateMachine = newSm,
                    avatarMask = entry.Layer.avatarMask,
                    blendingMode = entry.Layer.blendingMode,
                    defaultWeight = entry.CopiedFromBase || writeIndex == 0 ? 1f : entry.Layer.defaultWeight,
                    iKPass = entry.Layer.iKPass,
                    syncedLayerIndex = syncedIndex,
                    syncedLayerAffectsTiming = syncedIndex >= 0 && entry.Layer.syncedLayerAffectsTiming,
                };

                if (syncMode == SyncMode.KeepExternal)
                    ApplyOverrides(newLayer, entry.Layer, SourceSyncedStateMachine(entry), host: controller, parameters: usedParameters);
                else if (syncMode == SyncMode.Bake)
                    BakeOverridesIntoClonedStates(entry.Layer, SourceSyncedStateMachine(entry), map, controller, usedParameters);

                layers.Insert(writeIndex, newLayer);
                sourceToDest[entry.SourceIndex] = writeIndex;
                if (firstPasted < 0)
                    firstPasted = writeIndex;
                writeIndex++;
            }

            // バッチ内の同期参照を、貼り付け後の新しいインデックスへ張り直す
            foreach (var entry in Entries)
            {
                if (!sourceToDest.TryGetValue(entry.SourceIndex, out var destIndex))
                    continue;
                if (ResolveSyncMode(entry, controller, sourceIndicesInBatch) != SyncMode.RemapInBatch)
                    continue;
                if (!sourceToDest.TryGetValue(entry.Layer.syncedLayerIndex, out var newSyncIndex))
                    continue;

                var pasted = layers[destIndex];
                pasted.syncedLayerIndex = newSyncIndex;
                pasted.syncedLayerAffectsTiming = entry.Layer.syncedLayerAffectsTiming;
                cloneMaps.TryGetValue(entry.Layer.syncedLayerIndex, out var targetMap);
                ApplyOverrides(pasted, entry.Layer, SourceSyncedStateMachine(entry), targetMap, controller, usedParameters);
                layers[destIndex] = pasted;
            }

            if (insertIndex == 0 && layers.Count > 0)
            {
                var baseLayer = layers[0];
                baseLayer.defaultWeight = 1f;
                layers[0] = baseLayer;
            }

            EnsureMissingParameters(controller, _sourceController, usedParameters);
            controller.layers = layers.ToArray();
            EditorUtility.SetDirty(controller);

            if (list != null && firstPasted >= 0)
            {
                var lastPasted = writeIndex - 1;
                SelectOnly(layerControllerView, lastPasted);
                list.index = lastPasted;
                SetSelectedLayerIndex(layerControllerView, lastPasted);
            }

            AnimatorGraphAccess.RebuildGraph();
            AnimatorGraphAccess.RepaintTool();
            return firstPasted >= 0;
        }

        private enum SyncMode
        {
            None,
            KeepExternal,
            RemapInBatch,
            Bake,
        }

        private static SyncMode ResolveSyncMode(ClipboardEntry entry, AnimatorController destination, HashSet<int> sourceIndicesInBatch)
        {
            var sync = entry.Layer.syncedLayerIndex;
            if (sync < 0 || _sourceController == null || sync >= _sourceController.layers.Length)
                return SyncMode.None;
            if (sourceIndicesInBatch.Contains(sync))
                return SyncMode.RemapInBatch;
            if (destination == _sourceController)
                return SyncMode.KeepExternal;
            return SyncMode.Bake;
        }

        private static AnimatorStateMachine SourceSyncedStateMachine(ClipboardEntry entry) =>
            _sourceController.layers[entry.Layer.syncedLayerIndex].stateMachine;

        private static AnimatorStateMachine ResolveSourceStateMachine(ClipboardEntry entry, SyncMode syncMode)
        {
            if (entry?.Layer == null || _sourceController == null)
                return null;
            if (syncMode == SyncMode.Bake)
            {
                var synced = SourceSyncedStateMachine(entry);
                if (synced != null)
                    return synced;
            }

            return entry.Layer.stateMachine;
        }

        private static int GetControllerId(object layerControllerView)
        {
            var controller = GetController(layerControllerView);
            return controller != null ? controller.GetInstanceID() : 0;
        }

        private static void EnsureSelectionOwner(object layerControllerView)
        {
            var controllerId = GetControllerId(layerControllerView);
            if (!ReferenceEquals(_selectionView, layerControllerView) || _selectionControllerId != controllerId)
            {
                SelectedIndices.Clear();
                _anchorIndex = -1;
            }

            _selectionView = layerControllerView;
            _selectionControllerId = controllerId;
        }

        private static bool OwnsSelection(object layerControllerView) =>
            ReferenceEquals(_selectionView, layerControllerView) && _selectionControllerId == GetControllerId(layerControllerView);

        /// <summary>
        /// <paramref name="sm"/> 内の各ステートについて、<paramref name="src"/> の上書き Motion / Behaviour を <paramref name="dest"/> へ写す。
        /// <paramref name="stateMap"/> があれば複製先のステートをキーにし、<paramref name="host"/> があれば Behaviour をそこへ複製する。
        /// </summary>
        private static void ApplyOverrides(
            AnimatorControllerLayer dest,
            AnimatorControllerLayer src,
            AnimatorStateMachine sm,
            Dictionary<Object, Object> stateMap = null,
            AnimatorController host = null,
            HashSet<string> parameters = null)
        {
            foreach (var state in AnimatorControllerWalker.EnumerateStates(sm))
            {
                var keyState = state;
                if (stateMap != null)
                {
                    if (!stateMap.TryGetValue(state, out var mapped) || !(mapped is AnimatorState mappedState))
                        continue;
                    keyState = mappedState;
                }

                var motion = src.GetOverrideMotion(state);
                if (motion != null)
                    dest.SetOverrideMotion(keyState, motion);

                var behaviours = src.GetOverrideBehaviours(state);
                if (behaviours != null && behaviours.Length > 0)
                    dest.SetOverrideBehaviours(keyState, host != null ? CloneBehaviours(behaviours, host, parameters) : behaviours);
            }
        }

        private static void BakeOverridesIntoClonedStates(
            AnimatorControllerLayer srcLayer,
            AnimatorStateMachine syncedSm,
            Dictionary<Object, Object> map,
            AnimatorController host,
            HashSet<string> parameters)
        {
            foreach (var state in AnimatorControllerWalker.EnumerateStates(syncedSm))
            {
                if (!map.TryGetValue(state, out var mapped) || !(mapped is AnimatorState cloned))
                    continue;

                var motion = srcLayer.GetOverrideMotion(state);
                if (motion != null)
                    cloned.motion = motion;

                var behaviours = srcLayer.GetOverrideBehaviours(state);
                if (behaviours != null && behaviours.Length > 0)
                    cloned.behaviours = CloneBehaviours(behaviours, host, parameters);
            }
        }

        private static void EnsureMissingParameters(
            AnimatorController destination,
            AnimatorController source,
            HashSet<string> usedNames)
        {
            if (destination == null || source == null || usedNames == null || usedNames.Count == 0)
                return;

            var existing = new HashSet<string>(destination.parameters.Select(p => p.name));
            foreach (var param in source.parameters)
            {
                if (param == null || !usedNames.Contains(param.name) || existing.Contains(param.name))
                    continue;
                destination.AddParameter(param);
                existing.Add(param.name);
            }
        }

        private static Object CloneObject(
            Object obj,
            Object parentAsset,
            Dictionary<Object, Object> map,
            HashSet<string> parameters)
        {
            if (obj == null || parentAsset == null)
                return obj;
            if (obj is MonoScript || AssetDatabase.IsMainAsset(obj))
                return obj;
            if (map.TryGetValue(obj, out var existing))
                return existing;

            var clone = obj switch
            {
                AnimatorStateMachine => (Object)new AnimatorStateMachine(),
                AnimatorState => new AnimatorState(),
                _ => null,
            };
            if (clone != null)
                EditorUtility.CopySerialized(obj, clone);
            else
                clone = Object.Instantiate(obj);

            switch (obj)
            {
                case AnimatorState state:
                    CollectStateParameters(state, parameters);
                    break;
                case AnimatorTransitionBase transition:
                    foreach (var c in transition.conditions)
                        AddIfNotEmpty(parameters, c.parameter);
                    break;
                case BlendTree bt:
                    CollectBlendTreeParameters(bt, parameters);
                    break;
                case StateMachineBehaviour behaviour:
                    CollectBehaviourParameters(behaviour, parameters);
                    break;
            }

            clone.name = obj.name;
            clone.hideFlags = obj.hideFlags;
            map[obj] = clone;
            AssetDatabase.AddObjectToAsset(clone, parentAsset);
            Undo.RegisterCreatedObjectUndo(clone, PasteUndoName);

            var so = new SerializedObject(clone);
            var iter = so.GetIterator();
            var enterChildren = true;
            while (iter.Next(enterChildren))
            {
                enterChildren = iter.propertyType != SerializedPropertyType.String;
                if (iter.propertyType != SerializedPropertyType.ObjectReference)
                    continue;
                iter.objectReferenceValue = CloneObject(iter.objectReferenceValue, parentAsset, map, parameters);
            }

            so.ApplyModifiedPropertiesWithoutUndo();
            return clone;
        }

        private static StateMachineBehaviour[] CloneBehaviours(
            StateMachineBehaviour[] source,
            Object parentAsset,
            HashSet<string> parameters = null)
        {
            if (source == null || source.Length == 0)
                return Array.Empty<StateMachineBehaviour>();

            var list = new List<StateMachineBehaviour>(source.Length);
            foreach (var b in source)
            {
                if (b == null)
                    continue;
                CollectBehaviourParameters(b, parameters);
                var clone = Object.Instantiate(b);
                clone.name = b.name;
                clone.hideFlags = b.hideFlags;
                AssetDatabase.AddObjectToAsset(clone, parentAsset);
                Undo.RegisterCreatedObjectUndo(clone, PasteUndoName);
                list.Add(clone);
            }

            return list.ToArray();
        }

        private static void CollectStateParameters(AnimatorState state, HashSet<string> parameters)
        {
            if (state == null || parameters == null)
                return;
            if (state.speedParameterActive)
                AddIfNotEmpty(parameters, state.speedParameter);
            if (state.timeParameterActive)
                AddIfNotEmpty(parameters, state.timeParameter);
            if (state.mirrorParameterActive)
                AddIfNotEmpty(parameters, state.mirrorParameter);
            if (state.cycleOffsetParameterActive)
                AddIfNotEmpty(parameters, state.cycleOffsetParameter);
            if (state.motion is BlendTree bt)
                CollectBlendTreeParameters(bt, parameters);
            if (state.behaviours != null)
            {
                foreach (var behaviour in state.behaviours)
                    CollectBehaviourParameters(behaviour, parameters);
            }
        }

        private static void CollectBehaviourParameters(StateMachineBehaviour behaviour, HashSet<string> parameters)
        {
            if (behaviour == null || parameters == null)
                return;

            if (behaviour.GetType().Name.IndexOf("ParameterDriver", StringComparison.Ordinal) < 0)
                return;

            var list = new SerializedObject(behaviour).FindProperty("parameters");
            if (list == null || !list.isArray)
                return;

            for (var i = 0; i < list.arraySize; i++)
            {
                var entry = list.GetArrayElementAtIndex(i);
                foreach (var prop in new[] { entry.FindPropertyRelative("name"), entry.FindPropertyRelative("source") })
                {
                    if (prop != null && prop.propertyType == SerializedPropertyType.String)
                        AddIfNotEmpty(parameters, prop.stringValue);
                }
            }
        }

        private static void CollectBlendTreeParameters(BlendTree bt, HashSet<string> parameters)
        {
            if (bt == null || parameters == null)
                return;
            AddIfNotEmpty(parameters, bt.blendParameter);
            AddIfNotEmpty(parameters, bt.blendParameterY);
            foreach (var child in bt.children)
            {
                AddIfNotEmpty(parameters, child.directBlendParameter);
                if (child.motion is BlendTree nested)
                    CollectBlendTreeParameters(nested, parameters);
            }
        }

        private static void AddIfNotEmpty(HashSet<string> parameters, string name)
        {
            if (!string.IsNullOrEmpty(name))
                parameters.Add(name);
        }

        public static ReorderableList GetLayerList(object layerControllerView) =>
            AnimatorGraphAccess.LayerListField?.GetValue(layerControllerView) as ReorderableList;

        public static AnimatorController GetController(object layerControllerView)
        {
            var host = AnimatorGraphAccess.LayerHostField?.GetValue(layerControllerView);
            if (host == null || AnimatorGraphAccess.HostControllerProp == null)
                return null;
            return AnimatorGraphAccess.HostControllerProp.GetValue(host) as AnimatorController;
        }

        public static void SetSelectedLayerIndex(object layerControllerView, int index)
        {
            AnimatorGraphAccess.LayerSelectedIndexProp?.SetValue(layerControllerView, index);
        }
    }
}
