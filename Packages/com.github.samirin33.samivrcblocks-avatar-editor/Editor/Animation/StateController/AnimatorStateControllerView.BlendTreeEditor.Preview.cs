using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using BlendTree = UnityEditor.Animations.BlendTree;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>BlendTree の子モーション配置プレビュー（1D: しきい値の軸 / 2D: 座標マップ）と、その上でのドラッグ編集。</summary>
    internal sealed partial class AnimatorStateControllerView
    {
        /// <summary>プレビューの表示範囲。1D は minX / maxX だけを使う。</summary>
        private struct BtPreviewView
        {
            public bool isCustom;
            public float minX, maxX, minY, maxY;

            public BtPreviewView(bool isCustom, float minX, float maxX, float minY = 0f, float maxY = 0f)
            {
                this.isCustom = isCustom;
                this.minX = minX;
                this.maxX = maxX;
                this.minY = minY;
                this.maxY = maxY;
            }

            public BtPreviewView AsCustom() => new BtPreviewView(true, minX, maxX, minY, maxY);
        }

        private static readonly Dictionary<int, BtPreviewView> _btPreview1D = new Dictionary<int, BtPreviewView>();
        private static readonly Dictionary<int, BtPreviewView> _btPreview2D = new Dictionary<int, BtPreviewView>();
        private static readonly Dictionary<int, int> _btPreview1DDataSig = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> _btPreview2DDataSig = new Dictionary<int, int>();
        private static float _btPreview2DLastWidth = 300f;

        /// <summary>プレビュー上をドラッグしたときの座標のスナップ（0 以下でスナップなし）</summary>
        private static float _btPreviewSnapStep = 0.5f;

        private enum BtPointDragMode { None, OneDChild, TwoDChild, OneDCurrent, TwoDCurrent }

        private static int _btPointDragTargetId = -1;
        private static int _btPointDragChildIndex = -1;
        private static BtPointDragMode _btPointDragMode;
        private static readonly Dictionary<int, Vector2> _btCurrentInputFallback = new Dictionary<int, Vector2>();

        private const string BtPreviewControlsTooltip = "左ドラッグ: 点 / 赤の入力値を移動 ・ 中ドラッグ: パン ・ ホイール: ズーム";

        private static bool BtEditor_HasBlendSpacePreview(BlendTreeType type) =>
            type is BlendTreeType.Simple1D or BlendTreeType.SimpleDirectional2D
                or BlendTreeType.FreeformDirectional2D or BlendTreeType.FreeformCartesian2D;

        /// <summary>子モーション一覧の上に、1D では横軸上の配置、2D では (posX, posY) の空間配置を可視化する。子が 0 件でも領域を確保し、最初の追加時にリストが下へずれないようにする。</summary>
        private static void BtEditor_DrawChildrenBlendSpacePreview(
            BlendTree bt, BlendTreeType blendType, List<ChildMotion> children, AnimatorController controller,
            ReorderableList childList, bool hasCurrent, float currentX, float currentY)
        {
            BtEditor_FinishBlendPointDragOnMouseUp();

            if (bt == null || children == null)
                return;

            if (blendType == BlendTreeType.Simple1D)
                BtEditor_DrawChildrenBlend1DPreview(bt, children, controller, childList, hasCurrent, ref currentX);
            else if (BtEditor_HasBlendSpacePreview(blendType))
                BtEditor_DrawChildrenBlend2DPreview(bt, children, controller, childList, hasCurrent, ref currentX, ref currentY);
        }

        // ---- ドラッグ状態 ----

        private static bool BtEditor_IsDragging(BtPointDragMode mode, int key) =>
            _btPointDragMode == mode && _btPointDragTargetId == key;

        private static void BtEditor_SetPointDrag(BtPointDragMode mode, int key, int childIndex)
        {
            _btPointDragMode = mode;
            _btPointDragTargetId = key;
            _btPointDragChildIndex = childIndex;
        }

        private static void BtEditor_FinishBlendPointDragOnMouseUp()
        {
            var e = Event.current;
            if (e == null || e.type != EventType.MouseUp || e.button != 0)
                return;
            if (_btPointDragMode != BtPointDragMode.None)
                BtEditor_SetPointDrag(BtPointDragMode.None, -1, -1);
        }

        private static bool BtEditor_IsViewFrozenForPointDrag(int key) =>
            key != 0 && _btPointDragMode != BtPointDragMode.None && _btPointDragTargetId == key;

        private static int BtEditor_GetDraggingChildIndex(BtPointDragMode mode, int key) =>
            BtEditor_IsDragging(mode, key) ? _btPointDragChildIndex : -1;

        private static int BtEditor_GetChildListSelectedIndex(ReorderableList list, int childCount)
        {
            if (list == null || childCount <= 0) return -1;
            if (list.index < 0 || list.index >= childCount) return -1;
            return list.index;
        }

        /// <summary>赤の入力値マーカーの近くで押されたらドラッグを開始する。</summary>
        private static void BtEditor_TryBeginCurrentPointDrag(Event e, BtPointDragMode mode, int key, Vector2 marker)
        {
            if ((e.mousePosition - marker).sqrMagnitude > 11f * 11f)
                return;
            BtEditor_SetPointDrag(mode, key, -1);
            e.Use();
        }

        /// <summary>押された位置に最も近い子の点（半径内）を選択してドラッグを開始する。</summary>
        private static bool BtEditor_TryBeginChildDrag(
            BlendTree bt, AnimatorController controller, ReorderableList childList,
            BtPointDragMode mode, int key, IReadOnlyList<Vector2> screenPoints, Vector2 mouse)
        {
            const float hitR = 12f;
            var bestI = -1;
            var bestD = 1e9f;
            for (var i = 0; i < screenPoints.Count; i++)
            {
                var d = (mouse - screenPoints[i]).sqrMagnitude;
                if (d < bestD && d <= hitR * hitR) { bestD = d; bestI = i; }
            }

            if (bestI < 0)
                return false;
            if (childList != null) childList.index = bestI;
            Undo.RecordObject(bt, "Move blend child");
            if (controller != null) Undo.RecordObject(controller, "Move blend child");
            BtEditor_SetPointDrag(mode, key, bestI);
            return true;
        }

        private static bool BtEditor_TryGetBlendInputPoint(BlendTree bt, out float x, out float y)
        {
            x = 0f;
            y = 0f;
            if (bt == null)
                return false;
            _btCurrentInputFallback.TryGetValue(bt.GetInstanceID(), out var cur);
            x = cur.x;
            y = cur.y;

            return bt.blendType switch
            {
                BlendTreeType.Simple1D => !string.IsNullOrEmpty(bt.blendParameter),
                BlendTreeType.Direct => false,
                _ => !string.IsNullOrEmpty(bt.blendParameter) || !string.IsNullOrEmpty(bt.blendParameterY)
            };
        }

        private static void BtEditor_SetBlendInputPoint(BlendTree bt, float x, float y)
        {
            if (bt == null)
                return;
            _btCurrentInputFallback[bt.GetInstanceID()] = new Vector2(x, y);
            EditorUtility.SetDirty(bt);
        }

        // ---- 表示範囲・座標変換 ----

        /// <summary>データ由来の範囲が変わったときだけ表示範囲をフィットし直し、ユーザーがズーム / パンした範囲は保つ。</summary>
        private static BtPreviewView BtEditor_ResolveView(
            Dictionary<int, BtPreviewView> views, Dictionary<int, int> dataSigs, int key, int sig, BtPreviewView dataView)
        {
            if (key == 0)
                return dataView;
            if (!BtEditor_IsViewFrozenForPointDrag(key) && (!dataSigs.TryGetValue(key, out var lastSig) || lastSig != sig))
            {
                dataSigs[key] = sig;
                views[key] = dataView;
            }

            return views.TryGetValue(key, out var view) && view.isCustom ? view : dataView;
        }

        private static float BtEditor_ToScreen1D(float t, BtPreviewView view, float x0, float width) =>
            x0 + Mathf.Clamp01((t - view.minX) / Mathf.Max(1e-7f, view.maxX - view.minX)) * width;

        private static float BtEditor_FromScreen1D(float screenX, BtPreviewView view, float x0, float width) =>
            view.minX + (screenX - x0) / width * (view.maxX - view.minX);

        private static Vector2 BtEditor_ToScreen2D(Vector2 p, Rect plot, BtPreviewView view) =>
            new Vector2(
                plot.x + Mathf.Clamp01((p.x - view.minX) / Mathf.Max(1e-7f, view.maxX - view.minX)) * plot.width,
                plot.yMax - Mathf.Clamp01((p.y - view.minY) / Mathf.Max(1e-7f, view.maxY - view.minY)) * plot.height);

        private static Vector2 BtEditor_FromScreen2D(Vector2 s, Rect plot, BtPreviewView view) =>
            new Vector2(
                view.minX + (s.x - plot.x) / Mathf.Max(1e-4f, plot.width) * (view.maxX - view.minX),
                view.maxY - (s.y - plot.y) / Mathf.Max(1e-4f, plot.height) * (view.maxY - view.minY));

        /// <summary>ホイール上で範囲を狭める（拡大）、下で拡げる（縮小）倍率。</summary>
        private static float BtEditor_ZoomFactor(Event e) =>
            Mathf.Clamp(Mathf.Exp(e.delta.y * 0.05f), 0.75f, 1.45f);

        private static float BtEditor_SnapCoordinate(float v, float step) =>
            step <= 0f ? v : Mathf.Round(v / step) * step;

        private static void BtEditor_AddDataRangeMargin(ref float a, ref float b, float marginRatio = 0.1f)
        {
            if (a > b) (a, b) = (b, a);
            var span = b - a;
            if (span < 1e-6f)
            {
                a -= 0.5f;
                b += 0.5f;
                span = 1f;
            }
            var m = Mathf.Max(span * marginRatio, Mathf.Max(Mathf.Abs(a), Mathf.Abs(b), 0.1f) * 0.02f);
            a -= m;
            b += m;
        }

        /// <summary>しきい値を動かしてもズームがリセットされないよう、ビュー用の合図は子数と BT の Min/Max 帯域だけから作る。</summary>
        private static int BtEditor_HashChildren1DViewOnly(IReadOnlyList<ChildMotion> children, BlendTree bt)
        {
            unchecked
            {
                var h = 17;
                h = h * 31 + (children?.Count ?? 0);
                h = h * 31 + (bt != null && bt.useAutomaticThresholds ? 1 : 0);
                if (bt != null && !bt.useAutomaticThresholds)
                {
                    h = h * 31 + bt.minThreshold.GetHashCode();
                    h = h * 31 + bt.maxThreshold.GetHashCode();
                }
                return h;
            }
        }

        private static BtPreviewView BtEditor_1DPreviewDataBounds(BlendTree bt, IReadOnlyList<ChildMotion> children)
        {
            // 子が無いときはデフォルト範囲を確保（float.Max/Min の入れ替わりを防ぐ）
            if (children == null || children.Count == 0)
                return new BtPreviewView(false, -1f, 1f);

            var tMin = float.MaxValue;
            var tMax = float.MinValue;
            foreach (var c in children)
            {
                tMin = Mathf.Min(tMin, c.threshold);
                tMax = Mathf.Max(tMax, c.threshold);
            }
            if (bt != null && !bt.useAutomaticThresholds)
            {
                tMin = Mathf.Min(tMin, bt.minThreshold);
                tMax = Mathf.Max(tMax, bt.maxThreshold);
            }

            if (tMax < tMin) (tMin, tMax) = (tMax, tMin);
            if (Mathf.Approximately(tMax, tMin)) { tMin -= 0.5f; tMax += 0.5f; }
            BtEditor_AddDataRangeMargin(ref tMin, ref tMax);
            return new BtPreviewView(false, tMin, tMax);
        }

        private static BtPreviewView BtEditor_2DPreviewDataBounds(IReadOnlyList<ChildMotion> children)
        {
            // 子が無いときはデフォルト範囲を確保（float.Max/Min の入れ替わりを防ぐ）
            if (children == null || children.Count == 0)
                return new BtPreviewView(false, -1f, 1f, -1f, 1f);

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            foreach (var c in children)
            {
                minX = Mathf.Min(minX, c.position.x);
                maxX = Mathf.Max(maxX, c.position.x);
                minY = Mathf.Min(minY, c.position.y);
                maxY = Mathf.Max(maxY, c.position.y);
            }

            if (maxX < minX) (minX, maxX) = (maxX, minX);
            if (maxY < minY) (minY, maxY) = (maxY, minY);
            if (Mathf.Approximately(maxX, minX)) { minX -= 0.5f; maxX += 0.5f; }
            if (Mathf.Approximately(maxY, minY)) { minY -= 0.5f; maxY += 0.5f; }
            BtEditor_AddDataRangeMargin(ref minX, ref maxX);
            BtEditor_AddDataRangeMargin(ref minY, ref maxY);
            return new BtPreviewView(false, minX, maxX, minY, maxY);
        }

        // ---- 共通描画 ----

        private static Color BtEditor_PreviewLabelColor => EditorGUIUtility.isProSkin
            ? new Color(0.85f, 0.85f, 0.85f, 1f)
            : new Color(0.1f, 0.1f, 0.1f, 1f);

        /// <summary>右上の「全体に合わせる」「入力値を 0 に戻す」ボタン。</summary>
        private static void BtEditor_DrawPreviewButtons(Rect r, int key, out bool fit, out bool resetInput)
        {
            fit = key != 0 && AnimatorUi.IconButton(new Rect(r.xMax - 24f, r.y + 1f, 22f, 16f), SamirinUi.Icons.Zoom, "表示範囲を全体に合わせる");
            resetInput = key != 0 && AnimatorUi.IconButton(new Rect(r.xMax - 48f, r.y + 1f, 22f, 16f), SamirinUi.Icons.Refresh, "入力値（赤）を 0 に戻す");
        }

        private static void BtEditor_DrawPreviewRangeLabel(Rect r, string text, Color labelC)
        {
            var style = new GUIStyle(EditorStyles.miniLabel) { fontSize = 9, normal = { textColor = new Color(labelC.r, labelC.g, labelC.b, 0.75f) } };
            GUI.Label(new Rect(r.x + 4f, r.y + 2f, r.width - 60f, 14f), new GUIContent(text, BtPreviewControlsTooltip), style);
        }

        private static string BtEditor_GetChildPreviewLabel(ChildMotion c, int index)
        {
            if (c.motion == null)
                return "#" + index;
            var n = c.motion.name;
            return n.Length > 10 ? n.Substring(0, 9) + "…" : n;
        }

        /// <summary>スナップが 0 のときは可視域に合わせたおおよその目盛り</summary>
        private static float BtEditor_GetPreviewGridStep(float vMin, float vMax, float userSnap)
        {
            if (userSnap > 0f) return userSnap;
            var span = Mathf.Max(1e-6f, vMax - vMin);
            return Mathf.Max(1e-4f, span / 12f);
        }

        /// <summary>[min, max] に入る step の倍数（最大 400 本）。</summary>
        private static IEnumerable<float> BtEditor_GridValues(float min, float max, float step)
        {
            var m0 = Mathf.CeilToInt(min / step - 0.0001f);
            var m1 = Mathf.FloorToInt(max / step + 0.0001f);
            if (m1 - m0 > 400) m1 = m0 + 400;
            for (var m = m0; m <= m1; m++)
            {
                var v = m * step;
                if (v >= min - 1e-4f && v <= max + 1e-4f)
                    yield return v;
            }
        }

        private static bool BtEditor_PreviewDataIsOnIntegerLine(float v) =>
            Mathf.Abs(v - Mathf.Round(v)) < 0.0001f;

        private static void BtEditor_Draw1DDataGrid(float x0, float width, float tMin, float tMax, float y0, float y1)
        {
            if (tMax < tMin) (tMin, tMax) = (tMax, tMin);
            if (width < 1e-3f) return;
            var invSpan = 1f / Mathf.Max(1e-7f, tMax - tMin);
            var cMinor = new Color(0.28f, 0.5f, 0.5f, 0.2f);
            var cInt = new Color(0.45f, 0.65f, 0.85f, 0.38f);
            if (EditorGUIUtility.isProSkin) { cMinor.a = 0.22f; cInt = new Color(0.4f, 0.6f, 0.8f, 0.4f); }
            foreach (var tG in BtEditor_GridValues(tMin, tMax, BtEditor_GetPreviewGridStep(tMin, tMax, _btPreviewSnapStep)))
            {
                var u = (tG - tMin) * invSpan;
                if (u < 0f || u > 1f) continue;
                var cx = x0 + u * width;
                EditorGUI.DrawRect(new Rect(cx - 0.5f, y0, 1f, y1 - y0), BtEditor_PreviewDataIsOnIntegerLine(tG) ? cInt : cMinor);
            }
        }

        private static void BtEditor_Draw2DDataGrid(Rect plot, BtPreviewView view, float invX, float invY, float zGrid)
        {
            if (zGrid <= 0f) return;
            var cMinor = new Color(0.28f, 0.5f, 0.5f, 0.18f);
            var cInt = new Color(0.4f, 0.6f, 0.8f, 0.3f);
            if (EditorGUIUtility.isProSkin) { cMinor.a = 0.2f; cInt = new Color(0.4f, 0.6f, 0.8f, 0.32f); }
            foreach (var xD in BtEditor_GridValues(view.minX, view.maxX, zGrid))
            {
                var sx = plot.x + (xD - view.minX) * invX * plot.width;
                if (sx < plot.x - 0.5f || sx > plot.xMax + 0.5f) continue;
                EditorGUI.DrawRect(new Rect(sx - 0.5f, plot.y, 1f, plot.height), BtEditor_PreviewDataIsOnIntegerLine(xD) ? cInt : cMinor);
            }
            foreach (var yD in BtEditor_GridValues(view.minY, view.maxY, zGrid))
            {
                var sy = plot.yMax - (yD - view.minY) * invY * plot.height;
                if (sy < plot.y - 0.5f || sy > plot.yMax + 0.5f) continue;
                EditorGUI.DrawRect(new Rect(plot.x, sy - 0.5f, plot.width, 1f), BtEditor_PreviewDataIsOnIntegerLine(yD) ? cInt : cMinor);
            }
        }

        // ---- 1D ----

        private static void BtEditor_DrawChildrenBlend1DPreview(
            BlendTree bt, List<ChildMotion> children, AnimatorController controller, ReorderableList childList,
            bool hasCurrent, ref float currentX)
        {
            const float h = 86f;
            const float innerL = 8f;
            var r = GUILayoutUtility.GetRect(10f, h, GUILayout.ExpandWidth(true));
            var key = bt != null ? bt.GetInstanceID() : 0;
            var dataView = BtEditor_1DPreviewDataBounds(bt, children);
            var view = BtEditor_ResolveView(_btPreview1D, _btPreview1DDataSig, key, BtEditor_HashChildren1DViewOnly(children, bt), dataView);
            BtEditor_Handle1DPreviewInput(r, key, ref view);
            if (view.maxX < view.minX) (view.minX, view.maxX) = (view.maxX, view.minX);

            var selIdx = BtEditor_GetChildListSelectedIndex(childList, children.Count);
            var labelC = BtEditor_PreviewLabelColor;

            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(r, BtVis.BgColor);
            BtEditor_DrawPreviewButtons(r, key, out var fit, out var resetInput);
            if (fit)
            {
                _btPreview1D[key] = dataView;
                view = dataView;
            }
            if (resetInput)
            {
                BtEditor_TryGetBlendInputPoint(bt, out _, out var keepY);
                currentX = 0f;
                BtEditor_SetBlendInputPoint(bt, 0f, keepY);
            }

            var area = new Rect(r.x + innerL, r.y + 18f, r.width - innerL * 2f, 42f);
            var trackY = area.yMax;
            BtEditor_Draw1DDataGrid(area.x, area.width, view.minX, view.maxX, area.y, area.yMax);
            BtEditor_Process1DCurrentPointDrag(bt, area, key, view, trackY, hasCurrent, ref currentX);
            BtEditor_Process1DPointDrag(bt, children, controller, r, area, key, view, trackY, childList);

            var screenX = children.Select(c => BtEditor_ToScreen1D(c.threshold, view, area.x, area.width)).ToArray();
            var order = Enumerable.Range(0, children.Count).OrderBy(i => children[i].threshold).ToList();
            var dragging1D = BtEditor_GetDraggingChildIndex(BtPointDragMode.OneDChild, key);
            BtVis.Draw1DTriangles(area, screenX, order, dragging1D >= 0 ? dragging1D : selIdx);

            var ts = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.UpperCenter, normal = { textColor = labelC } };
            for (var i = 0; i < children.Count; i++)
            {
                BtVis.DrawPoint(new Vector2(screenX[i], trackY), i == selIdx || i == dragging1D, children[i].motion == null);
                const float lw = 72f;
                GUI.Label(new Rect(screenX[i] - lw * 0.5f, trackY + 7f, lw, 14f), BtEditor_GetChildPreviewLabel(children[i], i), ts);
            }

            if (hasCurrent && Event.current.type == EventType.Repaint)
            {
                var xCur = BtEditor_ToScreen1D(currentX, view, area.x, area.width);
                BtVis.BlendPosition.Draw(new Rect(xCur - 4f, area.y, 9f, area.height), GUIContent.none, false, false, false, false);
            }

            var fmt = Mathf.Abs(view.maxX - view.minX) < 0.01f ? "F4" : "F2";
            BtEditor_DrawPreviewRangeLabel(r, $"{view.minX.ToString(fmt)} — {view.maxX.ToString(fmt)}", labelC);
        }

        private static void BtEditor_Process1DCurrentPointDrag(
            BlendTree bt, Rect area, int key, BtPreviewView view, float trackY, bool hasCurrent, ref float currentX)
        {
            if (bt == null || key == 0 || !hasCurrent) return;
            var e = Event.current;
            if (e == null || area.width < 1e-4f) return;
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                var marker = new Vector2(BtEditor_ToScreen1D(currentX, view, area.x, area.width), trackY);
                BtEditor_TryBeginCurrentPointDrag(e, BtPointDragMode.OneDCurrent, key, marker);
            }
            else if (e.type == EventType.MouseDrag && e.button == 0 && BtEditor_IsDragging(BtPointDragMode.OneDCurrent, key))
            {
                currentX = BtEditor_FromScreen1D(e.mousePosition.x, view, area.x, area.width);
                BtEditor_TryGetBlendInputPoint(bt, out _, out var keepY);
                BtEditor_SetBlendInputPoint(bt, currentX, keepY);
                e.Use();
            }
        }

        private static void BtEditor_Process1DPointDrag(
            BlendTree bt, List<ChildMotion> children, AnimatorController controller,
            Rect r, Rect area, int key, BtPreviewView view, float trackY, ReorderableList childList)
        {
            if (bt == null || key == 0) return;
            var e = Event.current;
            if (e == null || area.width < 1e-4f) return;
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (!r.Contains(e.mousePosition)) return;
                var points = children.Select(c => new Vector2(BtEditor_ToScreen1D(c.threshold, view, area.x, area.width), trackY)).ToList();
                if (!BtEditor_TryBeginChildDrag(bt, controller, childList, BtPointDragMode.OneDChild, key, points, e.mousePosition))
                    return;
                _btPreview1D[key] = view.AsCustom();
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && e.button == 0
                     && BtEditor_IsDragging(BtPointDragMode.OneDChild, key)
                     && _btPointDragChildIndex >= 0 && _btPointDragChildIndex < children.Count)
            {
                var c = children[_btPointDragChildIndex];
                c.threshold = BtEditor_SnapCoordinate(BtEditor_FromScreen1D(e.mousePosition.x, view, area.x, area.width), _btPreviewSnapStep);
                children[_btPointDragChildIndex] = c;
                e.Use();
            }
        }

        private static void BtEditor_Handle1DPreviewInput(Rect r, int key, ref BtPreviewView view)
        {
            if (key == 0) return;
            var e = Event.current;
            if (e == null || !r.Contains(e.mousePosition)) return;
            const float innerL = 8f;
            var w = Mathf.Max(1f, r.width - innerL * 2f);
            var span = view.maxX - view.minX;

            if (e.type == EventType.ScrollWheel)
            {
                if (span < 1e-6f) return;
                var u = Mathf.Clamp01((e.mousePosition.x - (r.x + innerL)) / w);
                var nSpan = Mathf.Max(1e-5f, span * BtEditor_ZoomFactor(e));
                var focalT = view.minX + u * span;
                var tMin = focalT - u * nSpan;
                view = new BtPreviewView(true, tMin, tMin + nSpan);
            }
            else if (e.type == EventType.MouseDrag && e.button == 2)
            {
                var dT = -e.delta.x / w * span;
                view = new BtPreviewView(true, view.minX + dT, view.maxX + dT);
            }
            else
            {
                return;
            }

            _btPreview1D[key] = view;
            e.Use();
        }

        // ---- 2D ----

        private static void BtEditor_DrawChildrenBlend2DPreview(
            BlendTree bt, List<ChildMotion> children, AnimatorController controller, ReorderableList childList,
            bool hasCurrent, ref float currentX, ref float currentY)
        {
            const float pad = 8f;
            const float headerH = 18f;
            const float footerH = 14f;
            const float maxPlotSide = 400f;
            // Layout 時点では幅が未確定のため、前回 Repaint の幅からマップ（正方形）の高さを決める
            var plotSideForLayout = Mathf.Clamp(_btPreview2DLastWidth - pad * 2f, 80f, maxPlotSide);
            var r = GUILayoutUtility.GetRect(10f, plotSideForLayout + pad * 2f + headerH + footerH, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
                _btPreview2DLastWidth = r.width;
            var key = bt != null ? bt.GetInstanceID() : 0;
            var dataView = BtEditor_2DPreviewDataBounds(children);
            // 座標移動中にビューが毎回フィットに戻らないよう、合図は子数だけにする
            var view = BtEditor_ResolveView(_btPreview2D, _btPreview2DDataSig, key, children.Count, dataView);

            // マップは正方形（縦横比 1:1）にし、横方向は中央寄せにする
            var innerW = r.width - pad * 2f;
            var innerH = r.height - pad * 2f - headerH - footerH;
            var plotSide = Mathf.Max(1f, Mathf.Min(innerW, innerH, maxPlotSide));
            var plot = new Rect(r.x + (r.width - plotSide) * 0.5f, r.y + pad + headerH, plotSide, plotSide);
            BtEditor_Handle2DPreviewInput(r, plot, key, ref view);
            if (view.maxX < view.minX) (view.minX, view.maxX) = (view.maxX, view.minX);
            if (view.maxY < view.minY) (view.minY, view.maxY) = (view.maxY, view.minY);

            BtEditor_Process2DCurrentPointDrag(bt, plot, key, view, hasCurrent, ref currentX, ref currentY);
            BtEditor_Process2DPointDrag(bt, children, controller, plot, key, view, childList);
            var currentWeights = hasCurrent ? BtVis.ComputeWeights2D(bt.blendType, children, new Vector2(currentX, currentY)) : null;

            var axisC = EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.18f) : new Color(0f, 0f, 0f, 0.18f);
            var dragging2D = BtEditor_GetDraggingChildIndex(BtPointDragMode.TwoDChild, key);
            var highlight = dragging2D >= 0 ? dragging2D : BtEditor_GetChildListSelectedIndex(childList, children.Count);
            var labelC = BtEditor_PreviewLabelColor;

            if (Event.current.type == EventType.Repaint)
                EditorGUI.DrawRect(r, BtVis.BgColor);
            BtEditor_DrawPreviewButtons(r, key, out var fit, out var resetInput);
            if (fit)
            {
                _btPreview2D[key] = dataView;
                view = dataView;
            }
            if (resetInput)
            {
                currentX = 0f;
                currentY = 0f;
                BtEditor_SetBlendInputPoint(bt, 0f, 0f);
            }

            var spanX = view.maxX - view.minX;
            var spanY = view.maxY - view.minY;
            var invX = 1f / Mathf.Max(1e-7f, spanX);
            var invY = 1f / Mathf.Max(1e-7f, spanY);

            if (Event.current.type == EventType.Repaint)
            {
                // 選択中（ドラッグ中）の子が影響する範囲を Unity 標準と同じく青の濃淡で示す
                var weightTex = BtVis.GetWeightTexture(bt.blendType, children, highlight, view.minX, view.maxX, view.minY, view.maxY);
                if (weightTex != null)
                {
                    var prevColor = GUI.color;
                    GUI.color = BtVis.WeightColor;
                    GUI.DrawTexture(plot, weightTex);
                    GUI.color = prevColor;
                }

                BtEditor_Draw2DDataGrid(plot, view, invX, invY,
                    BtEditor_GetPreviewGridStep(0f, Mathf.Max(spanX, spanY), _btPreviewSnapStep));
                if (view.minX <= 0f && view.maxX >= 0f)
                    EditorGUI.DrawRect(new Rect(plot.x - view.minX * invX * plot.width, plot.y, 1f, plot.height), axisC);
                if (view.minY <= 0f && view.maxY >= 0f)
                    EditorGUI.DrawRect(new Rect(plot.x, plot.yMax + view.minY * invY * plot.height, plot.width, 1f), axisC);
            }

            var screen = children.Select(c => BtEditor_ToScreen2D(c.position, plot, view)).ToArray();

            if (currentWeights != null && dragging2D < 0 && Event.current.type == EventType.Repaint)
            {
                for (var pass = 0; pass < 2; pass++)
                {
                    for (var i = 0; i < children.Count; i++)
                        BtVis.DrawWeightShape(screen[i], currentWeights[i], pass);
                }
            }

            var ts = new GUIStyle(EditorStyles.miniLabel) { fontSize = 9, alignment = TextAnchor.UpperCenter, normal = { textColor = labelC } };
            for (var i = 0; i < children.Count; i++)
            {
                BtVis.DrawPoint(screen[i], i == highlight, children[i].motion == null);
                GUI.Label(new Rect(screen[i].x - 36f, screen[i].y - 20f, 72f, 12f), BtEditor_GetChildPreviewLabel(children[i], i), ts);
            }

            if (hasCurrent && dragging2D < 0)
                BtVis.DrawSampler(BtEditor_ToScreen2D(new Vector2(currentX, currentY), plot, view));

            var f = spanX < 0.01f ? "F4" : "F2";
            BtEditor_DrawPreviewRangeLabel(r,
                $"X: {view.minX.ToString(f)} — {view.maxX.ToString(f)} ・ Y: {view.minY.ToString(f)} — {view.maxY.ToString(f)}", labelC);
        }

        private static void BtEditor_Process2DCurrentPointDrag(
            BlendTree bt, Rect plot, int key, BtPreviewView view, bool hasCurrent, ref float currentX, ref float currentY)
        {
            if (bt == null || key == 0 || !hasCurrent) return;
            var e = Event.current;
            if (e == null) return;
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                BtEditor_TryBeginCurrentPointDrag(e, BtPointDragMode.TwoDCurrent, key,
                    BtEditor_ToScreen2D(new Vector2(currentX, currentY), plot, view));
            }
            else if (e.type == EventType.MouseDrag && e.button == 0 && BtEditor_IsDragging(BtPointDragMode.TwoDCurrent, key))
            {
                var p = BtEditor_FromScreen2D(e.mousePosition, plot, view);
                currentX = p.x;
                currentY = p.y;
                BtEditor_SetBlendInputPoint(bt, currentX, currentY);
                e.Use();
            }
        }

        private static void BtEditor_Process2DPointDrag(
            BlendTree bt, List<ChildMotion> children, AnimatorController controller,
            Rect plot, int key, BtPreviewView view, ReorderableList childList)
        {
            if (bt == null || key == 0) return;
            var e = Event.current;
            if (e == null) return;
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (!plot.Contains(e.mousePosition)) return;
                var points = children.Select(c => BtEditor_ToScreen2D(c.position, plot, view)).ToList();
                if (!BtEditor_TryBeginChildDrag(bt, controller, childList, BtPointDragMode.TwoDChild, key, points, e.mousePosition))
                    return;
                _btPreview2D[key] = view.AsCustom();
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && e.button == 0
                     && BtEditor_IsDragging(BtPointDragMode.TwoDChild, key)
                     && _btPointDragChildIndex >= 0 && _btPointDragChildIndex < children.Count)
            {
                var p = BtEditor_FromScreen2D(e.mousePosition, plot, view);
                var c = children[_btPointDragChildIndex];
                c.position = new Vector2(BtEditor_SnapCoordinate(p.x, _btPreviewSnapStep), BtEditor_SnapCoordinate(p.y, _btPreviewSnapStep));
                children[_btPointDragChildIndex] = c;
                e.Use();
            }
        }

        private static void BtEditor_Handle2DPreviewInput(Rect fullR, Rect plot, int key, ref BtPreviewView view)
        {
            if (key == 0) return;
            var e = Event.current;
            if (e == null) return;
            var spanX = view.maxX - view.minX;
            var spanY = view.maxY - view.minY;
            if (e.type == EventType.ScrollWheel)
            {
                if (!plot.Contains(e.mousePosition)) return;
                if (spanX < 1e-6f || spanY < 1e-6f) return;
                var tx = Mathf.Clamp01((e.mousePosition.x - plot.x) / Mathf.Max(1e-4f, plot.width));
                var tGui = Mathf.Clamp01((e.mousePosition.y - plot.y) / Mathf.Max(1e-4f, plot.height));
                var g = BtEditor_ZoomFactor(e);
                var focalX = view.minX + tx * spanX;
                var focalY = view.maxY - tGui * spanY;
                var ux = (focalX - view.minX) / Mathf.Max(1e-6f, spanX);
                var uy = (focalY - view.minY) / Mathf.Max(1e-6f, spanY);
                var nSpanX = Mathf.Max(1e-5f, spanX * g);
                var nSpanY = Mathf.Max(1e-5f, spanY * g);
                var minX = focalX - ux * nSpanX;
                var minY = focalY - uy * nSpanY;
                view = new BtPreviewView(true, minX, minX + nSpanX, minY, minY + nSpanY);
            }
            else if (e.type == EventType.MouseDrag && e.button == 2)
            {
                if (!fullR.Contains(e.mousePosition)) return;
                if (spanX < 1e-6f || spanY < 1e-6f) return;
                var dX = -e.delta.x / Mathf.Max(1e-4f, plot.width) * spanX;
                var dY = e.delta.y / Mathf.Max(1e-4f, plot.height) * spanY;
                view = new BtPreviewView(true, view.minX + dX, view.maxX + dX, view.minY + dY, view.maxY + dY);
            }
            else
            {
                return;
            }

            _btPreview2D[key] = view;
            e.Use();
        }
    }
}
