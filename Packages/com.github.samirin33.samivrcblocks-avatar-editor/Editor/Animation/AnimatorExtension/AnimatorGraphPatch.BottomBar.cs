using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.ShortcutManagement;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>下部バー（拡張 / 従来切替・アセットパス・グリッド設定）と複数選択時のショートカットヘルプ。</summary>
    internal static partial class AnimatorGraphPatch
    {
        private static GUIContent _windowExtOn;
        private static GUIContent _windowExtOff;
        private static GUIStyle _pathLabelStyle;
        private static GUIStyle _helpStyle;

        private static Color BottomBarBg =>
            EditorGUIUtility.isProSkin ? new Color(0.157f, 0.157f, 0.157f, 1f) : new Color(0.65f, 0.65f, 0.65f, 1f);

        private static void DoGraphBottomBarPostfix(Rect nameRect)
        {
            const float h = 16f;
            const float toggleW = 24f;
            const float pad = 4f;
            var y = nameRect.y + (nameRect.height - h) * 0.5f;
            var toggleRect = new Rect(nameRect.xMax - pad - toggleW, y, toggleW, h);

            var extended = AnimatorExtensionSettings.WindowExtension;
            var isBlendTree = AnimatorGraphAccess.CurrentBlendTreeRoot != null;
            var leftW = extended ? AnimatorCreationDefaultsFooter.PreferredWidth : 0f;
            // 右端トグルの左に並ぶ操作群の幅（トグル自体は含まない）
            var rightControlsW = !extended
                ? 0f
                : isBlendTree
                    ? 24f + 2f + 20f
                    : 24f + 2f + 12f + 2f + 38f + 2f + 12f + 2f + 38f + 2f + 24f + 2f + 20f;
            var rightBlockW = toggleW + pad + rightControlsW;

            // Unity が描いたアセットパスを消してから、中央に収まる分だけ描き直す
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(nameRect, BottomBarBg);
                var pathLeft = nameRect.x + (extended ? leftW : pad);
                var pathRight = nameRect.xMax - rightBlockW - pad;
                if (pathRight > pathLeft + 20f)
                    DrawAssetPath(new Rect(pathLeft, nameRect.y, pathRight - pathLeft, nameRect.height));
            }

            if (extended)
            {
                AnimatorCreationDefaultsFooter.Draw(nameRect);

                if (isBlendTree)
                    AnimatorBlendTreeColumnView.DrawBottomBarControls(nameRect, toggleRect.x - 2f);
                else if (AnimatorGraphAccess.ActiveStateMachine != null)
                {
                    DrawShortcutHelp(nameRect);
                    DrawGridControls(nameRect, toggleRect.x - 2f);
                }
            }

            _windowExtOn ??= AnimatorUi.ExtendedModeIcon("拡張表示（グラフ・Parameters・BlendTree・下部バー）");
            _windowExtOff ??= AnimatorUi.LegacyModeIcon("従来表示（Unity 標準の Animator）");
            EditorGUI.BeginChangeCheck();
            var next = GUI.Toggle(toggleRect, extended, extended ? _windowExtOn : _windowExtOff, EditorStyles.miniButton);
            if (EditorGUI.EndChangeCheck())
            {
                AnimatorExtensionSettings.WindowExtension = next;
                AnimatorBlendTreeColumnView.Sync();
                AnimatorGraphAccess.RepaintTool();
            }
        }

        private static void DrawAssetPath(Rect rect)
        {
            var controller = AnimatorGraphAccess.ActiveController;
            if (controller == null)
                return;
            var path = AssetDatabase.GetAssetPath(controller);
            if (string.IsNullOrEmpty(path))
                return;
            if (path.StartsWith("Assets/", StringComparison.Ordinal))
                path = path.Substring("Assets/".Length);
            _pathLabelStyle ??= new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip
            };
            GUI.Label(rect, path, _pathLabelStyle);
        }

        private static void DrawGridControls(Rect nameRect, float rightEdge)
        {
            const float h = 16f;
            var y = nameRect.y + (nameRect.height - h) * 0.5f;
            var x = rightEdge;

            Rect Take(float w)
            {
                x -= w;
                var r = new Rect(x, y, w, h);
                x -= 2f;
                return r;
            }

            var menuRect = Take(20f);
            var snapRect = Take(24f);
            var yFieldRect = Take(38f);
            var yLabelRect = Take(12f);
            var xFieldRect = Take(38f);
            var xLabelRect = Take(12f);
            var gridRect = Take(24f);

            EditorGUI.BeginChangeCheck();
            var visible = GUI.Toggle(gridRect, AnimatorExtensionSettings.GridVisible, AnimatorUi.Icon("d_Grid.Default", "グリッドを表示"), EditorStyles.miniButton);
            GUI.Label(xLabelRect, "X", EditorStyles.miniLabel);
            var gx = EditorGUI.DelayedFloatField(xFieldRect, AnimatorExtensionSettings.GridX, EditorStyles.miniTextField);
            GUI.Label(yLabelRect, "Y", EditorStyles.miniLabel);
            var gy = EditorGUI.DelayedFloatField(yFieldRect, AnimatorExtensionSettings.GridY, EditorStyles.miniTextField);
            var snap = GUI.Toggle(snapRect, AnimatorExtensionSettings.GridSnap, AnimatorUi.Icon("d_RectTool", "グリッドにスナップ"), EditorStyles.miniButton);
            if (EditorGUI.EndChangeCheck())
            {
                AnimatorExtensionSettings.GridVisible = visible;
                AnimatorExtensionSettings.GridX = gx;
                AnimatorExtensionSettings.GridY = gy;
                AnimatorExtensionSettings.GridSnap = snap;
                AnimatorGraphAccess.RepaintTool();
            }

            if (EditorGUI.DropdownButton(menuRect, EditorGUIUtility.IconContent("_Popup"), FocusType.Passive, EditorStyles.label))
                ShowDisplayMenu(menuRect);
        }

        private static void DrawShortcutHelp(Rect nameRect)
        {
            if (OrderedSelection.Count < 2 || Event.current.type != EventType.Repaint)
                return;
            // BlendTree 表示中はステートマシンのグラフが描かれず OrderedSelection が更新されないため、現在の選択でも確かめる
            if (Selection.objects.Count(o => o is AnimatorState || o is AnimatorStateMachine) < 2)
                return;
            _helpStyle ??= new GUIStyle(EditorStyles.miniLabel) { richText = true, normal = { textColor = new Color(0.9f, 0.9f, 0.9f, 1f) } };
            var diverge = ShortcutManager.instance.GetShortcutBinding(AnimatorBinding.ShortcutIds.NewTransitionDivergeFromFirst).ToString();
            var converge = ShortcutManager.instance.GetShortcutBinding(AnimatorBinding.ShortcutIds.NewTransitionConvergeToLast).ToString();
            var lines = new[]
            {
                (FirstSelectedColor, $"<b>{(string.IsNullOrEmpty(diverge) ? "未割当" : diverge)}</b>  拡散：最初（黄）→ 他すべて"),
                (LastSelectedColor, $"<b>{(string.IsNullOrEmpty(converge) ? "未割当" : converge)}</b>  収束：他すべて → 最後（緑）"),
            };
            const float lineH = 16f;
            var w = 0f;
            foreach (var (_, text) in lines)
            {
                TempContent.text = text;
                w = Mathf.Max(w, _helpStyle.CalcSize(TempContent).x);
            }

            var box = new Rect(nameRect.xMax - w - 34f, nameRect.y - lines.Length * lineH - 14f, w + 26f, lines.Length * lineH + 8f);
            EditorGUI.DrawRect(box, new Color(0.1f, 0.1f, 0.1f, 0.82f));
            for (var i = 0; i < lines.Length; i++)
            {
                var row = new Rect(box.x + 6f, box.y + 4f + i * lineH, box.width - 8f, lineH);
                EditorGUI.DrawRect(new Rect(row.x, row.y + 4f, 8f, 8f), lines[i].Item1);
                DrawStyledText(_helpStyle, new Rect(row.x + 14f, row.y, row.width - 14f, row.height), lines[i].Item2);
            }
        }

        private static void ShowDisplayMenu(Rect anchor)
        {
            var menu = new GenericMenu();
            void Toggle(string label, bool on, Action<bool> set)
            {
                menu.AddItem(new GUIContent(label), on, () =>
                {
                    set(!on);
                    AnimatorGraphAccess.RepaintTool();
                });
            }

            Toggle("ステートに Clip 情報を表示", AnimatorExtensionSettings.NodeInfo, v => AnimatorExtensionSettings.NodeInfo = v);
            Toggle("ノードの大きさをグリッド 4 マス分に揃える", AnimatorExtensionSettings.UniformNodeSize, v => AnimatorExtensionSettings.UniformNodeSize = v);
            Toggle("選択ステートの遷移を強調・前面表示", AnimatorExtensionSettings.EdgeHighlight, v => AnimatorExtensionSettings.EdgeHighlight = v);
            Toggle("ステート上を通過する遷移を破線で表示", AnimatorExtensionSettings.EdgePassThrough, v => AnimatorExtensionSettings.EdgePassThrough = v);
            Toggle("遷移の作成・ステートのドロップ確定時にアニメーション", AnimatorExtensionSettings.EditAnimation, v => AnimatorExtensionSettings.EditAnimation = v);
            Toggle("Play 開始時に Animator へフォーカス", AnimatorExtensionSettings.FocusOnPlayMode, v => AnimatorExtensionSettings.FocusOnPlayMode = v);
            menu.AddSeparator("");
            foreach (var every in new[] { 0, 5, 10 })
            {
                var e = every;
                menu.AddItem(new GUIContent($"太線の間隔/{(e == 0 ? "なし" : e + " マスごと")}"), AnimatorExtensionSettings.GridMajorEvery == e, () =>
                {
                    AnimatorExtensionSettings.GridMajorEvery = e;
                    AnimatorGraphAccess.RepaintTool();
                });
            }

            menu.AddSeparator("");
            menu.AddItem(new GUIContent("設定を開く..."), false, () => SettingsService.OpenUserPreferences(AnimatorExtensionSettingsProvider.SettingsPath));
            menu.DropDown(anchor);
        }
    }
}
