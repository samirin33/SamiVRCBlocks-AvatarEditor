using System;
using System.Reflection;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウのレイヤー一覧に、複数選択・コピー／ペーストを追加する。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorLayerCopyPastePatch
    {
        private static MethodInfo _deleteLayerMethod;
        private static readonly Color MultiSelectFill = new Color(0.24f, 0.48f, 0.90f, 0.28f);

        static AnimatorLayerCopyPastePatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            var layerViewType = AnimatorGraphAccess.LayerControllerViewType;
            if (layerViewType == null)
            {
                Debug.LogWarning("[SamiVRCBlocks] AnimatorExtension: LayerControllerView が見つかりません");
                return;
            }

            static HarmonyMethod Hook(string name) => new HarmonyMethod(AccessTools.Method(typeof(AnimatorLayerCopyPastePatch), name));

            try
            {
                _deleteLayerMethod = AccessTools.DeclaredMethod(layerViewType, "DeleteLayer", Type.EmptyTypes);

                if (AccessTools.DeclaredMethod(layerViewType, "OnDrawLayer", new[] { typeof(Rect), typeof(int), typeof(bool), typeof(bool) }) is { } onDraw)
                    harmony.Patch(onDraw, prefix: Hook(nameof(OnDrawLayerPrefix)));

                var onSelect = AccessTools.DeclaredMethod(layerViewType, "OnSelectLayer",
                                   new[] { AccessTools.TypeByName("UnityEditorInternal.ReorderableList") ?? typeof(object) })
                               ?? AccessTools.DeclaredMethod(layerViewType, "OnSelectLayer");
                if (onSelect != null)
                    harmony.Patch(onSelect, postfix: Hook(nameof(OnSelectLayerPostfix)));

                if (AccessTools.DeclaredMethod(layerViewType, "KeyboardHandling", Type.EmptyTypes) is { } keyboard)
                    harmony.Patch(keyboard, prefix: Hook(nameof(KeyboardHandlingPrefix)));
            }
            catch (Exception ex)
            {
                Debug.LogWarning(
                    $"[SamiVRCBlocks] AnimatorExtension: Layer copy/paste patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static void OnDrawLayerPrefix(object __instance, Rect rect, int index)
        {
            AnimatorLayerClipboard.EnsureSelectionSynced(__instance);

            var e = Event.current;
            if (e == null)
                return;

            // Unity が塗るのは主選択だけなので、それ以外の選択行を塗る
            if (e.type == EventType.Repaint && AnimatorLayerClipboard.IsSelected(__instance, index))
            {
                var list = AnimatorLayerClipboard.GetLayerList(__instance);
                if (list == null || list.index != index)
                    EditorGUI.DrawRect(rect, MultiSelectFill);
            }

            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition) && (e.control || e.command || e.shift))
            {
                if (e.control || e.command)
                    AnimatorLayerClipboard.ToggleSelect(__instance, index);
                else
                    AnimatorLayerClipboard.SelectRange(__instance, index);
                FocusLayer(__instance, index);
                e.Use();
                return;
            }

            if (e.type == EventType.MouseUp && e.button == 1 && rect.Contains(e.mousePosition))
            {
                e.Use();
                if (!AnimatorLayerClipboard.IsSelected(__instance, index))
                    AnimatorLayerClipboard.SelectOnly(__instance, index);
                FocusLayer(__instance, index);
                ShowLayerContextMenu(__instance, index);
            }
        }

        private static void OnSelectLayerPostfix(object __instance)
        {
            var e = Event.current;
            // Ctrl/Shift は OnDrawLayer 側で処理済み。通常クリック時だけ単一選択に戻す
            if (e != null && (e.control || e.command || e.shift))
                return;

            var list = AnimatorLayerClipboard.GetLayerList(__instance);
            if (list == null || list.index < 0)
                return;
            AnimatorLayerClipboard.SelectOnly(__instance, list.index);
        }

        private static void FocusLayer(object layerControllerView, int index)
        {
            var list = AnimatorLayerClipboard.GetLayerList(layerControllerView);
            if (list != null && index >= 0 && index < list.count)
                list.index = index;
            AnimatorLayerClipboard.SetSelectedLayerIndex(layerControllerView, index);
            AnimatorGraphAccess.RepaintTool();
        }

        private static void ShowLayerContextMenu(object layerControllerView, int layerIndex)
        {
            var menu = new GenericMenu();
            void AddItem(string label, bool enabled, GenericMenu.MenuFunction action)
            {
                if (enabled)
                    menu.AddItem(new GUIContent(label), false, action);
                else
                    menu.AddDisabledItem(new GUIContent(label));
            }

            var liveLink = AnimatorGraphAccess.LiveLink;
            var selectedCount = Mathf.Max(1, AnimatorLayerClipboard.GetSelectedIndices(layerControllerView).Count);

            AddItem(selectedCount > 1 ? $"レイヤーをコピー（{selectedCount}）" : "レイヤーをコピー", !liveLink,
                () => AnimatorLayerClipboard.TryCopy(layerControllerView, layerIndex));

            var canPaste = !liveLink && AnimatorLayerClipboard.HasData;
            var summary = canPaste ? AnimatorLayerClipboard.CopiedSummary : null;
            AddItem(string.IsNullOrEmpty(summary) ? "レイヤーをペースト" : $"レイヤーをペースト（{summary}）", canPaste,
                () => AnimatorLayerClipboard.TryPaste(layerControllerView));

            menu.AddSeparator("");
            AddItem("Delete", !liveLink && _deleteLayerMethod != null && selectedCount == 1,
                () => _deleteLayerMethod.Invoke(layerControllerView, null));

            menu.ShowAsContext();
        }

        private static void KeyboardHandlingPrefix(object __instance)
        {
            var list = AnimatorLayerClipboard.GetLayerList(__instance);
            if (list == null || !list.HasKeyboardControl() || AnimatorGraphAccess.LiveLink)
                return;

            AnimatorLayerClipboard.EnsureSelectionSynced(__instance);

            var e = Event.current;
            if (e == null || e.type != EventType.KeyDown || !e.control || e.alt || e.shift)
                return;

            switch (e.keyCode)
            {
                case KeyCode.C:
                    if (AnimatorLayerClipboard.TryCopy(__instance))
                        e.Use();
                    break;
                case KeyCode.V:
                    if (AnimatorLayerClipboard.HasData && AnimatorLayerClipboard.TryPaste(__instance))
                        e.Use();
                    break;
                case KeyCode.A:
                    if (list.count > 0)
                    {
                        AnimatorLayerClipboard.SelectOnly(__instance, 0);
                        AnimatorLayerClipboard.SelectRange(__instance, list.count - 1);
                        FocusLayer(__instance, list.index >= 0 ? list.index : 0);
                        e.Use();
                    }
                    break;
            }
        }
    }
}
