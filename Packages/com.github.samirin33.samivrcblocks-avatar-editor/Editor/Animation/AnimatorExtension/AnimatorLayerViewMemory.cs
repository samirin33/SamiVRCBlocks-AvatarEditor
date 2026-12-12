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
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorLayerViewMemory
    {
        private sealed class NavState
        {
            public Object[] Targets = Array.Empty<Object>();
            /// <summary>パンくず末尾がステートでも Motion が BT なら true（カラム表示中）。</summary>
            public bool ViewingBlendTree;
            public string[] CollapsedRelPaths = Array.Empty<string>();
        }

        /// <summary>controller InstanceID と layerIndex の組 → 最後に見ていたパンくず。</summary>
        private static readonly Dictionary<long, NavState> States = new Dictionary<long, NavState>();

        private static bool _suppress;
        private static bool _pendingRestore;
        private static int _restoreControllerId;
        private static int _restoreLayerIndex;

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

            Save(controller.GetInstanceID(), oldIndex);
            _pendingRestore = true;
            _restoreControllerId = controller.GetInstanceID();
            _restoreLayerIndex = value;
        }

        /// <summary>
        /// レイヤー切替時のみ、ResetUI がルートだけにしたあとに保存済みの入れ子表示とパン / ズームを戻す。
        /// 同一レイヤー再選択でのルート復帰はそのまま残す。
        /// </summary>
        private static void ResetBreadCrumbsPostfix()
        {
            if (_suppress || !_pendingRestore || !AnimatorExtensionSettings.WindowExtension)
            {
                _pendingRestore = false;
                return;
            }

            _pendingRestore = false;
            // 同期で戻す。delayCall にすると、直後の BuildBreadCrumbs（Play モード復元など）を上書きしてしまう
            Restore(_restoreControllerId, _restoreLayerIndex);
        }

        private static long Key(int controllerId, int layerIndex) => ((long)controllerId << 32) ^ (uint)layerIndex;

        private static void Save(int controllerId, int layerIndex)
        {
            if (controllerId == 0 || layerIndex < 0)
                return;

            // カラム表示のパン / ズームを先に確定（離れるとルートが消える）
            AnimatorBlendTreeColumnView.FlushCurrentView();

            // Unity 内蔵キャッシュへ現在のパン / ズームを書き、対象 Object に紐づける
            AnimatorGraphAccess.StoreCurrentViewPosition();

            var targets = AnimatorGraphAccess.GetBreadCrumbTargets();
            var rootBt = AnimatorGraphAccess.CurrentBlendTreeRoot;
            var viewingBt = rootBt != null;

            // 破棄済みを除いてスナップショットする
            var alive = new List<Object>(targets.Count);
            foreach (var t in targets)
            {
                if (t != null)
                    alive.Add(t);
            }

            // パンくずに BT が無くても、ステート Motion が BT なら表示中として残す
            if (alive.Count == 0 && !viewingBt)
                return;

            States[Key(controllerId, layerIndex)] = new NavState
            {
                Targets = alive.ToArray(),
                ViewingBlendTree = viewingBt,
                CollapsedRelPaths = viewingBt
                    ? AnimatorBlendTreeColumnView.CollectCollapsedRelativePaths(rootBt).ToArray()
                    : Array.Empty<string>(),
            };
        }

        private static void Restore(int controllerId, int layerIndex)
        {
            if (controllerId == 0 || layerIndex < 0)
                return;

            var active = AnimatorGraphAccess.ActiveController;
            if (active == null || active.GetInstanceID() != controllerId)
                return;
            if (AnimatorGraphAccess.SelectedLayerIndex != layerIndex)
                return;

            if (!States.TryGetValue(Key(controllerId, layerIndex), out var nav) || nav == null)
            {
                AnimatorGraphAccess.CenterView();
                AnimatorGraphAccess.RepaintTool();
                return;
            }

            var sms = new List<AnimatorStateMachine>();
            AnimatorState state = null;
            var blendTrees = new List<BlendTree>();
            foreach (var t in nav.Targets ?? Array.Empty<Object>())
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

            // パンくずがルート SM だけの未訪問扱いは CenterView のみ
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

                var enterBlendTree = nav.ViewingBlendTree || state != null || blendTrees.Count > 0;
                if (blendTrees.Count > 0)
                {
                    // 末尾だけ updateViewPosition: true → UpdateGraph が走り BlendTree 表示へ切り替わる
                    if (state != null)
                        AnimatorGraphAccess.TryAddBreadCrumb(state, false);
                    for (var i = 0; i < blendTrees.Count; i++)
                        AnimatorGraphAccess.TryAddBreadCrumb(blendTrees[i], i == blendTrees.Count - 1);
                    AnimatorGraphAccess.UpdateGraph();
                }
                else if (state != null)
                {
                    // ステート Motion が BT のときも true が必要（false だと UpdateGraph が呼ばれずカラムが出ない）
                    AnimatorGraphAccess.TryAddBreadCrumb(state, true);
                    AnimatorGraphAccess.UpdateGraph();
                }
                else
                {
                    // サブステートのみ: ノードグラフを作り直し中央へ
                    AnimatorGraphAccess.RebuildGraph();
                    AnimatorGraphAccess.CenterView();
                }

                // RebuildGraph の ValidateBreadCrumbs は同期レイヤー等で State→BT パンくずを落とすことがあるので、
                // BlendTree 表示へ戻すときは呼ばない。
                if (enterBlendTree)
                {
                    var applyRoot = AnimatorGraphAccess.CurrentBlendTreeRoot;
                    if (applyRoot != null && nav.CollapsedRelPaths != null && nav.CollapsedRelPaths.Length > 0)
                        AnimatorBlendTreeColumnView.ApplyCollapsedRelativePaths(applyRoot, nav.CollapsedRelPaths);
                    AnimatorBlendTreeColumnView.Sync();
                }

                AnimatorGraphAccess.RepaintTool();
            }
            finally
            {
                _suppress = false;
            }
        }
    }
}
