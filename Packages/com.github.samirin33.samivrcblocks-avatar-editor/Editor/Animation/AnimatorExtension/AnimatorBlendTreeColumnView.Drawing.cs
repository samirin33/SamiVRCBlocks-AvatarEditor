using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using AnimatorDefaultSetting = Samirin33.AvatarEditor.Animation.Editor.AnimatorDefaultSetting;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>キャンバス（カード・カーブ・操作ボタン）の描画と、表からの BlendTree の編集。</summary>
    internal static partial class AnimatorBlendTreeColumnView
    {
        private static Color BackgroundColor => EditorGUIUtility.isProSkin ? new Color32(48, 48, 48, 255) : new Color32(200, 200, 200, 255);
        private static Color StripColor => EditorGUIUtility.isProSkin ? new Color32(40, 40, 40, 255) : new Color32(178, 178, 178, 255);
        private static Color StripeColor => EditorGUIUtility.isProSkin ? new Color(1f, 1f, 1f, 0.035f) : new Color(0f, 0f, 0f, 0.05f);
        private static readonly Color SelectedColor = new Color(0.24f, 0.49f, 0.9f, 0.35f);

        private static readonly Color BaseCardColor = Color.HSVToRGB(0.07f, 0.7f, 0.95f);

        /// <summary>新しいカードの色は、直前のカードの色から色相をこの量だけずらす。</summary>
        private const float HueStep = 0.06f;

        /// <summary>カードに載せる光彩の明度（元の色に対する倍率）。</summary>
        private const float CardBrightness = 0.5f;

        private static readonly HashSet<BlendTree> DirtyTrees = new HashSet<BlendTree>();
        /// <summary>描画中に決まった構造の変更（追加・削除・並べ替え）。描画後に <see cref="FlushEdits"/> で実行する。</summary>
        private static Action _pending;

        // 並べ替えのドラッグ状態
        private static BlendTree _dragTree;
        private static int _dragFrom;
        private static int _dragTo;
        private static bool _dragMoved;
        private static Vector2 _dragOrigin;
        private static float _rowsTop;

        private static GUIStyle _indexStyle;
        private static GUIStyle _headerStyle;
        private static GUIStyle _dimStyle;
        private static GUIStyle _miniLabel;
        private static GUIStyle _weightStyle;
        private static GUIStyle _cardStyle;
        private static GUIStyle _cardOnStyle;
        private static Texture _blendTreeIcon;

        /// <summary>カードの元の色。ステートと共通の設定（Alt+クリックで変更）があればそれ、無ければ直前のカードから色相をずらした色。</summary>
        private static Color ColorOf(BlendTree tree) =>
            tree != null && ColorById.TryGetValue(tree.GetInstanceID(), out var c) ? c : BaseCardColor;

        private static Color CardGlowColor(BlendTree tree) => AnimatorNodeGlow.ScaleValue(ColorOf(tree), CardBrightness);

        private static Color Tint(Color c, float alpha) => new Color(c.r, c.g, c.b, alpha);

        /// <summary>重みの大きさを青（0）→赤（1）の色で表す。</summary>
        private static Color HeatColor(float weight) => Color.HSVToRGB(Mathf.Lerp(0.62f, 0f, Mathf.Clamp01(weight)), 0.75f, 0.95f);

        private static bool IsRepaint => Event.current.type == EventType.Repaint;

        private static void EnsureStyles()
        {
            if (_indexStyle != null)
                return;
            _indexStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };
            _headerStyle = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
            _dimStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleCenter };
            _dimStyle.normal.textColor = Tint(_dimStyle.normal.textColor, 0.35f);
            _miniLabel = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            _weightStyle = new GUIStyle(EditorStyles.miniBoldLabel) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip };
            _weightStyle.normal.textColor = Color.white;
            _blendTreeIcon = SamirinUi.Icon(SamirinUi.Icons.BlendTree, "").image;

            _cardStyle = new GUIStyle("flow node 0");
            _cardOnStyle = new GUIStyle("flow node 0 on");
        }

        private static void OnStripGUI()
        {
            var root = AnimatorGraphAccess.CurrentBlendTreeRoot;
            if (root == null)
                return;
            EnsureStyles();
            DrawStrip(new Rect(0f, 0f, _strip.contentRect.width, StripH), root);
        }

        private static void OnCanvasGUI()
        {
            DirtyTrees.Clear();
            _pending = null;
            var root = AnimatorGraphAccess.CurrentBlendTreeRoot;
            if (root == null)
                return;
            EnsureStyles();

            if (!IsValidView(_pan, _zoom))
            {
                _zoom = 1f;
                _pan = Vector2.zero;
                _needFit = true;
            }

            var rootId = root.GetInstanceID();
            if (rootId != _lastRootId)
            {
                _lastRootId = rootId;
                _dragTree = null;
                if (SavedViews.TryGetValue(rootId, out var saved) && IsValidView(saved.Pan, saved.Zoom))
                {
                    _pan = saved.Pan;
                    _zoom = Mathf.Clamp(saved.Zoom, ZoomMin, ZoomMax);
                    _needFit = false;
                }
                else
                {
                    _needFit = true;
                    _fitMinZoom = 0.6f;
                }
            }

            PrepareParameters();
            RefreshLive();
            BuildPanels(root);
            BuildColumns();
            if (_previewOn)
                ComputeWeights(root);
            LayoutPanels();

            if (_needFit)
            {
                _needFit = false;
                var host = _canvasHost.layout;
                FitView(new Rect(0f, 0f, host.width, host.height));
            }

            ApplyView();

            if (IsRepaint)
                DrawCurves();
            for (var i = 0; i < Panels.Count; i++)
                DrawPanel(Panels[i]);

            FlushEdits();
        }

        /// <summary>
        /// 親カードの子の行から、その子の BlendTree のカードまでをカーブでつなぐ。
        /// 複数の親から参照される（リンクされた）BlendTree は、最初の親からは実線、それ以外の参照元からは点線とリンクのアイコンでつなぐ。
        /// </summary>
        private static void DrawCurves()
        {
            var prevColor = Handles.color;
            var linkIcon = SamirinUi.Icon(SamirinUi.Icons.Linked, "他の場所からも参照されている（リンクされた）BlendTree").image;
            for (var pi = 0; pi < Panels.Count; pi++)
            {
                var parent = Panels[pi];
                var kids = GetKids(parent.Tree);
                for (var i = 0; i < kids.Length; i++)
                {
                    if (!(kids[i].motion is BlendTree sub) || !PanelIndexById.TryGetValue(sub.GetInstanceID(), out var ti))
                        continue;
                    var p = Panels[ti];
                    var isLink = !(p.ParentIndex == pi && p.ParentRow == i);

                    var rowY = parent.Rect.y + RowsOffset(parent.Tree) + i * ChildRowH + ChildRowH * 0.5f;
                    var s = new Vector2(parent.Rect.xMax - 3f, rowY);
                    var t = new Vector2(p.Rect.x + 3f, p.Rect.y + PanelHeadH * 0.5f);
                    var dx = Mathf.Max(30f, Mathf.Abs(t.x - s.x) * 0.5f);
                    var color = p.Color;
                    if (_previewOn && IncomingWeights.TryGetValue(p.Tree.GetInstanceID(), out var incoming))
                        color.a = 0.35f + 0.65f * Mathf.Clamp01(incoming);

                    var s2 = s + Vector2.right * dx;
                    var t2 = t - Vector2.right * dx;
                    if (!isLink)
                    {
                        Handles.DrawBezier(s, t, s2, t2, color, null, 3f);
                    }
                    else
                    {
                        // 点線（短い区間を 1 つおきに描く）
                        var pts = Handles.MakeBezierPoints(s, t, s2, t2, 40);
                        Handles.color = color;
                        for (var k = 0; k + 1 < pts.Length; k += 2)
                            Handles.DrawAAPolyLine(3f, pts[k], pts[k + 1]);
                        if (linkIcon != null)
                        {
                            var mid = pts[pts.Length / 2];
                            EditorGUI.DrawRect(new Rect(mid.x - 9f, mid.y - 9f, 18f, 18f), new Color(0.12f, 0.12f, 0.12f, 0.9f));
                            GUI.DrawTexture(new Rect(mid.x - 7f, mid.y - 7f, 14f, 14f), linkIcon, ScaleMode.ScaleToFit);
                        }
                    }

                    Handles.color = color;
                    Handles.DrawSolidDisc(s, Vector3.forward, 4f);
                    Handles.DrawSolidDisc(t, Vector3.forward, 4f);
                }
            }

            Handles.color = prevColor;
        }

        private static void DrawStrip(Rect r, BlendTree root)
        {
            if (IsRepaint)
                EditorGUI.DrawRect(r, Tint(StripColor, 0.85f));

            const float bw = 22f;
            const float bh = 18f;
            var by = r.y + (r.height - bh) * 0.5f;
            var x = r.xMax - 4f;

            // 表示の切替と列の選択は下部バーにあるので、ここには置かない
            x -= bw;
            var previewRect = new Rect(x, by, bw, bh);
            if (_previewOn && IsRepaint)
                EditorGUI.DrawRect(previewRect, SelectedColor);
            if (SamirinUi.IconButton(previewRect, SamirinUi.Icons.Visible, "パラメーターのプレビュー（スライダーと重みの表示）を切り替える", "重"))
                _previewOn = !_previewOn;

            x -= bw + 2f;
            using (new EditorGUI.DisabledScope(!_previewOn))
            {
                if (SamirinUi.IconButton(new Rect(x, by, bw, bh), SamirinUi.Icons.Refresh, "プレビュー用のパラメーター値をコントローラーの既定値に戻す", "↺"))
                    ParamValues.Clear();
            }

            x -= bw + 8f;
            if (SamirinUi.IconButton(new Rect(x, by, bw, bh), SamirinUi.Icons.Zoom, "全体が見えるよう表示を合わせる\nホイール: ズーム / 中ボタン・Alt+ドラッグ・背景ドラッグ: パン / Shift+ホイール: 横パン\nAlt+クリック: カードの色を変更", "全"))
            {
                _needFit = true;
                _fitMinZoom = ZoomMin;
            }

            x -= bw + 8f;
            if (SamirinUi.IconButton(new Rect(x, by, bw, bh), SamirinUi.Icons.FallClose, "入れ子の BlendTree のカードをすべて閉じる", "▶"))
                SetCollapsed(SubtreeIds(root, includeRoot: false), true);

            x -= bw + 2f;
            if (SamirinUi.IconButton(new Rect(x, by, bw, bh), SamirinUi.Icons.FallOpen, "入れ子の BlendTree のカードをすべて開く", "▼"))
                ClearCollapsed();
        }

        // ---- カード（BlendTree ごと）の描画 ----

        private static void DrawPanel(Panel p)
        {
            var tree = p.Tree;
            var e = Event.current;
            // ズーム中は BeginGroup のクリップが拡縮前の座標で効いてしまうので、平行移動だけで原点をずらす
            var saved = GUI.matrix;
            void MoveOrigin(float x) => GUI.matrix = saved * Matrix4x4.Translate(new Vector3(x, p.Rect.y, 0f));

            var cardRect = new Rect(0f, 0f, p.Rect.width, p.Rect.height);
            MoveOrigin(p.Rect.x);
            if (IsRepaint)
            {
                // ステートのノードと同じ土台に、同じ内側光彩で色を載せる
                (Selection.activeObject == tree ? _cardOnStyle : _cardStyle).Draw(cardRect, GUIContent.none, false, false, false, false);
                AnimatorNodeGlow.Draw(cardRect, CardGlowColor(tree), 0f);
            }

            MoveOrigin(p.Rect.x + CardSide);
            SelectPanelColumns(tree);
            var y = 0f;
            DrawPanelHead(p, y);
            y += PanelHeadH;

            DrawSettings(tree, y);
            y += SettingsLines(tree) * SettingsRowH;

            DrawColumnHeader(y);
            y += ColHeaderH;

            _rowsTop = y;
            var kids = GetKids(tree);
            if (kids.Length == 0)
                GUI.Label(new Rect(IndexW + ColGap, y, _panelW - IndexW, ChildRowH), "（子なし）ここへ Motion をドロップ、または + で追加", _miniLabel);
            for (var i = 0; i < kids.Length; i++)
                DrawChildRow(p, i, y + i * ChildRowH);

            HandleMotionDrop(new Rect(0f, 0f, _panelW, p.Rect.height), tree, -1);

            // どの部品にも使われなかったクリックは、カードのどこでも BlendTree の選択として扱う
            MoveOrigin(p.Rect.x);
            if (e.type == EventType.MouseDown && e.button == 0 && !e.alt && cardRect.Contains(e.mousePosition))
            {
                Selection.activeObject = tree;
                e.Use();
            }

            GUI.matrix = saved;
        }

        private static int RefCount(int treeId) => Refs.TryGetValue(treeId, out var refs) ? refs.Count : 0;

        private static GUIContent LinkedIconContent(int refCount)
        {
            var tip = $"リンクされた BlendTree（{refCount} か所から参照）";
            return new GUIContent(SamirinUi.Icon(SamirinUi.Icons.Linked, tip).image, tip + "。点線のカーブで参照元とつながっています");
        }

        private static void DrawPanelHead(Panel p, float y)
        {
            var tree = p.Tree;
            var w = _panelW;

            var x = PanelPad;
            if (GUI.Button(new Rect(x, y + 6f, HeadIconW, 16f), new GUIContent(_blendTreeIcon, "Inspector に表示"), GUIStyle.none))
                Selection.activeObject = tree;
            x += HeadIconAdvance;

            // 直下に BlendTree が複数あるとき、子カードをまとめて開閉するフォールアウト。Alt+クリックは TryToggleSubtreeAt が受ける
            if (HasHeadToggle(tree))
            {
                var open = !AreDirectChildBlendTreesCollapsed(tree);
                var newOpen = EditorGUI.Foldout(
                    new Rect(x, y + 5f, ToggleW, ToggleH),
                    open,
                    new GUIContent(string.Empty, "子の BlendTree カードをまとめて開閉\nAlt+クリック: さらに深い入れ子もまとめて開閉"),
                    true);
                if (newOpen != open)
                    SetDirectChildrenCollapsed(tree, collapsed: !newOpen, recursive: Event.current.alt);
                x += ToggleAdvance;
            }

            var rightW = 0f;
            if (p.ParentIndex >= 0)
            {
                var parent = Panels[p.ParentIndex];
                var parentRect = new Rect(w - 78f - PanelPad, y + 5f, 78f, 18f);
                if (GUI.Button(parentRect, new GUIContent("◀ " + parent.Tree.name, "親の BlendTree のカードへ移動"), _miniLabel))
                    ScrollToRect(parent.Rect);
                rightW = 82f;

                if (_previewOn && IncomingWeights.TryGetValue(tree.GetInstanceID(), out var incoming))
                {
                    var wr = new Rect(w - rightW - 40f - PanelPad, y + 6f, 40f, 16f);
                    if (IsRepaint)
                        EditorGUI.DrawRect(wr, Tint(HeatColor(incoming), 0.9f));
                    GUI.Label(wr, new GUIContent(incoming.ToString("0.00"), "このカードが全体に寄与している重み"), _weightStyle);
                    rightW += 44f;
                }
            }

            var refCount = RefCount(tree.GetInstanceID());
            if (refCount > 1)
            {
                GUI.Label(new Rect(w - rightW - 18f - PanelPad, y + 6f, 16f, 16f), LinkedIconContent(refCount));
                rightW += 20f;
            }

            var nameRect = new Rect(x, y + 4f, Mathf.Max(60f, w - x - rightW - PanelPad), 20f);
            EditorGUI.BeginChangeCheck();
            var newName = EditorGUI.TextField(nameRect, tree.name);
            if (EditorGUI.EndChangeCheck() && newName != tree.name)
                EditTree(tree, "Rename BlendTree", t => t.name = newName);
        }

        private static void DrawColumnHeader(float y)
        {
            if (IsRepaint)
                EditorGUI.DrawRect(new Rect(0f, y, _panelW, ColHeaderH), new Color(0f, 0f, 0f, EditorGUIUtility.isProSkin ? 0.3f : 0.12f));

            var x = 0f;
            GUI.Label(new Rect(x, y, IndexW, ColHeaderH), new GUIContent("#", "行番号。ドラッグで並べ替え、クリックで Inspector に表示"), _headerStyle);
            x += IndexW + ColGap;
            GUI.Label(new Rect(x, y, _motionW, ColHeaderH), "Motion", _headerStyle);
            x += _motionW + ColGap;
            if (_previewOn)
            {
                GUI.Label(new Rect(x, y, WeightW, ColHeaderH), new GUIContent("Weight", "プレビュー用スライダーの値から計算した重み（全体への寄与）"), _headerStyle);
                x += WeightW + ColGap;
            }

            foreach (var col in PanelColumns)
            {
                GUI.Label(new Rect(x, y, col.Width, ColHeaderH), new GUIContent(col.Label, col.Tooltip), _headerStyle);
                x += col.Width + ColGap;
            }
        }

        private static void DrawSettings(BlendTree tree, float y)
        {
            if (IsRepaint)
                EditorGUI.DrawRect(new Rect(0f, y, _panelW, SettingsLines(tree) * SettingsRowH), new Color(0f, 0f, 0f, 0.2f));

            var ry = y + 2f;
            var h = SettingsRowH - 4f;
            var x = PanelPad;
            var type = tree.blendType;
            var kids = GetKids(tree);
            LocalWeights.TryGetValue(tree.GetInstanceID(), out var weights);

            var typeIndex = Mathf.Max(0, Array.IndexOf(TypeValues, type));
            EditorGUI.BeginChangeCheck();
            var newTypeIndex = EditorGUI.Popup(new Rect(x, ry, TypeW, h), typeIndex, TypeLabels);
            if (EditorGUI.EndChangeCheck() && newTypeIndex != typeIndex)
            {
                var newType = TypeValues[newTypeIndex];
                EditTree(tree, "Change BlendTree Type", t =>
                {
                    t.blendType = newType;
                    AnimatorDefaultSetting.ApplyDefaultParamsOnBlendTypeChange(t, type, newType);
                });
            }

            x += TypeW + 4f;

            if (SamirinUi.IconButton(new Rect(x, ry, 18f, h), SamirinUi.Icons.Add, "空の Motion を追加", "+"))
                _pending = () => ModifyChildren(tree, "Add BlendTree Child", list => list.Add(NewChild(tree, null, list.ToArray())));

            if (SamirinUi.IconButton(new Rect(x + 20f, ry, 18f, h), SamirinUi.Icons.BlendTree, "空の BlendTree を追加", "BT"))
                _pending = () => AddEmptyBlendTree(tree);

            x += AddButtonsW;

            if (type == BlendTreeType.Simple1D)
            {
                x = DrawParameterField(x, ry, h, "Param", tree.blendParameter, tree, "Change BlendTree Parameter", (t, v) => t.blendParameter = v);
                if (_previewOn)
                {
                    var sr = new Rect(x, ry, _panelW - x - PanelPad, h);
                    var min = kids.Length > 0 ? kids.Min(k => k.threshold) : 0f;
                    var max = kids.Length > 0 ? kids.Max(k => k.threshold) : 1f;
                    if (sr.width > 40f)
                        DrawValueSlider(sr, tree.blendParameter, min, max, kids, weights, true);
                }

                ry += SettingsRowH;
                x = PanelPad;
                EditorGUI.BeginChangeCheck();
                var auto = EditorGUI.ToggleLeft(new Rect(x, ry, 56f, h),
                    new GUIContent("Auto", "Auto Thresholds: 子の Threshold を自動で割り当てる（オンの間は Threshold 列は編集できません）"),
                    tree.useAutomaticThresholds);
                if (EditorGUI.EndChangeCheck())
                    EditTree(tree, "Change Auto Thresholds", t => t.useAutomaticThresholds = auto);
                x += 60f;

                if (!tree.useAutomaticThresholds)
                {
                    GUI.Label(new Rect(x, ry, 18f, h), "Min", _miniLabel);
                    if (FloatCell(new Rect(x + 18f, ry, 36f, h), tree.minThreshold, out var minT))
                        EditTree(tree, "Change Min Threshold", t => t.minThreshold = minT);
                    x += 58f;
                    GUI.Label(new Rect(x, ry, 20f, h), "Max", _miniLabel);
                    if (FloatCell(new Rect(x + 20f, ry, 36f, h), tree.maxThreshold, out var maxT))
                        EditTree(tree, "Change Max Threshold", t => t.maxThreshold = maxT);
                }
            }
            else if (type == BlendTreeType.Direct)
            {
                DrawNormalizeToggle(tree, new Rect(PanelPad, ry + SettingsRowH, 90f, h));
            }
            else
            {
                // 2D: X / Y のパラメーター欄の右に 2 次元スライダーを置く
                DrawParameterField(PanelPad, ry + SettingsRowH, h, "X", tree.blendParameter, tree, "Change BlendTree Parameter X", (t, v) => t.blendParameter = v);
                DrawParameterField(PanelPad, ry + SettingsRowH * 2f, h, "Y", tree.blendParameterY, tree, "Change BlendTree Parameter Y", (t, v) => t.blendParameterY = v);
                if (_previewOn)
                {
                    var padX = x + 6f;
                    var pad = new Rect(padX, ry, Mathf.Min(PadMaxW, _panelW - padX - PanelPad), SettingsRowH * 3f - 4f);
                    if (pad.width > 40f)
                        DrawPad2D(pad, tree, kids, weights);
                }
            }
        }

        private static float DrawParameterField(
            float x, float y, float h, string label, string current, BlendTree tree, string undoName, Action<BlendTree, string> apply)
        {
            var labelW = label.Length > 1 ? 26f : 12f;
            GUI.Label(new Rect(x, y, labelW, h), label, _miniLabel);
            var picked = AnimatorParameterPickerField.DrawButton(new Rect(x + labelW, y, ParamW, h), current, FloatParams, ResolveParamType);
            if (picked != null && picked != current)
                EditTree(tree, undoName, t => apply(t, picked));
            return x + labelW + ParamW + 4f;
        }

        private static void DrawNormalizeToggle(BlendTree tree, Rect rect)
        {
            using (var so = new SerializedObject(tree))
            {
                var p = so.FindProperty("m_NormalizedBlendValues");
                if (p == null || p.propertyType != SerializedPropertyType.Boolean)
                    return;
                EditorGUI.BeginChangeCheck();
                var v = EditorGUI.ToggleLeft(rect, new GUIContent("Normalize", "Normalize Blend Values: Direct BlendTree の重みの合計を 1 に正規化する"), p.boolValue);
                if (EditorGUI.EndChangeCheck())
                {
                    p.boolValue = v;
                    so.ApplyModifiedProperties();
                    _graphStale = true;
                }
            }
        }

        private static void DrawWeightCell(Rect cell, float total, float local)
        {
            if (IsRepaint)
            {
                EditorGUI.DrawRect(cell, new Color(0f, 0f, 0f, 0.35f));
                if (total > 0.0005f)
                    EditorGUI.DrawRect(new Rect(cell.x, cell.y, cell.width * Mathf.Clamp01(total), cell.height), Tint(HeatColor(total), 0.9f));
            }

            GUI.Label(cell, new GUIContent(total.ToString("0.00"), $"このカード内の重み {local:0.000} / 全体への寄与 {total:0.000}"), _weightStyle);
        }

        private static bool FloatCell(Rect cell, float value, out float result)
        {
            EditorGUI.BeginChangeCheck();
            result = EditorGUI.FloatField(cell, value);
            return EditorGUI.EndChangeCheck();
        }

        private static void DrawChildRow(Panel panel, int i, float y)
        {
            var tree = panel.Tree;
            var treeId = tree.GetInstanceID();
            if (!KidsCache.TryGetValue(treeId, out var kids) || i < 0 || i >= kids.Length)
                return;

            var c = kids[i];
            var changed = false;
            var motion = c.motion;
            var nested = motion as BlendTree;
            var cycle = nested != null && Array.IndexOf(panel.Path, nested.GetInstanceID()) >= 0;
            var rowRect = new Rect(0f, y, _panelW, ChildRowH);
            if (IsRepaint)
            {
                var dragging = _dragMoved && _dragTree == tree;
                if (nested != null && !cycle)
                    EditorGUI.DrawRect(rowRect, Tint(ColorOf(nested), 0.25f));
                else if (i % 2 == 1)
                    EditorGUI.DrawRect(rowRect, StripeColor);
                if (motion != null && Selection.activeObject == motion)
                    EditorGUI.DrawRect(rowRect, SelectedColor);
                if (dragging && i == _dragFrom)
                    EditorGUI.DrawRect(rowRect, new Color(1f, 1f, 1f, 0.12f));
                if (dragging && i == _dragTo && _dragTo != _dragFrom)
                    EditorGUI.DrawRect(new Rect(0f, _dragTo > _dragFrom ? y + ChildRowH - 2f : y, _panelW, 2f), new Color(0.35f, 0.7f, 1f, 1f));
            }

            var ry = y + 1f;
            var h = ChildRowH - 2f;

            HandleRowGrip(new Rect(0f, y, IndexW, ChildRowH), tree, i, kids.Length, motion);

            var x = IndexW + ColGap;
            var motionRect = new Rect(x, ry, _motionW, h);
            if (nested != null && !cycle)
            {
                DrawNestedLink(nested, motionRect);
            }
            else if (cycle)
            {
                GUI.Label(motionRect, new GUIContent("循環参照: " + motion.name, "この BlendTree は自分自身の内側から参照されています"), _miniLabel);
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                var newMotion = EditorGUI.ObjectField(motionRect, motion, typeof(Motion), false) as Motion;
                if (EditorGUI.EndChangeCheck())
                {
                    c.motion = newMotion;
                    changed = true;
                }
            }

            x += _motionW + ColGap;
            if (_previewOn)
            {
                DrawWeightCell(new Rect(x, ry, WeightW, h), WeightOf(TotalWeights, treeId, i), WeightOf(LocalWeights, treeId, i));
                x += WeightW + ColGap;
            }

            foreach (var col in PanelColumns)
            {
                var cell = new Rect(x, ry, col.Width, h);
                x += col.Width + ColGap;
                switch (col.Id)
                {
                    case Column.Threshold:
                        using (new EditorGUI.DisabledScope(tree.useAutomaticThresholds))
                        {
                            if (FloatCell(cell, c.threshold, out var th))
                            {
                                c.threshold = th;
                                changed = true;
                            }
                        }

                        break;
                    case Column.PositionX:
                        if (FloatCell(cell, c.position.x, out var px))
                        {
                            c.position = new Vector2(px, c.position.y);
                            changed = true;
                        }

                        break;
                    case Column.PositionY:
                        if (FloatCell(cell, c.position.y, out var py))
                        {
                            c.position = new Vector2(c.position.x, py);
                            changed = true;
                        }

                        break;
                    case Column.DirectParameter:
                        changed |= DrawDirectParameterCell(cell, ref c);
                        break;
                    case Column.TimeScale:
                        if (FloatCell(cell, c.timeScale, out var ts))
                        {
                            c.timeScale = ts;
                            changed = true;
                        }

                        break;
                    case Column.CycleOffset:
                        if (FloatCell(cell, c.cycleOffset, out var co))
                        {
                            c.cycleOffset = co;
                            changed = true;
                        }

                        break;
                    case Column.Mirror:
                        EditorGUI.BeginChangeCheck();
                        var mirror = EditorGUI.Toggle(new Rect(cell.x + (cell.width - 14f) * 0.5f, cell.y, 14f, cell.height), c.mirror);
                        if (EditorGUI.EndChangeCheck())
                        {
                            c.mirror = mirror;
                            changed = true;
                        }

                        break;
                    case Column.Length:
                        GUI.Label(cell, motion is AnimationClip clip ? clip.length.ToString("0.00") + "s" : "–", _dimStyle);
                        break;
                }
            }

            if (SamirinUi.IconButton(new Rect(x, ry, 20f, h), SamirinUi.Icons.Delete, "この子を削除", "×"))
                _pending = () => ModifyChildren(tree, "Remove BlendTree Child", list => list.RemoveAt(i));

            if (changed)
            {
                kids[i] = c;
                DirtyTrees.Add(tree);
            }

            // フィールドが先にドロップを受けるよう、行全体のドロップ（この行の次へ挿入）は部品を描いた後で処理する
            HandleMotionDrop(rowRect, tree, i);
        }

        /// <summary>行番号。ドラッグで並べ替え、クリックで Motion を Inspector に表示する。</summary>
        private static void HandleRowGrip(Rect grip, BlendTree tree, int i, int rowCount, Motion motion)
        {
            var e = Event.current;
            var gripId = GUIUtility.GetControlID(FocusType.Passive);
            EditorGUIUtility.AddCursorRect(grip, MouseCursor.Pan);
            switch (e.GetTypeForControl(gripId))
            {
                case EventType.MouseDown:
                    if (e.button == 0 && grip.Contains(e.mousePosition))
                    {
                        GUIUtility.hotControl = gripId;
                        _dragTree = tree;
                        _dragFrom = i;
                        _dragTo = i;
                        _dragMoved = false;
                        _dragOrigin = e.mousePosition;
                        e.Use();
                    }

                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == gripId)
                    {
                        if (!_dragMoved && (e.mousePosition - _dragOrigin).sqrMagnitude > 16f)
                            _dragMoved = true;
                        if (_dragMoved)
                            _dragTo = Mathf.Clamp(Mathf.FloorToInt((e.mousePosition.y - _rowsTop) / ChildRowH), 0, rowCount - 1);
                        e.Use();
                        RepaintOverlay();
                    }

                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl == gripId)
                    {
                        GUIUtility.hotControl = 0;
                        e.Use();
                        var from = _dragFrom;
                        var to = _dragTo;
                        var moved = _dragMoved;
                        _dragTree = null;
                        _dragMoved = false;
                        if (!moved)
                        {
                            if (motion != null)
                                Selection.activeObject = motion;
                        }
                        else if (to != from)
                        {
                            _pending = () => ModifyChildren(tree, "Reorder BlendTree Child", list => MoveItem(list, from, to));
                        }

                        RepaintOverlay();
                    }

                    break;
            }

            GUI.Label(grip, new GUIContent(i.ToString(), "ドラッグで並べ替え / クリックで Inspector に表示"), _indexStyle);
        }

        /// <summary>Direct の Parameter 列。テキスト（残り幅）＋選択プルダウン（右揃え）。プレビュー時はさらに右へスライダー。</summary>
        private static bool DrawDirectParameterCell(Rect cell, ref ChildMotion c)
        {
            var changed = false;
            var sliderW = _previewOn ? Mathf.Clamp(cell.width * 0.28f, 36f, 72f) : 0f;
            var editRight = cell.xMax - sliderW - (_previewOn ? 4f : 0f);
            var textW = Mathf.Max(10f, editRight - cell.x - DirectPickerW - 4f);
            var textRect = new Rect(cell.x, cell.y, textW, cell.height);
            var pickerRect = new Rect(textRect.xMax + 4f, cell.y, DirectPickerW, cell.height);

            EditorGUI.BeginChangeCheck();
            var next = SamirinUi.TextFieldMiddleEllipsis(textRect, c.directBlendParameter ?? "");
            if (EditorGUI.EndChangeCheck())
            {
                c.directBlendParameter = next;
                changed = true;
            }

            var picked = AnimatorParameterPickerField.DrawButton(pickerRect, next, FloatParams, ResolveParamType);
            if (picked != null && picked != c.directBlendParameter)
            {
                c.directBlendParameter = picked;
                changed = true;
            }

            if (_previewOn)
                DrawValueSlider(new Rect(editRight + 4f, cell.y, sliderW, cell.height), c.directBlendParameter, 0f, 1f, null, null, false);
            return changed;
        }

        /// <summary>入れ子の BlendTree を持つ子の Motion 欄。子のカードの色を示し、クリックで選択する。</summary>
        private static void DrawNestedLink(BlendTree sub, Rect r)
        {
            var id = sub.GetInstanceID();
            var open = !Collapsed.Contains(id);

            var newOpen = EditorGUI.Foldout(new Rect(r.x, r.y + 1f, ToggleW, ToggleH), open, new GUIContent(string.Empty, "子の BlendTree のカードを開閉\nAlt+クリック: その下の BlendTree もまとめて開閉"), true);
            if (newOpen != open)
                SetCollapsed(new[] { id }, !newOpen);

            if (IsRepaint)
                EditorGUI.DrawRect(new Rect(r.x + ToggleAdvance, r.y + 1f, 5f, r.height - 2f), ColorOf(sub));

            if (GUI.Button(new Rect(r.x + 24f, r.y, 16f, 16f), new GUIContent(_blendTreeIcon, "選択"), GUIStyle.none))
                Selection.activeObject = sub;

            var refCount = RefCount(id);
            var shared = refCount > 1;
            var labelW = Mathf.Max(20f, r.width - 44f - (shared ? 18f : 0f));
            if (shared)
                GUI.Label(new Rect(r.xMax - 17f, r.y + 1f, 16f, 16f), LinkedIconContent(refCount));

            if (GUI.Button(new Rect(r.x + 44f, r.y, labelW, r.height), new GUIContent(sub.name, "クリックで選択"), _miniLabel))
                Selection.activeObject = sub;
        }

        private static void MoveItem(List<ChildMotion> list, int from, int to)
        {
            if (from < 0 || to < 0 || from >= list.Count || to >= list.Count || from == to)
                return;
            var item = list[from];
            list.RemoveAt(from);
            list.Insert(to, item);
        }

        // ---- 編集の反映 ----

        /// <summary>描画中に集めた変更を BlendTree へ書き戻す。構造の変更（追加・削除・並べ替え）は描画後に実行する。</summary>
        private static void FlushEdits()
        {
            var any = false;
            foreach (var tree in DirtyTrees)
            {
                if (tree == null || !KidsCache.TryGetValue(tree.GetInstanceID(), out var kids))
                    continue;
                Undo.RecordObject(tree, "Edit BlendTree Child");
                tree.children = kids;
                EditorUtility.SetDirty(tree);
                any = true;
            }

            DirtyTrees.Clear();

            var pending = _pending;
            _pending = null;
            if (pending != null)
            {
                pending();
                any = true;
            }

            if (any)
            {
                _graphStale = true;
                RepaintOverlay();
            }
        }

        private static void EditTree(BlendTree tree, string undoName, Action<BlendTree> apply)
        {
            if (tree == null)
                return;
            Undo.RecordObject(tree, undoName);
            apply(tree);
            EditorUtility.SetDirty(tree);
            _graphStale = true;
            GUI.changed = true;
        }

        private static void ModifyChildren(BlendTree tree, string undoName, Action<List<ChildMotion>> edit)
        {
            if (tree == null)
                return;
            var list = (tree.children ?? Array.Empty<ChildMotion>()).ToList();
            edit(list);
            Undo.RecordObject(tree, undoName);
            tree.children = list.ToArray();
            EditorUtility.SetDirty(tree);
        }

        private static ChildMotion NewChild(BlendTree tree, Motion motion, ChildMotion[] existing)
        {
            var child = new ChildMotion
            {
                motion = motion,
                timeScale = 1f,
                cycleOffset = 0f,
                mirror = false,
                position = Vector2.zero,
                threshold = 0f,
                directBlendParameter = tree.blendType == BlendTreeType.Direct
                    ? AnimatorDefaultSetting.ResolveDirectBlendParameter(existing)
                    : string.Empty,
            };
            if (tree.blendType == BlendTreeType.Simple1D && existing != null && existing.Length > 0)
                child.threshold = existing.Max(k => k.threshold) + 1f;
            return child;
        }

        private static void AddEmptyBlendTree(BlendTree host)
        {
            if (host == null)
                return;
            if (!AssetDatabase.Contains(host))
            {
                Debug.LogWarning("BlendTree のアセット先が取得できないため、空のBlendTreeを追加できません。");
                return;
            }

            var sub = new BlendTree { name = "New BlendTree", blendType = BlendTreeType.Simple1D };
            AssetDatabase.AddObjectToAsset(sub, host);
            Undo.RegisterCreatedObjectUndo(sub, "Add Empty BlendTree");
            sub.hideFlags = HideFlags.HideInHierarchy | HideFlags.HideInInspector;
            AnimatorDefaultSetting.ApplyDefaultsToBlendTreeFromScript(sub);
            EditorUtility.SetDirty(sub);
            ModifyChildren(host, "Add BlendTree Child", list => list.Add(NewChild(host, sub, list.ToArray())));
        }

        /// <summary>行の上へ Motion（クリップなど）をドロップして、その BlendTree の子に追加する。</summary>
        /// <param name="afterIndex">この位置の次へ挿入する。-1 なら末尾。</param>
        private static void HandleMotionDrop(Rect rect, BlendTree tree, int afterIndex)
        {
            var e = Event.current;
            if (e.type != EventType.DragUpdated && e.type != EventType.DragPerform)
                return;
            if (!rect.Contains(e.mousePosition))
                return;

            var motions = DragAndDrop.objectReferences
                .OfType<Motion>()
                .Where(m => m != null && !(m is BlendTree bt && (bt == tree || ReferencesTree(bt, tree, 0))))
                .ToList();
            if (motions.Count == 0)
                return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Link;
            if (e.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                _pending = () => ModifyChildren(tree, "Add BlendTree Children", list =>
                {
                    var at = afterIndex < 0 ? list.Count : Mathf.Clamp(afterIndex + 1, 0, list.Count);
                    foreach (var m in motions)
                        list.Insert(at++, NewChild(tree, m, list.ToArray()));
                });
            }

            e.Use();
        }

        private static bool ReferencesTree(BlendTree haystack, BlendTree needle, int depth)
        {
            if (haystack == null || needle == null || depth > MaxDepth)
                return false;
            foreach (var c in haystack.children)
            {
                if (c.motion is BlendTree sub && (sub == needle || ReferencesTree(sub, needle, depth + 1)))
                    return true;
            }

            return false;
        }
    }
}
