using System.Collections.Generic;
using Samirin33.Editor;
using UnityEditor;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal static class AnimatorExtensionSettingsProvider
    {
        public const string SettingsPath = "Preferences/Samirin Editor Tools/Animator Extension";

        [SettingsProvider]
        public static SettingsProvider Create()
        {
            return new SettingsProvider(SettingsPath, SettingsScope.User)
            {
                label = "Animator Extension",
                keywords = new HashSet<string>(new[]
                {
                    "Animator", "Inspector", "Grid", "Snap", "Parameter", "Transition", "BlendTree", "Column",
                    "カラム", "グリッド", "スナップ", "パラメーター", "遷移", "従来", "拡張", "Play", "Focus", "フォーカス"
                }),
                guiHandler = OnGUI
            };
        }

        private static void OnGUI(string searchContext)
        {
            SamirinEditorStyleHelper.DrawWithBlueBackgroundForSettingsGui(() =>
            {
                EditorGUILayout.Space(4);
                SamirinUi.Message(
                    "Animator ウィンドウと、Animator 編集中の Inspector を拡張します。",
                    MessageType.Info);

                EditorGUI.BeginChangeCheck();
                EditorGUILayout.LabelField("ウィンドウ", EditorStyles.boldLabel);
                var windowExt = EditorGUILayout.ToggleLeft(
                    "Animator ウィンドウを拡張表示（オフで Unity 従来 UI）",
                    AnimatorExtensionSettings.WindowExtension);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("Play モード", EditorStyles.boldLabel);
                var focusOnPlay = EditorGUILayout.ToggleLeft(
                    "Play 開始時の表示復元で Animator ウィンドウへフォーカスする",
                    AnimatorExtensionSettings.FocusOnPlayMode);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("Inspector", EditorStyles.boldLabel);
                var inspector = EditorGUILayout.ToggleLeft("Inspector を AnimatorStateController 表示で上書き", AnimatorExtensionSettings.InspectorOverride);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("Parameters", EditorStyles.boldLabel);
                var tree = EditorGUILayout.ToggleLeft("Parameters 一覧をフォルダ階層（Param/Hoge）で表示", AnimatorExtensionSettings.ParameterTree);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("ノード", EditorStyles.boldLabel);
                var nodeInfo = EditorGUILayout.ToggleLeft("ステートに Clip 名・長さ・ループを表示", AnimatorExtensionSettings.NodeInfo);
                var uniform = EditorGUILayout.ToggleLeft("Entry / Exit / Any State をステートと同じ大きさにする", AnimatorExtensionSettings.UniformNodeSize);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("BlendTree", EditorStyles.boldLabel);
                var blendTreeColumns = EditorGUILayout.ToggleLeft("BlendTree をカラム状の表で編集（オフでノードグラフ表示）", AnimatorExtensionSettings.BlendTreeColumnView);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("グリッド", EditorStyles.boldLabel);
                var gridVisible = EditorGUILayout.ToggleLeft("グリッドを表示", AnimatorExtensionSettings.GridVisible);
                var gridSnap = EditorGUILayout.ToggleLeft("ノード移動時にグリッドへスナップ", AnimatorExtensionSettings.GridSnap);
                var gridX = EditorGUILayout.FloatField("グリッド幅 X", AnimatorExtensionSettings.GridX);
                var gridY = EditorGUILayout.FloatField("グリッド幅 Y", AnimatorExtensionSettings.GridY);
                var major = EditorGUILayout.IntSlider("太線の間隔（マス、0 でなし）", AnimatorExtensionSettings.GridMajorEvery, 0, 50);

                EditorGUILayout.Space(6);
                EditorGUILayout.LabelField("遷移", EditorStyles.boldLabel);
                var highlight = EditorGUILayout.ToggleLeft("選択ステートの遷移を強調・前面表示し、クリックを優先", AnimatorExtensionSettings.EdgeHighlight);
                var passThrough = EditorGUILayout.ToggleLeft("ステート上を通過する遷移を破線で表示", AnimatorExtensionSettings.EdgePassThrough);
                var editAnimation = EditorGUILayout.ToggleLeft("遷移の作成・ステートのドロップ確定・Play 中のステート進入時にアニメーションする", AnimatorExtensionSettings.EditAnimation);

                if (EditorGUI.EndChangeCheck())
                {
                    AnimatorExtensionSettings.WindowExtension = windowExt;
                    AnimatorExtensionSettings.FocusOnPlayMode = focusOnPlay;
                    AnimatorExtensionSettings.InspectorOverride = inspector;
                    AnimatorExtensionSettings.ParameterTree = tree;
                    AnimatorExtensionSettings.NodeInfo = nodeInfo;
                    AnimatorExtensionSettings.UniformNodeSize = uniform;
                    AnimatorExtensionSettings.BlendTreeColumnView = blendTreeColumns;
                    AnimatorBlendTreeColumnView.Sync();
                    AnimatorExtensionSettings.GridVisible = gridVisible;
                    AnimatorExtensionSettings.GridSnap = gridSnap;
                    AnimatorExtensionSettings.GridX = gridX;
                    AnimatorExtensionSettings.GridY = gridY;
                    AnimatorExtensionSettings.GridMajorEvery = major;
                    AnimatorExtensionSettings.EdgeHighlight = highlight;
                    AnimatorExtensionSettings.EdgePassThrough = passThrough;
                    AnimatorExtensionSettings.EditAnimation = editAnimation;
                    AnimatorGraphAccess.RepaintTool();
                }
            });
        }
    }
}
