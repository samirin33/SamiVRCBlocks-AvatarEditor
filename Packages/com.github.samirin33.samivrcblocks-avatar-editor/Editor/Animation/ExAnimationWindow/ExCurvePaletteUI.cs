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

        private Vector2 _scroll;
        private double _animOrigin;
        private string _status = "セルをクリックして選択キーのハンドルに適用";
        private Action _onApplied;
        private Action _onOpenDockable;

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
            EditorGUI.DrawRect(cellRect, CellBackground);

            // セル全体をクリックで適用（透明ボタンで ScrollView / Popup でも安定して取る）
            EditorGUIUtility.AddCursorRect(cellRect, MouseCursor.Link);
            if (GUI.Button(cellRect, GUIContent.none, GUIStyle.none))
            {
                if (ExCurveApplyUtility.ApplyToSelectedKeys(family, variant, out var message))
                {
                    _status = message;
                    _onApplied?.Invoke();
                }
                else
                {
                    _status = message ?? "適用に失敗しました";
                }

                GUI.changed = true;
            }

            GetCurveRange(family, variant, out float yMin, out float yMax);

            var curveRect = new Rect(cellRect.x + CellPad, cellRect.y + CellPad, CurveW, cellRect.height - CellPad * 2f);
            var linearRect = new Rect(curveRect.xMax + CellPad, cellRect.y + CellPad, LinearW, cellRect.height - CellPad * 2f);

            DrawCurvePreview(curveRect, family, variant, yMin, yMax);
            DrawCurveBall(curveRect, family, variant, previewT, yMin, yMax);
            DrawLinearPreview(linearRect, family, variant, previewT, yMin, yMax);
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
