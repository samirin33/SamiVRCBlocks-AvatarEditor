#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>イージング表の共有描画（ポップアップ / ドック可能ウィンドウ）。</summary>
    internal sealed class ExCurvePaletteUI
    {
        private const float FamilyCol = 52f;
        private const float HeaderRow = 20f;
        private const float CurveW = 56f;
        private const float LinearW = 28f;
        private const float CellPad = 4f;
        private const float CellW = CurveW + LinearW + CellPad * 3f;
        private const float CellH = 78f;

        private static readonly Color CellBackground = new Color(0.16f, 0.16f, 0.16f, 1f);
        private static readonly Color PreviewBackground = new Color(0.1f, 0.1f, 0.1f, 1f);
        private static readonly Color HoverOverlay = new Color(1f, 1f, 1f, 0.08f);
        private static readonly Color PressOverlay = new Color(1f, 1f, 1f, 0.2f);
        private static readonly Color FlashSuccess = new Color(0.35f, 0.95f, 0.55f, 1f);
        private static readonly Color FlashFail = new Color(1f, 0.45f, 0.35f, 1f);

        private const float FlashDuration = 0.28f;
        private const float PressInset = 2f;

        private Vector2 _scroll;
        private double _animOrigin;
        private string _status = "セルをクリックして選択キーのハンドルに適用";
        private Action _onApplied;
        private Action _onOpenDockable;
        private int _pressedKey = -1;
        private int _flashKey = -1;
        private double _flashStart;
        private bool _flashOk;

        public float PreferredWidth => FamilyCol + ExEasing.Variants.Length * CellW + 28f;
        public float PreferredHeight => HeaderRow + ExEasing.Families.Length * CellH + 88f;

        /// <summary>onOpenDockable を渡したときだけ「ドックウィンドウで開く」ボタンを出す。</summary>
        public void Configure(Action onApplied, Action onOpenDockable)
        {
            _onApplied = onApplied;
            _onOpenDockable = onOpenDockable;
        }

        public void ResetAnimClock()
        {
            _animOrigin = EditorApplication.timeSinceStartup;
        }

        /// <summary>PopupWindowContent 用（指定 Rect 内に描画）。</summary>
        public void Draw(Rect rect)
        {
            GUILayout.BeginArea(rect);
            Draw();
            GUILayout.EndArea();
        }

        /// <summary>ドック可能 EditorWindow 用（通常の GUILayout）。</summary>
        public void Draw()
        {
            if (_flashKey >= 0 && EditorApplication.timeSinceStartup - _flashStart >= FlashDuration)
                _flashKey = -1;

            EditorGUILayout.LabelField("EX Curve Palette", EditorStyles.boldLabel);
            EditorGUILayout.LabelField(_status, EditorStyles.wordWrappedMiniLabel);

            if (_onOpenDockable != null)
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("ドックウィンドウで開く", EditorStyles.miniButton, GUILayout.Width(140f)))
                    _onOpenDockable();
                EditorGUILayout.EndHorizontal();
            }

            float phase = (float)((EditorApplication.timeSinceStartup - _animOrigin) % 1.6);
            float previewT = phase < 1.2f ? phase / 1.2f : 0f;

            _scroll = EditorGUILayout.BeginScrollView(_scroll);

            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(FamilyCol);
            for (int v = 0; v < ExEasing.Variants.Length; v++)
                GUILayout.Label(ExEasing.VariantLabel(ExEasing.Variants[v]), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(CellW));
            EditorGUILayout.EndHorizontal();

            for (int f = 0; f < ExEasing.Families.Length; f++)
            {
                var family = ExEasing.Families[f];
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label(ExEasing.FamilyLabel(family), EditorStyles.miniBoldLabel, GUILayout.Width(FamilyCol), GUILayout.Height(CellH));

                if (!ExEasing.HasVariants(family))
                {
                    DrawCell(family, ExEaseVariant.In, previewT);
                    GUILayout.Space(CellW * (ExEasing.Variants.Length - 1));
                }
                else
                {
                    for (int v = 0; v < ExEasing.Variants.Length; v++)
                        DrawCell(family, ExEasing.Variants[v], previewT);
                }

                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawCell(ExEaseFamily family, ExEaseVariant variant, float previewT)
        {
            var cellRect = GUILayoutUtility.GetRect(CellW, CellH, GUILayout.Width(CellW), GUILayout.Height(CellH));
            int key = CellKey(family, variant);
            var e = Event.current;
            bool hover = cellRect.Contains(e.mousePosition);

            // GUI.Button がイベントを消費する前に押下状態を記録する
            if (e.type == EventType.MouseDown && e.button == 0 && hover)
                _pressedKey = key;
            else if ((e.type == EventType.MouseUp && e.button == 0) || e.type == EventType.MouseLeaveWindow)
                _pressedKey = -1;

            bool pressed = _pressedKey == key && hover;
            EditorGUI.DrawRect(cellRect, CellBackground);
            if (e.type == EventType.Repaint)
            {
                if (pressed)
                    EditorGUI.DrawRect(cellRect, PressOverlay);
                else if (hover)
                    EditorGUI.DrawRect(cellRect, HoverOverlay);
            }

            // セル全体をクリックで適用（透明ボタンで ScrollView / Popup でも安定して取る）
            EditorGUIUtility.AddCursorRect(cellRect, MouseCursor.Link);
            if (GUI.Button(cellRect, GUIContent.none, GUIStyle.none))
            {
                bool ok = ExCurveApplyUtility.ApplyToSelectedKeys(family, variant, out var message);
                _status = ok ? message : (message ?? "適用に失敗しました");
                TriggerFlash(key, ok);
                if (ok)
                {
                    ResetAnimClock();
                    _onApplied?.Invoke();
                }

                _pressedKey = -1;
                GUI.changed = true;
            }

            GetCurveRange(family, variant, out float yMin, out float yMax);

            float inset = pressed ? PressInset : 0f;
            var curveRect = new Rect(
                cellRect.x + CellPad + inset,
                cellRect.y + CellPad + inset,
                CurveW - inset,
                cellRect.height - CellPad * 2f - inset * 2f);
            var linearRect = new Rect(
                curveRect.xMax + CellPad,
                cellRect.y + CellPad + inset,
                LinearW - inset,
                cellRect.height - CellPad * 2f - inset * 2f);

            DrawCurvePreview(curveRect, family, variant, yMin, yMax);
            DrawCurveBall(curveRect, family, variant, previewT, yMin, yMax);
            DrawLinearPreview(linearRect, family, variant, previewT, yMin, yMax);

            if (e.type == EventType.Repaint)
                DrawFlashOverlay(cellRect, key);
        }

        private static int CellKey(ExEaseFamily family, ExEaseVariant variant) =>
            ((int)family << 8) | (int)variant;

        private void TriggerFlash(int key, bool ok)
        {
            _flashKey = key;
            _flashStart = EditorApplication.timeSinceStartup;
            _flashOk = ok;
        }

        private void DrawFlashOverlay(Rect rect, int key)
        {
            if (_flashKey != key)
                return;

            float t = (float)((EditorApplication.timeSinceStartup - _flashStart) / FlashDuration);
            if (t >= 1f)
            {
                _flashKey = -1;
                return;
            }

            float alpha = 1f - t;
            // 冒頭だけ強く出して減衰（押下直後の反応をはっきり見せる）
            alpha *= alpha;
            var color = _flashOk ? FlashSuccess : FlashFail;
            var fill = color;
            fill.a = 0.22f * alpha;
            EditorGUI.DrawRect(rect, fill);

            color.a = 0.95f * alpha;
            const float thickness = 2f;
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, thickness), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, thickness, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
        }

        private static void GetCurveRange(ExEaseFamily family, ExEaseVariant variant, out float yMin, out float yMax)
        {
            yMin = 0f;
            yMax = 1f;
            const int steps = 48;
            for (int i = 0; i <= steps; i++)
            {
                float e = ExEasing.Evaluate(family, variant, i / (float)steps);
                if (e < yMin) yMin = e;
                if (e > yMax) yMax = e;
            }

            // 超過分が見えるよう少し余白
            float pad = Mathf.Max(0.05f, (yMax - yMin) * 0.08f);
            yMin -= pad;
            yMax += pad;
            if (Mathf.Approximately(yMin, yMax))
            {
                yMin = -0.1f;
                yMax = 1.1f;
            }
        }

        private static float MapY(Rect rect, float e, float yMin, float yMax)
        {
            float n = (e - yMin) / (yMax - yMin);
            return Mathf.Lerp(rect.yMax, rect.yMin, n);
        }

        private static void DrawCurvePreview(Rect rect, ExEaseFamily family, ExEaseVariant variant, float yMin, float yMax)
        {
            EditorGUI.DrawRect(rect, PreviewBackground);

            // 0 / 1 基準線
            float y0 = MapY(rect, 0f, yMin, yMax);
            float y1 = MapY(rect, 1f, yMin, yMax);
            EditorGUI.DrawRect(new Rect(rect.x, y0, rect.width, 1f), new Color(1f, 1f, 1f, 0.12f));
            EditorGUI.DrawRect(new Rect(rect.x, y1, rect.width, 1f), new Color(1f, 1f, 1f, 0.12f));

            Handles.BeginGUI();
            Handles.color = new Color(0.35f, 0.75f, 1f, 1f);
            const int steps = 32;
            var points = new Vector3[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float u = i / (float)steps;
                float e = ExEasing.Evaluate(family, variant, u);
                points[i] = new Vector3(Mathf.Lerp(rect.xMin, rect.xMax, u), MapY(rect, e, yMin, yMax), 0f);
            }

            Handles.DrawAAPolyLine(2f, points);
            Handles.EndGUI();
        }

        private static void DrawCurveBall(Rect rect, ExEaseFamily family, ExEaseVariant variant, float previewT, float yMin, float yMax)
        {
            float e = ExEasing.Evaluate(family, variant, Mathf.Clamp01(previewT));
            float x = Mathf.Lerp(rect.xMin + 3f, rect.xMax - 3f, Mathf.Clamp01(previewT));
            float y = MapY(rect, e, yMin, yMax);
            EditorGUI.DrawRect(new Rect(x - 3.5f, y - 3.5f, 7f, 7f), new Color(1f, 0.85f, 0.2f, 1f));
        }

        /// <summary>直線トラック上を、イージングした進行度で動かすプレビュー（超過ははみ出し表示）。</summary>
        private static void DrawLinearPreview(Rect rect, ExEaseFamily family, ExEaseVariant variant, float previewT, float yMin, float yMax)
        {
            EditorGUI.DrawRect(rect, PreviewBackground);
            float trackX = rect.center.x;
            EditorGUI.DrawRect(new Rect(trackX - 1f, rect.yMin + 4f, 2f, rect.height - 8f), new Color(1f, 1f, 1f, 0.15f));

            // 0..1 の位置を基準にし、超過分はトラック外へ
            float e = ExEasing.Evaluate(family, variant, Mathf.Clamp01(previewT));
            float y = MapY(rect, e, yMin, yMax);
            EditorGUI.DrawRect(new Rect(trackX - 4f, y - 4f, 8f, 8f), new Color(0.45f, 1f, 0.55f, 1f));
        }
    }
}
#endif
