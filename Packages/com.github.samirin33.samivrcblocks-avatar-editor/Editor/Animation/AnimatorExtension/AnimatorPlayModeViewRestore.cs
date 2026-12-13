using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Samirin33.AvatarEditor.Animation.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Play モードで NDMF / MA Merge Animator により統合された先の AnimatorController へ、
    /// エディタで開いていたレイヤー・階層・BlendTree 表示と入れ子カードの展開状態を復元する。
    /// Play 終了後も、元のアセット側へ同じ表示位置を復元する。
    /// Av3Emulator の「Animator to Debug」（FX など）とも整合するよう、プレイアブル種別を優先して選ぶ。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorPlayModeViewRestore
    {
        private const string SnapshotSessionKey = "SamiVRCBlocks.AnimatorPlayMode.NavSnapshot";
        private const int MaxRestoreAttempts = 12;
        private static bool _restoreForEditMode;
        private const string MergeAnimatorTypeName = "nadena.dev.modular_avatar.core.ModularAvatarMergeAnimator";
        private static readonly Type LyumaRuntimeType = AccessTools.TypeByName("Lyuma.Av3Emulator.Runtime.LyumaAv3Runtime");
        private static readonly Type LyumaEmulatorType = AccessTools.TypeByName("Lyuma.Av3Emulator.Runtime.LyumaAv3Emulator");
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [Serializable]
        private sealed class Snapshot
        {
            public string sourceControllerGuid = "";
            public string sourceControllerName = "";
            /// <summary>
            /// Play 開始直前に開いていたアセット（MA Merge Animator の統合元など）。
            /// Play 中の統合先 FX で上書きせず、Edit 復帰時は必ずこちらを開く。
            /// </summary>
            public string editControllerGuid = "";
            public string editControllerName = "";
            public string editLayerName = "";
            public int editLayerIndex;
            public string[] editSmPath = Array.Empty<string>();
            public string editStateName = "";
            public string[] editBlendTreePath = Array.Empty<string>();
            public string[] editCollapsedRelPaths = Array.Empty<string>();
            public bool editViewingBlendTree;
            /// <summary>VRC のプレイアブル種別（Base / FX / Gesture など）。FX の「Base Layer」と Base プレイアブルの取り違え防止用。</summary>
            public string playableLayerType = "";
            public string layerName = "";
            public int layerIndex;
            public string[] smPath = Array.Empty<string>();
            public string stateName = "";
            public string[] blendTreePath = Array.Empty<string>();
            public string[] collapsedRelPaths = Array.Empty<string>();
            public bool viewingBlendTree;
        }

        private static int _restoreAttempts;

        static AnimatorPlayModeViewRestore()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            switch (state)
            {
                case PlayModeStateChange.ExitingEditMode:
                    CaptureSnapshot();
                    break;
                case PlayModeStateChange.EnteredPlayMode:
                    _restoreForEditMode = false;
                    _restoreAttempts = 0;
                    // NDMF Apply-on-Play / Animator 再生成の直後に遅延して復元する
                    EditorApplication.delayCall += TryRestoreScheduled;
                    break;
                case PlayModeStateChange.ExitingPlayMode:
                    // Play 中に辿った階層をスナップショットへ反映（元アセット GUID は維持）
                    RefreshSnapshotNavigationFromCurrentView();
                    break;
                case PlayModeStateChange.EnteredEditMode:
                    _restoreForEditMode = true;
                    _restoreAttempts = 0;
                    EditorApplication.delayCall += TryRestoreScheduled;
                    break;
            }
        }

        private static void TryRestoreScheduled()
        {
            if (_restoreForEditMode)
            {
                if (EditorApplication.isPlaying)
                    return;
            }
            else if (!EditorApplication.isPlaying)
            {
                return;
            }

            if (TryRestoreFromSnapshot(_restoreForEditMode))
                return;
            if (++_restoreAttempts >= MaxRestoreAttempts)
                return;
            EditorApplication.delayCall += TryRestoreScheduled;
        }

        private static void CaptureSnapshot()
        {
            var controller = AnimatorGraphAccess.ActiveController;
            if (controller == null)
            {
                SessionState.EraseString(SnapshotSessionKey);
                return;
            }

            var smNames = new List<string>();
            var stateName = "";
            var blendTreeNames = new List<string>();
            foreach (var target in AnimatorGraphAccess.GetBreadCrumbTargets())
            {
                switch (target)
                {
                    case AnimatorStateMachine sm:
                        smNames.Add(sm.name);
                        break;
                    case AnimatorState state:
                        stateName = state.name;
                        break;
                    case BlendTree bt:
                        blendTreeNames.Add(bt.name);
                        break;
                }
            }

            var layerIndex = AnimatorGraphAccess.SelectedLayerIndex;
            var layers = controller.layers;
            var layerName = layerIndex >= 0 && layerIndex < layers.Length ? layers[layerIndex].name : "";
            var rootBt = AnimatorGraphAccess.CurrentBlendTreeRoot;
            var viewingBt = rootBt != null;
            // パンくずに BlendTree が無くても、ステートの Motion が BT ならカラム表示中
            if (viewingBt && blendTreeNames.Count == 0)
                blendTreeNames.Add(rootBt.name);

            var guid = GetAssetGuid(controller) ?? "";
            var collapsed = viewingBt
                ? AnimatorBlendTreeColumnView.CollectCollapsedRelativePaths(rootBt).ToArray()
                : Array.Empty<string>();
            var smPath = smNames.ToArray();
            var blendTreePath = blendTreeNames.ToArray();
            var snap = new Snapshot
            {
                sourceControllerGuid = guid,
                sourceControllerName = controller.name,
                // Edit 復帰専用（Play 中の統合先で上書きしない）
                editControllerGuid = guid,
                editControllerName = controller.name,
                editLayerName = layerName ?? "",
                editLayerIndex = layerIndex,
                editSmPath = smPath,
                editStateName = stateName,
                editBlendTreePath = blendTreePath,
                editCollapsedRelPaths = collapsed,
                editViewingBlendTree = viewingBt,
                playableLayerType = ResolvePlayableLayerType(controller) ?? "",
                layerName = layerName ?? "",
                layerIndex = layerIndex,
                smPath = smPath,
                stateName = stateName,
                blendTreePath = blendTreePath,
                collapsedRelPaths = collapsed,
                viewingBlendTree = viewingBt
            };
            SessionState.SetString(SnapshotSessionKey, EditorJsonUtility.ToJson(snap));
        }

        /// <summary>
        /// Play 終了直前の表示位置で Play 用ナビだけ更新する。
        /// edit*（統合前アセット）と source* は触らない — 統合後 FX の GUID で Edit 復帰先が化けるのを防ぐ。
        /// </summary>
        private static void RefreshSnapshotNavigationFromCurrentView()
        {
            var json = SessionState.GetString(SnapshotSessionKey, "");
            if (string.IsNullOrEmpty(json))
                return;

            var snap = new Snapshot();
            try
            {
                EditorJsonUtility.FromJsonOverwrite(json, snap);
            }
            catch (Exception)
            {
                return;
            }

            var controller = AnimatorGraphAccess.ActiveController;
            if (controller == null)
                return;

            // 開いているのが Edit 開始時と同じアセットのときだけナビを同期（統合先では層名が変わるため）
            var guid = GetAssetGuid(controller);
            if (string.IsNullOrEmpty(guid) || guid != snap.editControllerGuid)
                return;

            var smNames = new List<string>();
            var stateName = "";
            var blendTreeNames = new List<string>();
            foreach (var target in AnimatorGraphAccess.GetBreadCrumbTargets())
            {
                switch (target)
                {
                    case AnimatorStateMachine sm:
                        smNames.Add(sm.name);
                        break;
                    case AnimatorState state:
                        stateName = state.name;
                        break;
                    case BlendTree bt:
                        blendTreeNames.Add(bt.name);
                        break;
                }
            }

            var layerIndex = AnimatorGraphAccess.SelectedLayerIndex;
            var layers = controller.layers;
            var layerName = layerIndex >= 0 && layerIndex < layers.Length ? layers[layerIndex].name : "";
            var rootBt = AnimatorGraphAccess.CurrentBlendTreeRoot;
            var viewingBt = rootBt != null;
            if (viewingBt && blendTreeNames.Count == 0)
                blendTreeNames.Add(rootBt.name);

            snap.layerName = layerName ?? "";
            snap.layerIndex = layerIndex;
            snap.smPath = smNames.ToArray();
            snap.stateName = stateName;
            snap.blendTreePath = blendTreeNames.ToArray();
            snap.collapsedRelPaths = viewingBt
                ? AnimatorBlendTreeColumnView.CollectCollapsedRelativePaths(rootBt).ToArray()
                : Array.Empty<string>();
            snap.viewingBlendTree = viewingBt;

            // 同一アセットを開いたまま Play した場合のみ Edit 側ナビも更新
            snap.editLayerName = snap.layerName;
            snap.editLayerIndex = snap.layerIndex;
            snap.editSmPath = snap.smPath;
            snap.editStateName = snap.stateName;
            snap.editBlendTreePath = snap.blendTreePath;
            snap.editCollapsedRelPaths = snap.collapsedRelPaths;
            snap.editViewingBlendTree = snap.viewingBlendTree;

            SessionState.SetString(SnapshotSessionKey, EditorJsonUtility.ToJson(snap));
        }

        /// <summary>
        /// シーン上の VRCAvatarDescriptor / MA Merge Animator から、このコントローラーが属するプレイアブル種別を推定する。
        /// </summary>
        private static string ResolvePlayableLayerType(AnimatorController controller)
        {
            if (controller == null)
                return null;
            var guid = GetAssetGuid(controller);

            foreach (var anim in Object.FindObjectsOfType<Animator>(true))
            {
                if (anim == null)
                    continue;
                var root = anim.transform.root != null ? anim.transform.root.gameObject : anim.gameObject;
                foreach (var entry in AvatarAnimatorControllerCollector.GetDescriptorControllers(root))
                {
                    if (ControllersEqual(entry.Controller, controller, guid))
                        return entry.Label;
                }

                foreach (var merge in root.GetComponentsInChildren(FindType(MergeAnimatorTypeName), true))
                {
                    if (merge == null)
                        continue;
                    var type = merge.GetType();
                    var mergeController = type.GetField("animator", InstanceFlags)?.GetValue(merge) as RuntimeAnimatorController;
                    if (!ControllersEqual(mergeController, controller, guid))
                        continue;
                    var layerType = type.GetField("layerType", InstanceFlags)?.GetValue(merge);
                    if (layerType != null)
                        return layerType.ToString();
                }
            }

            return null;
        }

        private static bool ControllersEqual(RuntimeAnimatorController a, AnimatorController b, string bGuid)
        {
            if (a == null || b == null)
                return false;
            var ua = UnwrapController(a);
            if (ua == b)
                return true;
            if (string.IsNullOrEmpty(bGuid))
                return false;
            return GetAssetGuid(ua) == bGuid || GetAssetGuid(a) == bGuid;
        }

        private static Type FindType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName))
                return null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var t = assembly.GetType(fullName, false);
                if (t != null)
                    return t;
            }

            return null;
        }

        private static bool TryRestoreFromSnapshot(bool editMode)
        {
            var json = SessionState.GetString(SnapshotSessionKey, "");
            if (string.IsNullOrEmpty(json))
                return false;

            var snap = new Snapshot();
            try
            {
                EditorJsonUtility.FromJsonOverwrite(json, snap);
            }
            catch (Exception)
            {
                return false;
            }

            // Edit 復帰は統合前アセット用フィールドを使う
            if (editMode)
                ApplyEditSnapshotFields(snap);

            if (string.IsNullOrEmpty(snap.layerName) && (snap.smPath == null || snap.smPath.Length == 0))
                return false;

            AnimatorController controller;
            Animator animator;
            int layerIndex;
            if (editMode)
            {
                if (!TryFindEditModeTarget(snap, out controller, out layerIndex))
                    return false;
                animator = null;
            }
            else if (!TryFindPlayModeTarget(snap, out controller, out animator, out layerIndex))
            {
                return false;
            }

            if (!AnimatorGraphAccess.TrySetAnimatorController(controller))
                return false;
            if (editMode)
                AnimatorGraphAccess.TrySetPreviewAnimator(null);
            else if (animator != null)
                AnimatorGraphAccess.TrySetPreviewAnimator(animator);
            if (!AnimatorGraphAccess.TrySetSelectedLayerIndex(layerIndex))
                return false;

            if (!editMode)
            {
                // Av3 が ViewAnimatorOnlyNoParams でウィンドウを上書きしないよう、開いたプレイアブルと揃える
                TrySyncAv3ViewAnimator(ResolvePreferredPlayableType(snap));
            }

            var hierarchy = ResolveStateMachineHierarchy(controller, layerIndex, snap.smPath);
            if (hierarchy == null || hierarchy.Count == 0)
                return false;

            // Play 中は設定次第でフォーカスを奪わない（Edit 復帰時は復元先を見せるためフォーカスする）
            var focusWindow = editMode || AnimatorExtensionSettings.FocusOnPlayMode;
            if (!AnimatorGraphAccess.TryNavigateTo(layerIndex, hierarchy, null, focusWindow))
                return false;

            AnimatorState state = null;
            if (!string.IsNullOrEmpty(snap.stateName))
            {
                state = FindStateByName(hierarchy[hierarchy.Count - 1], snap.stateName);
                if (state != null)
                    AnimatorGraphAccess.TryAddBreadCrumb(state, false);
            }

            BlendTree viewedRoot = null;
            if (snap.viewingBlendTree)
            {
                viewedRoot = ResolveBlendTreeAlongPath(controller, layerIndex, state, snap.blendTreePath);
                if (viewedRoot != null)
                {
                    // ステートの Motion そのものならパンくずはステートのままでよい（CurrentBlendTreeRoot が Motion を返す）
                    var stateMotion = GetStateBlendTree(controller, layerIndex, state);
                    if (!ReferenceEquals(viewedRoot, stateMotion))
                    {
                        // 入れ子の BlendTree まで降りている場合は、ルートから順にパンくずを積む
                        foreach (var bt in EnumerateBlendTreeChain(stateMotion, snap.blendTreePath))
                            AnimatorGraphAccess.TryAddBreadCrumb(bt, false);
                    }
                }
            }

            AnimatorGraphAccess.RebuildGraph();

            if (viewedRoot != null && snap.collapsedRelPaths != null && snap.collapsedRelPaths.Length > 0)
            {
                // 相対パスは「表示ルート直下から」なので、パンくず末尾の BT / ステート Motion をルートにする
                var applyRoot = AnimatorGraphAccess.CurrentBlendTreeRoot ?? viewedRoot;
                AnimatorBlendTreeColumnView.ApplyCollapsedRelativePaths(applyRoot, snap.collapsedRelPaths);
            }

            AnimatorGraphAccess.RepaintTool();
            return true;
        }

        /// <summary>Edit 復帰用に、Play 開始前に凍結したフィールドを復元用フィールドへ載せる。</summary>
        private static void ApplyEditSnapshotFields(Snapshot snap)
        {
            if (snap == null)
                return;

            // 旧スナップショット互換: edit* が空なら source* / 通常フィールドを使う
            if (!string.IsNullOrEmpty(snap.editControllerGuid) || !string.IsNullOrEmpty(snap.editControllerName))
            {
                snap.sourceControllerGuid = snap.editControllerGuid;
                snap.sourceControllerName = snap.editControllerName;
            }

            if (!string.IsNullOrEmpty(snap.editLayerName) || (snap.editSmPath != null && snap.editSmPath.Length > 0))
            {
                snap.layerName = snap.editLayerName ?? "";
                snap.layerIndex = snap.editLayerIndex;
                snap.smPath = snap.editSmPath ?? Array.Empty<string>();
                snap.stateName = snap.editStateName ?? "";
                snap.blendTreePath = snap.editBlendTreePath ?? Array.Empty<string>();
                snap.collapsedRelPaths = snap.editCollapsedRelPaths ?? Array.Empty<string>();
                snap.viewingBlendTree = snap.editViewingBlendTree;
            }
        }

        /// <summary>
        /// Edit モード復帰時は Play 開始前に開いていたアセットへ戻す。
        /// MA Merge Animator の統合元を優先し、アバター大本の FX には落とさない。
        /// </summary>
        private static bool TryFindEditModeTarget(Snapshot snap, out AnimatorController controller, out int layerIndex)
        {
            controller = null;
            layerIndex = -1;

            var guid = snap.sourceControllerGuid;
            var name = snap.sourceControllerName;

            if (!string.IsNullOrEmpty(guid))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(path))
                    controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            }

            // 名前フォールバックは MA Merge の統合元を Descriptor の大本 FX より先に探す
            if (controller == null && !string.IsNullOrEmpty(name))
                controller = FindControllerFromMergeAnimators(name) ?? FindControllerFromDescriptors(name);

            if (controller == null)
                return false;

            layerIndex = FindLayerIndex(controller, snap.layerName, snap.layerIndex);
            if (layerIndex < 0)
                return false;

            // 階層が完全一致しなくても、辿れるところまで復元する
            if (HierarchyExists(controller, layerIndex, snap.smPath, snap.stateName))
                return true;

            if (HierarchyExists(controller, layerIndex, snap.smPath, null))
            {
                snap.stateName = "";
                snap.viewingBlendTree = false;
                return true;
            }

            if (HierarchyExists(controller, layerIndex, Array.Empty<string>(), null))
            {
                snap.smPath = Array.Empty<string>();
                snap.stateName = "";
                snap.viewingBlendTree = false;
                return true;
            }

            return false;
        }

        private static AnimatorController FindControllerFromMergeAnimators(string controllerName)
        {
            if (string.IsNullOrEmpty(controllerName))
                return null;
            var mergeType = FindType(MergeAnimatorTypeName);
            if (mergeType == null)
                return null;

            foreach (var anim in Object.FindObjectsOfType<Animator>(true))
            {
                if (anim == null)
                    continue;
                var root = anim.transform.root != null ? anim.transform.root.gameObject : anim.gameObject;
                foreach (var merge in root.GetComponentsInChildren(mergeType, true))
                {
                    if (merge == null)
                        continue;
                    var mergeController = merge.GetType().GetField("animator", InstanceFlags)?.GetValue(merge) as RuntimeAnimatorController;
                    var c = UnwrapController(mergeController);
                    if (c != null && c.name == controllerName)
                        return c;
                }
            }

            return null;
        }

        private static AnimatorController FindControllerFromDescriptors(string controllerName)
        {
            if (string.IsNullOrEmpty(controllerName))
                return null;

            foreach (var anim in Object.FindObjectsOfType<Animator>(true))
            {
                if (anim == null)
                    continue;
                var root = anim.transform.root != null ? anim.transform.root.gameObject : anim.gameObject;
                foreach (var entry in AvatarAnimatorControllerCollector.GetDescriptorControllers(root))
                {
                    var c = UnwrapController(entry.Controller);
                    if (c != null && c.name == controllerName)
                        return c;
                }
            }

            return null;
        }

        private static bool TryFindPlayModeTarget(Snapshot snap, out AnimatorController controller, out Animator animator, out int layerIndex)
        {
            controller = null;
            animator = null;
            layerIndex = -1;

            var preferredPlayable = ResolvePreferredPlayableType(snap);

            // 1) Av3Emulator の allControllers（Debug / View 対象）を最優先
            if (TryMatchFromAv3(snap, preferredPlayable, out controller, out animator, out layerIndex))
                return true;

            // 2) 既に Live Link されている Preview Animator
            var preview = AnimatorGraphAccess.PreviewAnimator;
            if (TryMatchOnAnimator(preview, snap, preferredPlayable, out controller, out layerIndex))
            {
                animator = preview;
                return true;
            }

            foreach (var anim in Object.FindObjectsOfType<Animator>())
            {
                if (anim == null || !anim.isActiveAndEnabled)
                    continue;
                if (!TryMatchOnAnimator(anim, snap, preferredPlayable, out controller, out layerIndex))
                    continue;
                animator = anim;
                return true;
            }

            // Animator が無効でも Descriptor に載っている一時コントローラーを探す
            foreach (var anim in Object.FindObjectsOfType<Animator>(true))
            {
                if (anim == null)
                    continue;
                var root = anim.transform.root != null ? anim.transform.root.gameObject : anim.gameObject;
                if (TryMatchDescriptorEntries(root, snap, preferredPlayable, out controller, out layerIndex))
                {
                    animator = anim;
                    return true;
                }
            }

            controller = null;
            layerIndex = -1;
            return false;
        }

        /// <summary>スナップショットのプレイアブル種別、無ければ Av3 の Debug / View 設定。</summary>
        private static string ResolvePreferredPlayableType(Snapshot snap)
        {
            if (snap != null && !string.IsNullOrEmpty(snap.playableLayerType))
                return snap.playableLayerType;
            return GetAv3PreferredPlayableType() ?? "";
        }

        private static string GetAv3PreferredPlayableType()
        {
            if (LyumaRuntimeType == null)
                return null;

            foreach (var runtime in Object.FindObjectsOfType(LyumaRuntimeType))
            {
                if (runtime == null || IsAv3Clone(runtime))
                    continue;

                var view = LyumaRuntimeType.GetField("ViewAnimatorOnlyNoParams", InstanceFlags)?.GetValue(runtime)?.ToString();
                if (!string.IsNullOrEmpty(view) && !string.Equals(view, "Base", StringComparison.OrdinalIgnoreCase))
                    return view;

                var debug = LyumaRuntimeType.GetField("DebugDuplicateAnimator", InstanceFlags)?.GetValue(runtime)?.ToString();
                if (!string.IsNullOrEmpty(debug))
                    return debug;
            }

            if (LyumaEmulatorType == null)
                return null;
            var emulator = Object.FindObjectOfType(LyumaEmulatorType);
            if (emulator == null)
                return null;
            return LyumaEmulatorType.GetField("DefaultAnimatorToDebug", InstanceFlags)?.GetValue(emulator)?.ToString();
        }

        private static bool IsAv3Clone(object runtime)
        {
            var mirror = LyumaRuntimeType.GetField("IsMirrorClone", InstanceFlags)?.GetValue(runtime) as bool? ?? false;
            var shadow = LyumaRuntimeType.GetField("IsShadowClone", InstanceFlags)?.GetValue(runtime) as bool? ?? false;
            return mirror || shadow;
        }

        private static bool TryMatchFromAv3(Snapshot snap, string preferredPlayable, out AnimatorController controller, out Animator animator, out int layerIndex)
        {
            controller = null;
            animator = null;
            layerIndex = -1;
            if (LyumaRuntimeType == null)
                return false;

            foreach (var runtime in Object.FindObjectsOfType(LyumaRuntimeType))
            {
                if (runtime == null || IsAv3Clone(runtime))
                    continue;

                var allControllers = LyumaRuntimeType.GetField("allControllers", InstanceFlags)?.GetValue(runtime) as IDictionary;
                if (allControllers == null || allControllers.Count == 0)
                    continue;

                var playableKey = preferredPlayable;
                if (string.IsNullOrEmpty(playableKey))
                {
                    playableKey = LyumaRuntimeType.GetField("ViewAnimatorOnlyNoParams", InstanceFlags)?.GetValue(runtime)?.ToString()
                                  ?? LyumaRuntimeType.GetField("DebugDuplicateAnimator", InstanceFlags)?.GetValue(runtime)?.ToString();
                }

                if (string.IsNullOrEmpty(playableKey))
                    continue;

                var rac = FindDictionaryValueByKeyName(allControllers, playableKey) as RuntimeAnimatorController;
                if (rac == null)
                    continue;
                if (!TryMatchController(rac, snap, out controller, out layerIndex))
                    continue;

                animator = LyumaRuntimeType.GetField("animator", InstanceFlags)?.GetValue(runtime) as Animator;
                return true;
            }

            return false;
        }

        private static object FindDictionaryValueByKeyName(IDictionary dict, string keyName)
        {
            if (dict == null || string.IsNullOrEmpty(keyName))
                return null;
            foreach (DictionaryEntry entry in dict)
            {
                if (entry.Key != null && string.Equals(entry.Key.ToString(), keyName, StringComparison.OrdinalIgnoreCase))
                    return entry.Value;
            }

            return null;
        }

        /// <summary>
        /// Av3 の ViewAnimatorOnlyNoParams を復元先プレイアブルに合わせ、直後の updateAnimatorWindowDelegate 上書きを防ぐ。
        /// </summary>
        private static void TrySyncAv3ViewAnimator(string playableLayerType)
        {
            if (LyumaRuntimeType == null || string.IsNullOrEmpty(playableLayerType))
                return;

            foreach (var runtime in Object.FindObjectsOfType(LyumaRuntimeType))
            {
                if (runtime == null || IsAv3Clone(runtime))
                    continue;

                var viewField = LyumaRuntimeType.GetField("ViewAnimatorOnlyNoParams", InstanceFlags);
                if (viewField == null || !viewField.FieldType.IsEnum)
                    continue;

                try
                {
                    var current = viewField.GetValue(runtime)?.ToString();
                    if (string.Equals(current, playableLayerType, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var value = Enum.Parse(viewField.FieldType, playableLayerType, true);
                    viewField.SetValue(runtime, value);
                }
                catch (Exception)
                {
                    // Av3 未初期化・列挙不一致は無視
                }
            }
        }

        private static bool TryMatchDescriptorEntries(GameObject root, Snapshot snap, string preferredPlayable, out AnimatorController controller, out int layerIndex)
        {
            controller = null;
            layerIndex = -1;
            AnimatorController fallback = null;
            var fallbackIndex = -1;

            foreach (var entry in AvatarAnimatorControllerCollector.GetDescriptorControllers(root))
            {
                if (!IsPlayableLabelAllowed(entry.Label, preferredPlayable))
                    continue;
                if (!TryMatchController(entry.Controller, snap, out var c, out var idx))
                    continue;

                var score = ScoreControllerCandidate(entry.Label, c, snap, preferredPlayable);
                if (score >= 100)
                {
                    controller = c;
                    layerIndex = idx;
                    return true;
                }

                if (fallback == null || score > ScoreControllerCandidate(entry.Label, fallback, snap, preferredPlayable))
                {
                    fallback = c;
                    fallbackIndex = idx;
                }
            }

            if (fallback == null)
                return false;
            controller = fallback;
            layerIndex = fallbackIndex;
            return true;
        }

        private static bool TryMatchOnAnimator(Animator anim, Snapshot snap, string preferredPlayable, out AnimatorController controller, out int layerIndex)
        {
            controller = null;
            layerIndex = -1;
            if (anim == null)
                return false;

            AnimatorController best = null;
            var bestIndex = -1;
            var bestScore = -1;
            AnimatorController sourceFallback = null;
            var sourceFallbackIndex = -1;

            foreach (var entry in AvatarAnimatorControllerCollector.GetControllers(anim))
            {
                if (!IsPlayableLabelAllowed(entry.Label, preferredPlayable))
                    continue;
                if (!TryMatchController(entry.Controller, snap, out var c, out var idx))
                    continue;

                // 元アセットそのものより、NDMF / MA で生成された一時コントローラーを優先する
                if (!string.IsNullOrEmpty(snap.sourceControllerGuid) && GetAssetGuid(c) == snap.sourceControllerGuid)
                {
                    if (sourceFallback == null)
                    {
                        sourceFallback = c;
                        sourceFallbackIndex = idx;
                    }

                    continue;
                }

                var score = ScoreControllerCandidate(entry.Label, c, snap, preferredPlayable);
                if (score > bestScore)
                {
                    best = c;
                    bestIndex = idx;
                    bestScore = score;
                }
            }

            if (best != null)
            {
                controller = best;
                layerIndex = bestIndex;
                return true;
            }

            if (sourceFallback == null)
                return false;
            controller = sourceFallback;
            layerIndex = sourceFallbackIndex;
            return true;
        }

        /// <summary>
        /// 希望プレイアブルが FX のとき Base を弾く。「Animator」ラベルは種別不明なので、希望がある場合は使わない。
        /// </summary>
        private static bool IsPlayableLabelAllowed(string entryLabel, string preferredPlayable)
        {
            if (string.IsNullOrEmpty(preferredPlayable))
                return true;
            if (string.IsNullOrEmpty(entryLabel))
                return false;
            if (string.Equals(entryLabel, "Animator", StringComparison.OrdinalIgnoreCase))
                return false;
            return string.Equals(entryLabel, preferredPlayable, StringComparison.OrdinalIgnoreCase);
        }

        private static int ScoreControllerCandidate(string entryLabel, AnimatorController controller, Snapshot snap, string preferredPlayable)
        {
            var score = 0;
            if (!string.IsNullOrEmpty(preferredPlayable) &&
                string.Equals(entryLabel, preferredPlayable, StringComparison.OrdinalIgnoreCase))
                score += 100;
            if (!string.IsNullOrEmpty(snap.sourceControllerName) &&
                controller != null &&
                string.Equals(controller.name, snap.sourceControllerName, StringComparison.Ordinal))
                score += 10;
            if (!string.IsNullOrEmpty(snap.sourceControllerName) &&
                controller != null &&
                controller.name.IndexOf(snap.sourceControllerName, StringComparison.OrdinalIgnoreCase) >= 0)
                score += 5;
            return score;
        }

        /// <summary>スナップショットのレイヤー・ステートマシン階層・ステートを持つコントローラーか。</summary>
        private static bool TryMatchController(RuntimeAnimatorController rac, Snapshot snap, out AnimatorController controller, out int layerIndex)
        {
            controller = UnwrapController(rac);
            layerIndex = controller != null ? FindLayerIndex(controller, snap.layerName, snap.layerIndex) : -1;
            return layerIndex >= 0 && HierarchyExists(controller, layerIndex, snap.smPath, snap.stateName);
        }

        private static string GetAssetGuid(Object asset)
        {
            var path = AssetDatabase.GetAssetPath(asset);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.AssetPathToGUID(path);
        }

        private static AnimatorController UnwrapController(RuntimeAnimatorController rac)
        {
            while (rac is AnimatorOverrideController oc)
                rac = oc.runtimeAnimatorController;
            return rac as AnimatorController;
        }

        private static int FindLayerIndex(AnimatorController controller, string layerName, int fallbackIndex)
        {
            var layers = controller.layers;
            if (!string.IsNullOrEmpty(layerName))
            {
                for (var i = 0; i < layers.Length; i++)
                {
                    if (layers[i].name == layerName)
                        return i;
                }
            }

            if (fallbackIndex >= 0 && fallbackIndex < layers.Length)
                return fallbackIndex;
            return layers.Length > 0 ? 0 : -1;
        }

        private static bool HierarchyExists(AnimatorController controller, int layerIndex, string[] smPath, string stateName)
        {
            var hierarchy = ResolveStateMachineHierarchy(controller, layerIndex, smPath);
            if (hierarchy == null || hierarchy.Count == 0)
                return false;
            if (string.IsNullOrEmpty(stateName))
                return true;
            return FindStateByName(hierarchy[hierarchy.Count - 1], stateName) != null;
        }

        private static List<AnimatorStateMachine> ResolveStateMachineHierarchy(AnimatorController controller, int layerIndex, string[] smPath)
        {
            var layers = controller.layers;
            if (layerIndex < 0 || layerIndex >= layers.Length)
                return null;
            var layer = layers[layerIndex];
            var root = layer.syncedLayerIndex >= 0 && layer.syncedLayerIndex < layers.Length
                ? layers[layer.syncedLayerIndex].stateMachine
                : layer.stateMachine;
            if (root == null)
                return null;

            var result = new List<AnimatorStateMachine> { root };
            if (smPath == null || smPath.Length == 0)
                return result;

            // smPath[0] はルート SM 名。一致しなくてもルートから辿る（名前変更・接頭辞対策）
            var current = root;
            for (var i = smPath[0] == root.name ? 1 : 0; i < smPath.Length; i++)
            {
                current = FindChildStateMachine(current, smPath[i]);
                if (current == null)
                    break;
                result.Add(current);
            }

            return result;
        }

        private static AnimatorStateMachine FindChildStateMachine(AnimatorStateMachine parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name))
                return null;
            foreach (var child in parent.stateMachines)
            {
                if (child.stateMachine != null && child.stateMachine.name == name)
                    return child.stateMachine;
            }

            return null;
        }

        private static AnimatorState FindStateByName(AnimatorStateMachine sm, string name)
        {
            if (sm == null || string.IsNullOrEmpty(name))
                return null;
            foreach (var cs in sm.states)
            {
                if (cs.state != null && cs.state.name == name)
                    return cs.state;
            }

            return null;
        }

        private static BlendTree GetStateBlendTree(AnimatorController controller, int layerIndex, AnimatorState state) =>
            state != null ? controller.GetStateEffectiveMotion(state, layerIndex) as BlendTree ?? state.motion as BlendTree : null;

        /// <summary>ステートの BlendTree から <paramref name="blendTreePath"/> を辿れるところまで辿った先（途中で途切れたらそこまで）。</summary>
        private static BlendTree ResolveBlendTreeAlongPath(AnimatorController controller, int layerIndex, AnimatorState state, string[] blendTreePath)
        {
            var root = GetStateBlendTree(controller, layerIndex, state);
            if (root == null)
                return null;
            var deepest = EnumerateBlendTreeChain(root, blendTreePath).LastOrDefault();
            return deepest != null ? deepest : root;
        }

        /// <summary>
        /// <paramref name="blendTreePath"/> に沿って辿った BlendTree を浅い順に返す。
        /// 先頭がルート名と一致するときだけルート自身も含める。
        /// </summary>
        private static IEnumerable<BlendTree> EnumerateBlendTreeChain(BlendTree root, string[] blendTreePath)
        {
            if (root == null || blendTreePath == null || blendTreePath.Length == 0)
                yield break;
            var current = root;
            var start = 0;
            if (blendTreePath[0] == root.name)
            {
                yield return root;
                start = 1;
            }

            for (var i = start; i < blendTreePath.Length; i++)
            {
                var next = FindChildBlendTree(current, blendTreePath[i]);
                if (next == null)
                    yield break;
                yield return next;
                current = next;
            }
        }

        private static BlendTree FindChildBlendTree(BlendTree parent, string name)
        {
            if (parent == null || string.IsNullOrEmpty(name))
                return null;
            foreach (var child in parent.children)
            {
                if (child.motion is BlendTree bt && bt.name == name)
                    return bt;
            }

            return null;
        }
    }
}
