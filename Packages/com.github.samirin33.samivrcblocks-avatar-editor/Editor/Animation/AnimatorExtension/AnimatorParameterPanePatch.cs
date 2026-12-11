using System;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウの Parameters 一覧を <see cref="AnimatorParameterTreeView"/> の階層表示へ差し替える。
    /// ツールバーのボタンで Unity 標準の一覧と切り替えられる。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorParameterPanePatch
    {
        private const float ToggleWidth = 26f;
        private const float ToolsWidth = 30f;

        private static readonly AnimatorParameterTreeView TreeView = new AnimatorParameterTreeView();
        private static GUIContent _treeOnContent;
        private static GUIContent _toolsContent;

        /// <summary>Parameters 一覧を拡張の階層表示にしているか。</summary>
        internal static bool UsingTree => AnimatorExtensionSettings.WindowExtension && AnimatorExtensionSettings.ParameterTree;

        static AnimatorParameterPanePatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            var type = AnimatorGraphAccess.ParameterViewType;
            if (type == null)
            {
                Debug.LogWarning("[SamiVRCBlocks] AnimatorExtension: ParameterControllerView が見つかりません");
                return;
            }

            try
            {
                var onGui = AccessTools.DeclaredMethod(type, "OnGUI", new[] { typeof(Rect) });
                var toolbar = AccessTools.DeclaredMethod(type, "OnToolbarGUI", Type.EmptyTypes);
                if (onGui != null)
                    harmony.Patch(onGui, prefix: new HarmonyMethod(AccessTools.Method(typeof(AnimatorParameterPanePatch), nameof(OnGUIPrefix))));
                if (toolbar != null)
                    harmony.Patch(toolbar, prefix: new HarmonyMethod(AccessTools.Method(typeof(AnimatorParameterPanePatch), nameof(OnToolbarGUIPrefix))));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorExtension: Parameters patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        private static bool OnGUIPrefix()
        {
            if (!UsingTree)
                return true;
            TreeView.OnGUI(AnimatorGraphAccess.ActiveController);
            return false;
        }

        private static bool OnToolbarGUIPrefix()
        {
            if (_treeOnContent == null)
            {
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(
                    "Packages/com.github.samirin33.samivrcblocks-avatar-editor/Editor/Image/SamiVRCBlocks_ColorLogo_AvatarEditor.png");
                _treeOnContent = new GUIContent(
                    tex != null ? tex : EditorGUIUtility.IconContent("d_Folder Icon").image,
                    "パラメーターをフォルダ階層で表示（オフで Unity 標準の一覧）");
            }
            _toolsContent ??= new GUIContent(EditorGUIUtility.IconContent("d_CustomTool").image, "Tools");

            // ツールバーは呼び出し元で FlexibleSpace の後に並ぶため、左端のボタンは絶対座標で描き、同じ幅を Space で確保して検索欄と重ならないようにする
            var height = EditorStyles.toolbarButton.fixedHeight > 0f ? EditorStyles.toolbarButton.fixedHeight : 20f;
            var toggleRect = new Rect(2f, 0f, ToggleWidth, height);
            var toolsRect = new Rect(toggleRect.xMax, 0f, ToolsWidth, height);
            GUILayout.Space(toolsRect.xMax - 6f);

            if (EditorGUI.DropdownButton(toolsRect, _toolsContent, FocusType.Passive, EditorStyles.toolbarDropDown))
                ShowToolsMenu(toolsRect);

            using (new EditorGUI.DisabledScope(!AnimatorExtensionSettings.WindowExtension))
            {
                var enabled = UsingTree;
                var next = GUI.Toggle(toggleRect, enabled, _treeOnContent, EditorStyles.toolbarButton);
                if (AnimatorExtensionSettings.WindowExtension && next != AnimatorExtensionSettings.ParameterTree)
                {
                    AnimatorExtensionSettings.ParameterTree = next;
                    AnimatorGraphAccess.RepaintTool();
                    GUIUtility.ExitGUI();
                }

                if (!enabled)
                    return true;
                TreeView.OnToolbarGUI(AnimatorGraphAccess.ActiveController);
                return false;
            }
        }

        private static void ShowToolsMenu(Rect rect)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("VRChat Avatar Param Setter"), false, Samirin33.AvatarEditor.Animation.Editor.VRCAvatarParamSetterEditor.Open);
            menu.AddItem(new GUIContent("VRChat FaceTracking Param Setter"), false, Samirin33.AvatarEditor.Animation.Editor.VRCFaceTrackingParamSetterEditor.Open);
            menu.AddSeparator("");

            var canEdit = AnimatorGraphAccess.ActiveController != null && !AnimatorGraphAccess.LiveLink;
            // 階層並び替えは Unity 従来の平坦一覧向け。拡張ツリー表示中は出さない
            if (!UsingTree)
            {
                var controller = AnimatorGraphAccess.ActiveController;
                AnimatorParameterTreeView.AddItem(menu, "階層順にパラメーターを並び替え", canEdit,
                    () => AnimatorParameterTreeView.ReorderControllerParametersByHierarchy(controller));
            }
            else
            {
                var unused = TreeView.CountUnusedParameters();
                AnimatorParameterTreeView.AddItem(menu, unused > 0 ? $"未使用パラメーターを削除 ({unused})" : "未使用パラメーターを削除",
                    unused > 0 && canEdit, TreeView.DeleteUnusedParameters);
            }

            menu.DropDown(rect);
        }
    }
}
