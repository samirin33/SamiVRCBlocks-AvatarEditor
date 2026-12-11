using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Samirin33.AvatarEditor.Animation.Editor;
using Samirin33.AvatarEditor.Patching.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// グラフ上の矢印（Make Transition / ショートカットのドラッグ）で作られた遷移へ、
    /// <see cref="AnimatorDefaultSetting"/> の既定値を確実に適用する。
    /// サブステートマシン経由のメニュー選択で作られる遷移は従来どおり ObjectChangeEvents 側で扱う。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorTransitionDefaultsPatch
    {
        static AnimatorTransitionDefaultsPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static HarmonyMethod Hook(string name) => new HarmonyMethod(AccessTools.Method(typeof(AnimatorTransitionDefaultsPatch), name));

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            PatchConnect(harmony, AnimatorGraphAccess.StateNodeType);
            PatchConnect(harmony, AnimatorGraphAccess.AnyStateNodeType);
            try
            {
                if (AnimatorGraphAccess.EntryNodeType != null && AccessTools.DeclaredMethod(AnimatorGraphAccess.EntryNodeType, "Connect") is { } m)
                    harmony.Patch(m, postfix: Hook(nameof(EntryConnectPostfix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: EntryNode.Connect patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static void PatchConnect(HarmonyLib.Harmony harmony, Type nodeType)
        {
            if (nodeType == null)
                return;
            try
            {
                var m = AccessTools.DeclaredMethod(nodeType, "Connect");
                if (m == null)
                {
                    Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: {nodeType.Name}.Connect が見つかりません");
                    return;
                }

                harmony.Patch(m, prefix: Hook(nameof(ConnectPrefix)), postfix: Hook(nameof(ConnectPostfix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: {nodeType.Name}.Connect patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static AnimatorStateTransition[] GetSourceTransitions(UnityEditor.Graphs.Node node)
        {
            if (AnimatorGraphAccess.IsStateNode(node))
                return AnimatorGraphAccess.GetState(node)?.transitions;
            if (AnimatorGraphAccess.IsAnyStateNode(node))
                return AnimatorGraphAccess.RootStateMachine?.anyStateTransitions;
            return null;
        }

        private static void ConnectPrefix(UnityEditor.Graphs.Node __instance, out HashSet<int> __state)
        {
            var transitions = GetSourceTransitions(__instance);
            __state = transitions != null ? new HashSet<int>(transitions.Where(t => t != null).Select(t => t.GetInstanceID())) : null;
        }

        private static void ConnectPostfix(UnityEditor.Graphs.Node __instance, UnityEditor.Graphs.Node toNode, HashSet<int> __state)
        {
            FocusDestinationAfterShortcut(toNode);
            if (__state == null || !AnimatorDefaultSetting.Enabled)
                return;
            var transitions = GetSourceTransitions(__instance);
            if (transitions == null)
                return;
            foreach (var t in transitions)
            {
                if (t != null && !__state.Contains(t.GetInstanceID()))
                    AnimatorDefaultSetting.ApplyDefaultsToTransitionFromScript(t);
            }
        }

        private static void EntryConnectPostfix(UnityEditor.Graphs.Node toNode) => FocusDestinationAfterShortcut(toNode);

        /// <summary>ショートカットで始めた単一遷移の確定後は、続けて遷移を張れるよう遷移先ステートを選択する。</summary>
        private static void FocusDestinationAfterShortcut(UnityEditor.Graphs.Node toNode)
        {
            if (!AnimatorGraphAccess.ShortcutDragPending)
                return;
            AnimatorGraphAccess.ShortcutDragPending = false;
            Object target = AnimatorGraphAccess.GetState(toNode);
            if (target == null)
                return;
            // EndSlotDragging が Connect の後で遷移元を選択し直すため、確定処理が終わってから切り替える
            EditorApplication.delayCall += () =>
            {
                if (target == null)
                    return;
                Selection.activeObject = target;
                AnimatorGraphAccess.RepaintTool();
            };
        }
    }
}
