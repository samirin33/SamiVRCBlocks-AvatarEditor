using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>ステート / パラメーターの色を選ぶ小さなドロップダウン。</summary>
    internal sealed class AnimatorColorPickerWindow : EditorWindow
    {
        private static readonly Color[] Palette =
        {
            new Color(0.95f, 0.33f, 0.33f), new Color(0.98f, 0.6f, 0.25f), new Color(0.98f, 0.86f, 0.3f),
            new Color(0.55f, 0.88f, 0.35f), new Color(0.3f, 0.82f, 0.62f), new Color(0.35f, 0.8f, 0.95f),
            new Color(0.35f, 0.55f, 0.98f), new Color(0.62f, 0.45f, 0.95f), new Color(0.92f, 0.45f, 0.82f),
            new Color(0.95f, 0.65f, 0.7f), new Color(0.65f, 0.5f, 0.35f), new Color(0.7f, 0.7f, 0.7f),
        };

        private const int Columns = 6;
        private const float Swatch = 22f;
        private const float Pad = 6f;
        private static readonly int Rows = Mathf.CeilToInt(Palette.Length / (float)Columns);

        private Action<Color?> _onPicked;
        private Color _custom = Color.white;
        private bool _hasCurrent;

        /// <summary>
        /// ステート / ステートマシン / BlendTree など、色を <see cref="AnimatorPersonalSettings"/> に持つオブジェクトの色を選ぶ。
        /// 先頭のオブジェクトの色を現在値として出し、選んだ色を全対象に適用する。
        /// </summary>
        public static void ShowForObjects(Vector2 screenPosition, IReadOnlyList<UnityEngine.Object> targets, Action onChanged)
        {
            if (targets == null || targets.Count == 0)
                return;
            Color? current = AnimatorPersonalSettings.TryGetObjectColor(targets[0], out var c) ? c : (Color?)null;
            Show(screenPosition, current, picked =>
            {
                AnimatorPersonalSettings.BeginUndoScope("Change Animator Color");
                foreach (var t in targets)
                    AnimatorPersonalSettings.SetObjectColor(t, picked);
                AnimatorPersonalSettings.EndUndoScope();
                onChanged?.Invoke();
            });
        }

        /// <param name="screenPosition">表示位置（スクリーン座標）。</param>
        public static void Show(Vector2 screenPosition, Color? current, Action<Color?> onPicked)
        {
            var w = CreateInstance<AnimatorColorPickerWindow>();
            w._onPicked = onPicked;
            w._hasCurrent = current.HasValue;
            w._custom = current ?? Color.white;
            var size = new Vector2(Pad * 2f + Columns * (Swatch + 2f), Pad * 2f + Rows * (Swatch + 2f) + 24f);
            w.ShowAsDropDown(new Rect(screenPosition, Vector2.one), size);
        }

        private void OnGUI()
        {
            var e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                Close();
                return;
            }

            for (var i = 0; i < Palette.Length; i++)
            {
                var r = new Rect(Pad + i % Columns * (Swatch + 2f), Pad + i / Columns * (Swatch + 2f), Swatch, Swatch);
                EditorGUI.DrawRect(r, Palette[i]);
                if (!r.Contains(e.mousePosition))
                    continue;
                DrawOutline(r, Color.white);
                if (e.type == EventType.MouseDown && e.button == 0)
                {
                    Pick(Palette[i]);
                    return;
                }
            }

            var y = Pad + Rows * (Swatch + 2f) + 2f;
            var clearRect = new Rect(Pad, y, 40f, 18f);
            var fieldRect = new Rect(clearRect.xMax + 4f, y, position.width - clearRect.xMax - 4f - Pad - 24f, 18f);
            var okRect = new Rect(fieldRect.xMax + 2f, y, 22f, 18f);
            using (new EditorGUI.DisabledScope(!_hasCurrent))
            {
                if (GUI.Button(clearRect, new GUIContent("なし", "色を解除"), EditorStyles.miniButton))
                {
                    Pick(null);
                    return;
                }
            }

            _custom = EditorGUI.ColorField(fieldRect, GUIContent.none, _custom, true, false, false);
            if (GUI.Button(okRect, EditorGUIUtility.TrIconContent("FilterSelectedOnly", "この色を設定"), EditorStyles.miniButton))
                Pick(_custom);

            if (e.type == EventType.MouseMove)
                Repaint();
        }

        private void OnEnable() => wantsMouseMove = true;

        private void Pick(Color? color)
        {
            var cb = _onPicked;
            _onPicked = null;
            Close();
            cb?.Invoke(color);
        }

        private static void DrawOutline(Rect r, Color c)
        {
            EditorGUI.DrawRect(new Rect(r.x - 1f, r.y - 1f, r.width + 2f, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x - 1f, r.yMax, r.width + 2f, 1f), c);
            EditorGUI.DrawRect(new Rect(r.x - 1f, r.y, 1f, r.height), c);
            EditorGUI.DrawRect(new Rect(r.xMax, r.y, 1f, r.height), c);
        }
    }
}
