using System;
using System.Collections.Generic;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウでレイヤーを切り替えたとき、各レイヤーごとのパン / ズームと
    /// サブステートマシン・BlendTree への入れ子表示（パンくず）を復元する。
    /// Unity 標準はレイヤー変更でパンくずをルートだけに戻し、ViewTransform も保存しない。
    /// <see cref="LayerControllerView"/> の OnSelectLayer は set_selectedLayerIndex（内部で ResetUI）のあと
    /// もう一度 ResetUI するため、復元フラグは同一切替のあいだ残し、毎回の ResetBreadCrumbs 後に戻す。
    /// 記憶キーは layerIndex ではなくレイヤー根の StateMachine（作成・並べ替えで index がずれても同一レイヤーを辿る）。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorLayerViewMemory
    {
        private sealed class NavState
        {
            public Object[] Targets = Array.Empty<Object>();
        }

        /// <summary>controller InstanceID と layer 根 StateMachine InstanceID の組 → 最後に見ていたパンくず。</summary>
        private static readonly Dictionary<long, NavState> States = new Dictionary<long, NavState>();

        private static bool _suppress;
        private static bool _pendingRestore;
        private static int _restoreEpoch;
        private static int _restoreControllerId;
        private static int _restoreStateMachineId;
        /// <summary>いま表示中とみなしているレイヤー根 SM（並べ替えで layers[] が先に動いても Save を誤らないため）。</summary>
        private static int _viewingStateMachineId;

        static AnimatorLayerViewMemory()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            static HarmonyMethod Hook(string name) =>
                new HarmonyMethod(AccessTools.Method(typeof(AnimatorLayerViewMemory), name));

            try
            {
                var layerView = AnimatorGraphAccess.LayerControllerViewType;
                var setLayer = layerView != null
                    ? AccessTools.PropertySetter(layerView, "selectedLayerIndex")
                    : null;
                if (setLayer != null)
                    harmony.Patch(setLayer, prefix: Hook(nameof(SelectedLayerIndexPrefix)));

                var resetBreadCrumbs = AnimatorGraphAccess.ToolType != null
                    ? AccessTools.Method(AnimatorGraphAccess.ToolType, "ResetBreadCrumbs")
                    : null;
                if (resetBreadCrumbs != null)
                    harmony.Patch(resetBreadCrumbs, postfix: Hook(nameof(ResetBreadCrumbsPostfix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"[SamiVRCBlocks] AnimatorExtension: レイヤー表示の保持パッチに失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        /// <summary>
        /// レイヤー index が変わる直前に、いまのパンくずと ViewTransform を「旧レイヤー」として保存する。
        /// セッター本体が index を書き換えてから ResetUI するため、ここより後では旧 index が取れない。
        /// </summary>
        private static void SelectedLayerIndexPrefix(object __instance, int value)
        {
            if (_suppress || __instance == null || !AnimatorExtensionSettings.WindowExtension)
                return;

            int oldIndex;
            try
            {
                oldIndex = AnimatorGraphAccess.LayerSelectedIndexProp?.GetValue(__instance) is int i ? i : -1;
            }
            catch (Exception)
            {
                return;
            }

            if (oldIndex < 0 || oldIndex == value)
                return;

            var controller = AnimatorLayerClipboard.GetController(__instance) ?? AnimatorGraphAccess.ActiveController;
            if (controller == null)
                return;

            // layers[] は並べ替え後に先に書き換わることがあるため、index ではなく表示中 SM / パンくずで覚える
            var saveSmId = ResolveViewingStateMachineId(controller, oldIndex);
            Save(controller.GetInstanceID(), saveSmId);

            var restoreSmId = GetLayerStateMachineId(controller, value);
            // 同じレイヤーを追従するだけの index 更新（並べ替え）なら、ResetUI 後に同じ SM を戻せばよい
            _pendingRestore = true;
            _restoreControllerId = controller.GetInstanceID();
            _restoreStateMachineId = restoreSmId != 0 ? restoreSmId : saveSmId;
            var epoch = ++_restoreEpoch;
            // OnSelectLayer が ResetUI を二重に呼ぶため、同一切替が終わるまで pending を残す
            EditorApplication.delayCall += () =>
            {
                if (epoch == _restoreEpoch)
                    _pendingRestore = false;
            };
        }

        /// <summary>
        /// レイヤー切替時のみ、ResetUI がルートだけにしたあとに保存済みの入れ子表示とパン / ズームを戻す。
        /// 同一レイヤー再選択でのルート復帰はそのまま残す。
        /// </summary>
        private static void ResetBreadCrumbsPostfix()
        {
            if (_suppress || !_pendingRestore || !AnimatorExtensionSettings.WindowExtension)
                return;

            // pending は delayCall で落とす（2 回目の ResetUI でも再復元するため）
            Restore(_restoreControllerId, _restoreStateMachineId);
        }

        private static long Key(int controllerId, int stateMachineId) =>
            ((long)controllerId << 32) ^ (uint)stateMachineId;

        private static int GetLayerStateMachineId(AnimatorController controller, int layerIndex)
        {
            if (controller == null || layerIndex < 0)
                return 0;
            var layers = controller.layers;
            if (layers == null || layerIndex >= layers.Length)
                return 0;
            var sm = layers[layerIndex].stateMachine;
            return sm != null ? sm.GetInstanceID() : 0;
        }

        /// <summary>
        /// いま見ているレイヤー根 SM。パンくず先頭 → グラフの RootSM → 直前の viewing → layers[fallbackIndex]。
        /// </summary>
        private static int ResolveViewingStateMachineId(AnimatorController controller, int fallbackLayerIndex)
        {
            var targets = AnimatorGraphAccess.GetBreadCrumbTargets();
            foreach (var t in targets)
            {
                if (t is AnimatorStateMachine sm)
                    return sm.GetInstanceID();
            }

            var root = AnimatorGraphAccess.RootStateMachine;
            if (root != null)
                return root.GetInstanceID();

            if (_viewingStateMachineId != 0)
                return _viewingStateMachineId;

            return GetLayerStateMachineId(controller, fallbackLayerIndex);
        }

        private static void Save(int controllerId, int stateMachineId)
        {
            if (controllerId == 0 || stateMachineId == 0)
                return;

            // カラム表示中ならパン / ズームを根ごとに残してから離れる
            AnimatorBlendTreeColumnView.Sync();
            AnimatorGraphAccess.StoreCurrentViewPosition();

            var targets = AnimatorGraphAccess.GetBreadCrumbTargets();
            // ステート Motion の BT 表示中はパンくずに State だけで BT が無いことがある。
            // CurrentBlendTreeRoot が取れるなら、末尾が State / BT であることを保存内容で保証する。
            EnsureBlendTreeBreadcrumbCaptured(targets);

            if (targets.Count == 0)
                return;

            var alive = new List<Object>(targets.Count);
            foreach (var t in targets)
            {
                if (t != null)
                    alive.Add(t);
            }

            if (alive.Count == 0)
                return;

            States[Key(controllerId, stateMachineId)] = new NavState { Targets = alive.ToArray() };
            _viewingStateMachineId = stateMachineId;
        }

        /// <summary>
        /// 表示中が BlendTree なのにパンくずが StateMachine で終わっている場合の保険（通常は State で終わる）。
        /// </summary>
        private static void EnsureBlendTreeBreadcrumbCaptured(List<Object> targets)
        {
            var root = AnimatorGraphAccess.CurrentBlendTreeRoot;
            if (root == null || targets.Count == 0)
                return;
            var last = targets[targets.Count - 1];
            if (last is BlendTree || last is AnimatorState)
                return;
            // 想定外: SM のまま BT を見ている。Selection からステートを補う
            if (Selection.activeObject is AnimatorState state && state.motion is BlendTree)
                targets.Add(state);
        }

        private static void Restore(int controllerId, int stateMachineId)
        {
            if (controllerId == 0 || stateMachineId == 0)
                return;

            var active = AnimatorGraphAccess.ActiveController;
            if (active == null || active.GetInstanceID() != controllerId)
                return;

            // 選択 index 側のレイヤー根が、復元しようとしている SM と一致するか（並べ替え後の index ずれを吸収）
            var selectedSmId = GetLayerStateMachineId(active, AnimatorGraphAccess.SelectedLayerIndex);
            if (selectedSmId != 0 && selectedSmId != stateMachineId)
                return;

            _viewingStateMachineId = stateMachineId;

            if (!States.TryGetValue(Key(controllerId, stateMachineId), out var nav) || nav?.Targets == null || nav.Targets.Length == 0)
            {
                AnimatorGraphAccess.CenterView();
                AnimatorGraphAccess.RepaintTool();
                return;
            }

            var sms = new List<AnimatorStateMachine>();
            AnimatorState state = null;
            var blendTrees = new List<BlendTree>();
            foreach (var t in nav.Targets)
            {
                if (t == null)
                    continue;
                switch (t)
                {
                    case AnimatorStateMachine sm when state == null && blendTrees.Count == 0:
                        sms.Add(sm);
                        break;
                    case AnimatorState st when blendTrees.Count == 0:
                        state = st;
                        break;
                    case BlendTree bt:
                        blendTrees.Add(bt);
                        break;
                }
            }

            if (sms.Count == 0)
            {
                AnimatorGraphAccess.CenterView();
                AnimatorGraphAccess.RepaintTool();
                return;
            }

            _suppress = true;
            try
            {
                if (!AnimatorGraphAccess.TryBuildBreadCrumbsFromSMHierarchy(sms))
                    return;

                // 末尾がまだ SM のあいだに activeStateMachine を合わせる（このあと State を積むと更新されない）
                AnimatorGraphAccess.UpdateStateMachineSelection();
                AnimatorGraphAccess.RebuildGraph(updateSelection: true);

                if (state != null)
                    AnimatorGraphAccess.TryAddBreadCrumb(state, false);

                foreach (var bt in blendTrees)
                    AnimatorGraphAccess.TryAddBreadCrumb(bt, false);

                // State / BlendTree なら BlendTree グラフへ切り替え（カラム表示の CurrentBlendTreeRoot もここで有効になる）
                AnimatorGraphAccess.UpdateGraph();
                AnimatorGraphAccess.CenterView();
                AnimatorBlendTreeColumnView.Sync();
                AnimatorGraphAccess.RepaintTool();
            }
            finally
            {
                _suppress = false;
            }
        }
    }
}
