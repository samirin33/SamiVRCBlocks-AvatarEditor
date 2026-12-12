using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Usage = Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterUsageFinder.Usage;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>パラメーターが AnimatorController 内のどこで使われているかを一覧し、クリックでその場所へ移動する。</summary>
    internal sealed class AnimatorParameterUsageWindow : EditorWindow
    {
        private AnimatorController _controller;
        private string _parameterName = "";
        private readonly List<Usage> _usages = new List<Usage>();
        private Vector2 _scroll;

        public static void Open(AnimatorController controller, string parameterName)
        {
            var window = GetWindow<AnimatorParameterUsageWindow>(true, "パラメーターの使用箇所");
            window.minSize = new Vector2(380f, 180f);
            window.wantsMouseMove = true;
            window.Search(controller, parameterName);
            window.Show();
            window.Focus();
        }

        private void Search(AnimatorController controller, string parameterName)
        {
            _controller = controller;
            _parameterName = parameterName ?? "";
            _usages.Clear();
            if (controller != null && _parameterName.Length > 0)
                _usages.AddRange(AnimatorParameterUsageFinder.FindUsages(controller, _parameterName));
            titleContent = new GUIContent(_parameterName.Length == 0 ? "パラメーターの使用箇所" : $"使用箇所: {_parameterName}");
            Repaint();
        }

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                AnimatorUsageListGUI.ControllerLabel(_controller);
                if (!string.IsNullOrEmpty(_parameterName))
                    GUILayout.Label(_parameterName, EditorStyles.boldLabel, GUILayout.ExpandWidth(false));
                if (AnimatorUsageListGUI.CountAndRefreshButton(_usages.Count))
                    Search(AnimatorGraphAccess.ActiveController ?? _controller, _parameterName);
            }

            if (string.IsNullOrEmpty(_parameterName))
            {
                AnimatorUsageListGUI.EmptyMessage("パラメーターが指定されていません。");
                return;
            }

            if (_usages.Count == 0)
            {
                AnimatorUsageListGUI.EmptyMessage("使用箇所は見つかりませんでした。");
                return;
            }

            AnimatorUsageListGUI.DrawList(this, ref _scroll, _controller, _usages, usage =>
            {
                var pathParts = usage.Hierarchy.Skip(1).Select(sm => sm.name).ToList();
                if (usage.State != null)
                    pathParts.Add(usage.State.name);
                var path = pathParts.Count > 0 ? string.Join(" / ", pathParts) : "(ルート)";
                var tip = string.IsNullOrEmpty(usage.Detail) ? usage.Kind : $"{usage.Kind}: {usage.Detail}";
                return new GUIContent($"{usage.LayerName}  ›  {path}  —  {tip}", tip);
            });
        }
    }

    /// <summary>使用箇所ウィンドウ（パラメーター / Clip）共通の一覧描画と、クリックした使用箇所への移動。</summary>
    internal static class AnimatorUsageListGUI
    {
        private static readonly Vector2 ToolbarIconSize = new Vector2(16f, 16f);

        public static void ControllerLabel(AnimatorController controller)
        {
            // AssetPreview / ObjectContent のアイコンは 256px のため、SetIconSize しないとツールバーが潰れて一覧に重なる
            var content = controller != null
                ? EditorGUIUtility.ObjectContent(controller, typeof(AnimatorController))
                : new GUIContent("（コントローラーなし）");
            var prev = EditorGUIUtility.GetIconSize();
            EditorGUIUtility.SetIconSize(ToolbarIconSize);
            GUILayout.Label(content, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            EditorGUIUtility.SetIconSize(prev);
        }

        /// <summary>ツールバー右端の件数と再検索ボタン。押されたら true。</summary>
        public static bool CountAndRefreshButton(int count)
        {
            GUILayout.FlexibleSpace();
            GUILayout.Label($"{count} 件", EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
            return GUILayout.Button(AnimatorUi.Icon(SamirinUi.Icons.Refresh, "再検索"), EditorStyles.toolbarButton, GUILayout.Width(26f));
        }

        public static void EmptyMessage(string text) =>
            EditorGUILayout.LabelField(text, EditorStyles.centeredGreyMiniLabel, GUILayout.ExpandHeight(true));

        /// <param name="makeLabel">行の表示内容。null を返した項目は描かない。</param>
        public static void DrawList(EditorWindow window, ref Vector2 scroll, AnimatorController controller, List<Usage> usages, Func<Usage, GUIContent> makeLabel)
        {
            // 行テキストの希望幅で横スクロールが生えないよう、縦スクロールのみ
            scroll = EditorGUILayout.BeginScrollView(scroll, false, false);
            var prev = EditorGUIUtility.GetIconSize();
            EditorGUIUtility.SetIconSize(ToolbarIconSize);
            foreach (var usage in usages)
            {
                var label = makeLabel(usage);
                if (label != null && Row(label))
                    Navigate(controller, usage);
            }

            EditorGUIUtility.SetIconSize(prev);
            EditorGUILayout.EndScrollView();
            if (Event.current.type == EventType.MouseMove)
                window.Repaint();
        }

        private static bool Row(GUIContent label)
        {
            var e = Event.current;
            // GetRect(content) だと長い文字列の希望幅で一覧全体が横に伸びるため、高さだけ確保する
            var rect = GUILayoutUtility.GetRect(0f, EditorGUIUtility.singleLineHeight + 2f, GUILayout.ExpandWidth(true));
            if (e.type == EventType.Repaint && rect.Contains(e.mousePosition))
                EditorGUI.DrawRect(rect, new Color(0.35f, 0.65f, 1f, 0.15f));
            GUI.Label(new Rect(rect.x + 4f, rect.y + 1f, rect.width - 8f, rect.height - 2f), label);
            if (e.type != EventType.MouseDown || e.button != 0 || !rect.Contains(e.mousePosition))
                return false;
            e.Use();
            return true;
        }

        private static void Navigate(AnimatorController controller, Usage usage, bool retried = false)
        {
            if (AnimatorGraphAccess.ActiveController != controller)
            {
                // Animator ウィンドウがロックされていると切り替わらないため、再試行は 1 回だけ
                if (retried || controller == null)
                    return;
                Selection.activeObject = controller;
                EditorApplication.delayCall += () => Navigate(controller, usage, true);
                return;
            }

            AnimatorGraphAccess.TryNavigateTo(usage.LayerIndex, usage.Hierarchy, usage.Position + new Vector2(100f, 20f));
            var select = usage.SelectObject;
            EditorApplication.delayCall += () =>
            {
                if (select != null)
                    Selection.activeObject = select;
            };
        }
    }
}
