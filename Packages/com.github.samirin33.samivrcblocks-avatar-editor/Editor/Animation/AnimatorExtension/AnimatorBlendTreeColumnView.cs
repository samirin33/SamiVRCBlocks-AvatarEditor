using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウの BlendTree 表示を、ノードグラフの代わりにカラム状の表で編集できるようにする。
    /// BlendTree ごとに色分けしたエリアを作り、入れ子の BlendTree のエリアは深さごとに右（横スクロール方向）へ並べる。
    /// 各エリアの列（Threshold / Pos / Parameter / Speed など）は表示を切り替えられる。
    /// 表は Animator ウィンドウ右ペインのグラフ領域の上に重ねた IMGUIContainer に描く。
    /// グラフ本体の GUI はズーム / パンの変形（m_GraphUI）と、イベントの転送（Graph レイアウト）に包まれているため、
    /// 同じ階層には置かず、それらの外側（右ペイン直下）に置いてイベントが混ざらないようにしている。
    /// </summary>
    [InitializeOnLoad]
    internal static partial class AnimatorBlendTreeColumnView
    {
        /// <summary>表に出せる列。Motion 列は常に表示する。</summary>
        [Flags]
        internal enum Column
        {
            None = 0,
            Threshold = 1 << 0,
            PositionX = 1 << 1,
            PositionY = 1 << 2,
            DirectParameter = 1 << 3,
            TimeScale = 1 << 4,
            CycleOffset = 1 << 5,
            Mirror = 1 << 6,
            Length = 1 << 7,
        }

        /// <summary>既定で見せる列（Length 以外）。</summary>
        internal const int DefaultColumnMask = 0x7F;

        private struct ColumnInfo
        {
            public Column Id;
            public string Label;
            public string MenuLabel;
            public string Tooltip;
            public float Width;
        }

        private static readonly ColumnInfo[] Columns =
        {
            new ColumnInfo { Id = Column.Threshold, Label = "Thresh", MenuLabel = "Threshold（Simple 1D）", Tooltip = "しきい値（Simple 1D の BlendTree のみ）", Width = 43f },
            new ColumnInfo { Id = Column.PositionX, Label = "Pos X", MenuLabel = "Pos X（2D）", Tooltip = "Position X（2D 系の BlendTree のみ）", Width = 37f },
            new ColumnInfo { Id = Column.PositionY, Label = "Pos Y", MenuLabel = "Pos Y（2D）", Tooltip = "Position Y（2D 系の BlendTree のみ）", Width = 37f },
            new ColumnInfo { Id = Column.DirectParameter, Label = "Parameter", MenuLabel = "Parameter（Direct）", Tooltip = "Direct Blend Parameter（Direct の BlendTree のみ）。左がテキスト、右が選択。プレビュー時はさらに右にスライダー", Width = 200f },
            new ColumnInfo { Id = Column.TimeScale, Label = "Speed", MenuLabel = "Speed（Time Scale）", Tooltip = "Time Scale", Width = 35f },
            new ColumnInfo { Id = Column.CycleOffset, Label = "Offset", MenuLabel = "Offset（Cycle Offset）", Tooltip = "Cycle Offset", Width = 35f },
            new ColumnInfo { Id = Column.Mirror, Label = "Mir", MenuLabel = "Mirror", Tooltip = "Mirror", Width = 28f },
            new ColumnInfo { Id = Column.Length, Label = "Len", MenuLabel = "Length（クリップ長・読み取り専用）", Tooltip = "クリップの長さ（秒）", Width = 34f },
        };

        private static readonly BlendTreeType[] TypeValues =
        {
            BlendTreeType.Simple1D,
            BlendTreeType.SimpleDirectional2D,
            BlendTreeType.FreeformDirectional2D,
            BlendTreeType.FreeformCartesian2D,
            BlendTreeType.Direct,
        };

        private static readonly string[] TypeLabels =
        {
            "1D", "2D Simple Directional", "2D Freeform Directional", "2D Freeform Cartesian", "Direct",
        };

        /// <summary>1 つの BlendTree を受け持つカード。深さごとに右へ、同じ深さは縦に積む。</summary>
        private struct Panel
        {
            public BlendTree Tree;
            public int Level;
            public Color Color;
            public int ParentIndex;
            public int ParentRow;
            public int[] Path;
            public float Height;
            public Rect Rect;
        }

        private const string OverlayName = "SamiVRCBlocksBlendTreeColumnView";
        private const float StripH = 22f;
        private const float ToolbarW = 148f;
        private const float PanelHeadH = 28f;
        private const float SettingsRowH = 22f;
        private const float ColHeaderH = 18f;
        private const float ChildRowH = 20f;
        private const float PanelPad = 6f;
        private const float PanelBottomPad = 14f;
        private const float CardSide = 8f;
        private const float GapX = 44f;
        private const float GapY = 16f;
        private const float IndexW = 22f;
        private const float ActionsW = 22f;
        private const float WeightW = 60f;
        private const float ColGap = 3f;
        private const float MinMotionW = 120f;
        private const float TypeW = 96f;
        private const float ParamW = 96f;
        private const float AddButtonsW = 40f;
        private const float EndPad = 4f;
        private const float HeadIconW = 16f;
        private const float HeadIconAdvance = 20f;
        private const float ToggleW = 14f;
        private const float ToggleH = 16f;
        private const float ToggleAdvance = 16f;
        /// <summary>Direct 列の選択プルダウン幅。テキストは残り幅を使う。</summary>
        private const float DirectPickerW = 72f;
        private const float PadMaxW = 260f;
        private const float ZoomMin = 0.25f;
        private const float ZoomMax = 2f;
        private const int MaxDepth = 24;

        private static VisualElement _overlay;
        private static IMGUIContainer _strip;
        private static VisualElement _canvasHost;
        private static VisualElement _content;
        private static IMGUIContainer _canvasGui;
        private static EditorWindow _overlayTool;
        private static bool _overlayShown;
        private static bool _graphStale;
        private static Vector2 _pan;
        private static float _zoom = 1f;
        private static int _lastRootId;
        private static bool _needFit;
        private static float _fitMinZoom = 0.6f;
        private static bool _previewOn = true;

        private struct SavedView
        {
            public Vector2 Pan;
            public float Zoom;
        }

        /// <summary>BlendTree（ルート）ごとの、最後に見ていたパンとズーム。開き直したときに復元する。</summary>
        private static readonly Dictionary<int, SavedView> SavedViews = new Dictionary<int, SavedView>();

        /// <summary>折りたたまれている入れ子 BlendTree（カードを出さない）。キーは InstanceID。永続化は GlobalObjectId。</summary>
        private static readonly HashSet<int> Collapsed = new HashSet<int>();
        private const string CollapsedSessionKey = "SamiVRCBlocks.BlendTreeColumn.Collapsed";
        private const string CollapsedPathsSessionKey = "SamiVRCBlocks.BlendTreeColumn.CollapsedPaths";
        private static bool _collapsedHydrated;
        private static readonly List<Panel> Panels = new List<Panel>();
        private static readonly List<int> TreePath = new List<int>();
        private static readonly Dictionary<int, Color> ColorById = new Dictionary<int, Color>();
        private static readonly Dictionary<int, int> PanelIndexById = new Dictionary<int, int>();
        /// <summary>BlendTree ごとの参照元（親カードの番号と行）。2 か所以上から参照されていれば共有（リンク）されている。</summary>
        private static readonly Dictionary<int, List<Vector2Int>> Refs = new Dictionary<int, List<Vector2Int>>();
        private static readonly Dictionary<int, ChildMotion[]> KidsCache = new Dictionary<int, ChildMotion[]>();
        private static readonly List<ColumnInfo> VisibleColumns = new List<ColumnInfo>();
        private static readonly List<ColumnInfo> PanelColumns = new List<ColumnInfo>();
        private static float _motionW;
        private static float _panelW;
        private static Vector2 _contentSize;
        private static int _usedMask;
        private static int _maxLevel;
        private static float _neededW;

        static AnimatorBlendTreeColumnView()
        {
            SamiVRCBlocksHarmony.Register(Apply);
            EditorApplication.update += Tick;
            Selection.selectionChanged += RepaintOverlay;
            Undo.undoRedoPerformed += RepaintOverlay;
            AnimatorPersonalSettings.Changed += RepaintOverlay;
            // Play モード出入りで InstanceID が変わる／ドメインリロード後も SessionState から復元する
            EditorApplication.playModeStateChanged += _ => _collapsedHydrated = false;
        }

        // ---- 入れ子カードの開閉（Play モードをまたいで保持） ----

        private static IEnumerable<string> SplitLines(string raw) =>
            string.IsNullOrEmpty(raw) ? Enumerable.Empty<string>() : raw.Split('\n').Where(l => !string.IsNullOrEmpty(l));

        private static void EnsureCollapsedHydrated()
        {
            if (_collapsedHydrated)
                return;
            _collapsedHydrated = true;
            Collapsed.Clear();
            foreach (var line in SplitLines(SessionState.GetString(CollapsedSessionKey, "")))
            {
                if (!GlobalObjectId.TryParse(line, out var gid))
                    continue;
                var obj = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(gid);
                if (obj != null)
                    Collapsed.Add(obj.GetInstanceID());
            }

            // Play 時のマージ後クローンなど、GlobalObjectId では辿れない分は相対パスで補完する
            CollapseRelativePaths(
                AnimatorGraphAccess.CurrentBlendTreeRoot,
                new HashSet<string>(SplitLines(SessionState.GetString(CollapsedPathsSessionKey, "")), StringComparer.Ordinal));
        }

        private static void PersistCollapsed()
        {
            var lines = new List<string>();
            foreach (var id in Collapsed)
            {
                var key = AnimatorPersonalSettings.GetObjectKey(EditorUtility.InstanceIDToObject(id));
                if (!string.IsNullOrEmpty(key))
                    lines.Add(key);
            }

            lines.Sort(StringComparer.Ordinal);
            SessionState.SetString(CollapsedSessionKey, string.Join("\n", lines));

            // マージ後のクローンなど GlobalObjectId が無い / 変わる場合用に、表示中ルートからの相対パスも残す
            var root = AnimatorGraphAccess.CurrentBlendTreeRoot;
            if (root != null)
                SessionState.SetString(CollapsedPathsSessionKey, string.Join("\n", CollectCollapsedRelativePaths(root)));
        }

        /// <summary>表示中ルート配下で折りたたまれている BlendTree を、ルートからの名前パス（"A/B"）で返す。</summary>
        public static List<string> CollectCollapsedRelativePaths(BlendTree root)
        {
            EnsureCollapsedHydrated();
            var result = new List<string>();
            if (root == null)
                return result;
            VisitRelativePaths(root, "", (sub, path) =>
            {
                if (Collapsed.Contains(sub.GetInstanceID()))
                    result.Add(path);
            });
            result.Sort(StringComparer.Ordinal);
            return result;
        }

        /// <summary>相対パス一覧を、指定ルート配下の対応する BlendTree の折りたたみへ適用する（Play 時のマージ後クローン向け）。</summary>
        public static void ApplyCollapsedRelativePaths(BlendTree root, IEnumerable<string> relativePaths)
        {
            if (root == null || relativePaths == null)
                return;
            var set = new HashSet<string>(relativePaths.Where(p => !string.IsNullOrEmpty(p)), StringComparer.Ordinal);
            SessionState.SetString(CollapsedPathsSessionKey, string.Join("\n", set.OrderBy(s => s, StringComparer.Ordinal)));
            // Play モード直後は GlobalObjectId が無効なため、hydrated をやり直しパスから載せ直す
            _collapsedHydrated = false;
            EnsureCollapsedHydrated();
            if (set.Count == 0)
                return;
            CollapseRelativePaths(root, set);
            PersistCollapsed();
            RepaintOverlay();
        }

        private static void VisitRelativePaths(BlendTree tree, string prefix, Action<BlendTree, string> visit)
        {
            foreach (var sub in EnumerateDirectChildBlendTrees(tree))
            {
                var path = string.IsNullOrEmpty(prefix) ? sub.name : prefix + "/" + sub.name;
                visit(sub, path);
                VisitRelativePaths(sub, path, visit);
            }
        }

        private static void CollapseRelativePaths(BlendTree root, HashSet<string> wanted)
        {
            if (root == null || wanted.Count == 0)
                return;
            VisitRelativePaths(root, "", (sub, path) =>
            {
                if (wanted.Contains(path))
                    Collapsed.Add(sub.GetInstanceID());
            });
        }

        private static void SetCollapsed(IEnumerable<int> ids, bool collapsed)
        {
            foreach (var id in ids)
            {
                if (collapsed)
                    Collapsed.Add(id);
                else
                    Collapsed.Remove(id);
            }

            PersistCollapsed();
            RepaintOverlay();
        }

        private static void ClearCollapsed()
        {
            Collapsed.Clear();
            PersistCollapsed();
            RepaintOverlay();
        }

        private static IEnumerable<BlendTree> EnumerateDirectChildBlendTrees(BlendTree tree)
        {
            var seen = new HashSet<int>();
            foreach (var c in GetKids(tree))
            {
                if (c.motion is BlendTree sub && !ReferenceEquals(sub, tree) && seen.Add(sub.GetInstanceID()))
                    yield return sub;
            }
        }

        /// <summary>直下に BlendTree が複数あるときだけ、カード見出しにまとめて開閉するトグルを出す。</summary>
        private static bool HasHeadToggle(BlendTree tree) => EnumerateDirectChildBlendTrees(tree).Count() >= 2;

        private static bool AreDirectChildBlendTreesCollapsed(BlendTree tree)
        {
            var any = false;
            foreach (var sub in EnumerateDirectChildBlendTrees(tree))
            {
                any = true;
                if (!Collapsed.Contains(sub.GetInstanceID()))
                    return false;
            }

            return any;
        }

        /// <summary>直下の子 BlendTree カードをまとめて開閉する。recursive ならその下の入れ子も含める。</summary>
        private static void SetDirectChildrenCollapsed(BlendTree tree, bool collapsed, bool recursive)
        {
            var ids = new HashSet<int>();
            foreach (var sub in EnumerateDirectChildBlendTrees(tree))
            {
                if (recursive)
                    CollectTrees(sub, 0, ids, includeRoot: true);
                else
                    ids.Add(sub.GetInstanceID());
            }

            if (ids.Count > 0)
                SetCollapsed(ids, collapsed);
        }

        private static HashSet<int> SubtreeIds(BlendTree tree, bool includeRoot)
        {
            var ids = new HashSet<int>();
            CollectTrees(tree, 0, ids, includeRoot);
            return ids;
        }

        private static void CollectTrees(BlendTree tree, int depth, HashSet<int> into, bool includeRoot)
        {
            if (tree == null || depth > MaxDepth)
                return;
            if (includeRoot || depth > 0)
                into.Add(tree.GetInstanceID());
            foreach (var c in tree.children)
            {
                if (c.motion is BlendTree sub && sub != tree)
                    CollectTrees(sub, depth + 1, into, includeRoot);
            }
        }

        // ---- Harmony / オーバーレイの管理 ----

        private static bool WantsColumnView =>
            AnimatorExtensionSettings.WindowExtension
            && AnimatorExtensionSettings.BlendTreeColumnView
            && AnimatorGraphAccess.CurrentBlendTreeRoot != null;

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            try
            {
                var type = AnimatorGraphAccess.ToolType;
                var original = type != null ? AccessTools.DeclaredMethod(type, "BlendTreeView") : null;
                if (original == null)
                    throw new MissingMethodException("AnimatorControllerTool", "BlendTreeView");
                harmony.Patch(original, prefix: new HarmonyMethod(AccessTools.Method(typeof(AnimatorBlendTreeColumnView), nameof(BlendTreeViewPrefix))));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] BlendTree カラム表示の patch に失敗しました ({ex.GetType().Name}: {ex.Message})");
            }
        }

        /// <summary>カラム表示中は標準の BlendTree グラフの描画と入力処理を止める（表が上に重なっているため）。</summary>
        private static bool BlendTreeViewPrefix()
        {
            if (_overlayShown && WantsColumnView)
                return false;
            if (_graphStale)
            {
                // 表で中身を変えたあとにグラフへ戻るとき、古いノードを捨てて作り直させる
                _graphStale = false;
                AnimatorGraphAccess.ResetBlendTreeGraph();
            }

            return true;
        }

        private static void Tick()
        {
            var tool = AnimatorGraphAccess.Tool;
            if (tool == null)
            {
                _overlayShown = false;
                return;
            }

            Sync(tool);

            // 再生中に Animator をプレビューしている間は、パラメーターが刻々と変わるので表示を更新し続ける
            if (_overlayShown && Application.isPlaying)
                RepaintOverlay();
        }

        /// <summary>設定や表示中の BlendTree の変化をオーバーレイの表示 / 非表示へ反映する。</summary>
        public static void Sync()
        {
            var tool = AnimatorGraphAccess.Tool;
            if (tool != null)
                Sync(tool);
        }

        private static void Sync(EditorWindow tool)
        {
            if (!WantsColumnView)
            {
                if (_overlayShown && _overlay != null)
                {
                    // レイヤー切替で BT 表示を離れるとき、いまのパン / ズームを根ごとに残し、次回は SavedViews から読み直す
                    FlushCurrentView();
                    _overlay.style.display = DisplayStyle.None;
                    tool.Repaint();
                }

                _overlayShown = false;
                return;
            }

            if (!EnsureOverlay(tool))
            {
                _overlayShown = false;
                return;
            }

            LayoutOverlay();
            if (_overlayShown)
                return;
            _overlayShown = true;
            _overlay.style.display = DisplayStyle.Flex;
            RepaintOverlay();
            tool.Repaint();
        }

        private static void StretchAbsolute(IStyle style)
        {
            style.position = Position.Absolute;
            style.left = 0f;
            style.right = 0f;
            style.top = 0f;
            style.bottom = 0f;
        }

        private static bool EnsureOverlay(EditorWindow tool)
        {
            var right = AnimatorGraphAccess.RightPanel;
            var graph = AnimatorGraphAccess.GraphLayout;
            if (right == null || graph == null)
                return false;
            if (_overlay != null && _overlayTool == tool && _overlay.parent == right)
                return true;

            foreach (var stale in right.Query<VisualElement>(OverlayName).ToList())
                stale.RemoveFromHierarchy();

            // 構成: 上のストリップ / 拡縮・パンするキャンバス（IMGUI を VisualElement の変形で拡縮する）/ 下のプレビュー用スライダー。
            // IMGUI 側で GUI.matrix を拡縮するとクリップが壊れるため、拡縮は UI Toolkit の transform に任せる。
            _overlay = new VisualElement { name = OverlayName, pickingMode = PickingMode.Position };
            _overlay.style.position = Position.Absolute;
            _overlay.style.left = 0f;
            _overlay.style.right = 0f;
            _overlay.style.display = DisplayStyle.None;
            _overlay.style.overflow = Overflow.Hidden;
            _overlay.style.backgroundColor = BackgroundColor;

            _strip = new IMGUIContainer(OnStripGUI) { focusable = true };
            _strip.style.position = Position.Absolute;
            // 上部のヘッダー行は置かず、操作ボタンだけを右上に重ねる
            _strip.style.right = 6f;
            _strip.style.top = 4f;
            _strip.style.width = ToolbarW;
            _strip.style.height = StripH;

            _canvasHost = new VisualElement { pickingMode = PickingMode.Position };
            StretchAbsolute(_canvasHost.style);
            _canvasHost.style.overflow = Overflow.Hidden;
            _canvasHost.RegisterCallback<WheelEvent>(OnHostWheel, TrickleDown.TrickleDown);
            _canvasHost.RegisterCallback<MouseDownEvent>(OnHostMouseDown, TrickleDown.TrickleDown);
            _canvasHost.RegisterCallback<MouseDownEvent>(OnHostMouseDownBackground);
            _canvasHost.RegisterCallback<MouseMoveEvent>(OnHostMouseMove);
            _canvasHost.RegisterCallback<MouseUpEvent>(OnHostMouseUp);

            _content = new VisualElement { pickingMode = PickingMode.Ignore };
            _content.style.position = Position.Absolute;
            _content.style.left = 0f;
            _content.style.top = 0f;
            _content.style.transformOrigin = new TransformOrigin(0f, 0f, 0f);

            _canvasGui = new IMGUIContainer(OnCanvasGUI) { focusable = true };
            StretchAbsolute(_canvasGui.style);
            _content.Add(_canvasGui);
            _canvasHost.Add(_content);

            _overlay.Add(_canvasHost);
            _overlay.Add(_strip);
            right.Add(_overlay);
            _overlayTool = tool;
            _overlayShown = false;
            _lastApplied = default;
            graph.RegisterCallback<GeometryChangedEvent>(_ => LayoutOverlay());
            return true;
        }

        /// <summary>オーバーレイを「Graph」レイアウトと同じ位置・高さに合わせる（ツールバーと下部バーは覆わない）。</summary>
        private static void LayoutOverlay()
        {
            var graph = AnimatorGraphAccess.GraphLayout;
            if (_overlay == null || graph == null)
                return;
            var layout = graph.layout;
            if (float.IsNaN(layout.height) || float.IsNaN(layout.y))
                return;
            _overlay.style.top = layout.y;
            _overlay.style.height = layout.height;
        }

        private static void RepaintOverlay()
        {
            if (!_overlayShown || _overlay == null)
                return;
            _strip?.MarkDirtyRepaint();
            _canvasGui?.MarkDirtyRepaint();
        }

        // ---- ホイール / ドラッグでのズーム・パン ----

        private static bool _panning;
        private static bool _altPending;
        private static Vector2 _altDownPos;

        /// <summary>従来のグラフと同じく、ホイールでズーム（カーソル位置を中心に）、Shift+ホイールで横パン。</summary>
        private static void OnHostWheel(WheelEvent evt)
        {
            var m = _canvasHost.WorldToLocal(evt.mousePosition);
            if (evt.shiftKey)
            {
                _pan.x -= (evt.delta.y + evt.delta.x) * 20f;
            }
            else
            {
                var anchor = (m - _pan) / _zoom;
                _zoom = Mathf.Clamp(_zoom * Mathf.Pow(1.1f, -evt.delta.y / 3f), ZoomMin, ZoomMax);
                _pan = m - anchor * _zoom;
            }

            evt.StopPropagation();
            ApplyView();
        }

        /// <summary>中ボタンドラッグでパンを始める。Alt+左は「クリックなら色の変更、ドラッグならパン」（ステートと同じ操作）。</summary>
        private static void OnHostMouseDown(MouseDownEvent evt)
        {
            if (evt.button == 2)
            {
                BeginPan(evt);
            }
            else if (evt.button == 0 && evt.altKey)
            {
                _altPending = true;
                _altDownPos = evt.mousePosition;
                _canvasHost.CaptureMouse();
                evt.StopPropagation();
            }
        }

        /// <summary>カードの外（背景）での左ドラッグもパンにする。</summary>
        private static void OnHostMouseDownBackground(MouseDownEvent evt)
        {
            if (!_panning && !_altPending && evt.button == 0 && (evt.target == _canvasHost || evt.target == _content))
                BeginPan(evt);
        }

        private static void BeginPan(MouseDownEvent evt)
        {
            _panning = true;
            _canvasHost.CaptureMouse();
            evt.StopPropagation();
        }

        private static void OnHostMouseMove(MouseMoveEvent evt)
        {
            if (_altPending && (evt.mousePosition - _altDownPos).sqrMagnitude > 16f)
            {
                _altPending = false;
                _panning = true;
            }

            if (!_panning)
                return;
            _pan += evt.mouseDelta;
            evt.StopPropagation();
            ApplyView();
        }

        private static void OnHostMouseUp(MouseUpEvent evt)
        {
            if (_altPending)
            {
                _altPending = false;
                _canvasHost.ReleaseMouse();
                evt.StopPropagation();
                // 離すまでのわずかなずれで小さなトグルから外れないよう、押した位置で判定する
                OpenCardColorPicker(_altDownPos);
                return;
            }

            if (!_panning)
                return;
            _panning = false;
            _canvasHost.ReleaseMouse();
            evt.StopPropagation();
        }

        /// <summary>Alt+クリックされたカードの色を、ステートと共通のパレットで変更する。</summary>
        private static void OpenCardColorPicker(Vector2 panelPosition)
        {
            var content = (_canvasHost.WorldToLocal(panelPosition) - _pan) / _zoom;
            foreach (var p in Panels)
            {
                if (!p.Rect.Contains(content))
                    continue;
                if (TryToggleSubtreeAt(p, content))
                    return;
                var tool = AnimatorGraphAccess.Tool;
                if (tool != null)
                    AnimatorColorPickerWindow.ShowForObjects(tool.position.position + panelPosition, new Object[] { p.Tree }, RepaintOverlay);
                return;
            }
        }

        /// <summary>
        /// Alt+クリックがカード見出し、または入れ子の BlendTree の行の開閉トグル上なら、その下の BlendTree も含めてまとめて開閉する。
        /// Alt+クリックはキャンバス側で先に受けるため、トグルの位置はレイアウト定数から求めて判定する。
        /// </summary>
        private static bool TryToggleSubtreeAt(Panel p, Vector2 content)
        {
            var local = content - p.Rect.position - new Vector2(CardSide, 0f);
            if (local.y < PanelHeadH)
            {
                var headToggleX = PanelPad + HeadIconAdvance;
                if (local.x < PanelPad + HeadIconW || local.x >= headToggleX + ToggleAdvance || !HasHeadToggle(p.Tree))
                    return false;
                SetDirectChildrenCollapsed(p.Tree, collapsed: !AreDirectChildBlendTreesCollapsed(p.Tree), recursive: true);
                return true;
            }

            var index = Mathf.FloorToInt((local.y - RowsOffset(p.Tree)) / ChildRowH);
            var kids = GetKids(p.Tree);
            if (index < 0 || index >= kids.Length || !(kids[index].motion is BlendTree sub))
                return false;
            if (Array.IndexOf(p.Path, sub.GetInstanceID()) >= 0)
                return false;

            var toggleX = IndexW + ColGap;
            if (local.x < toggleX || local.x > toggleX + ToggleAdvance)
                return false;

            SetCollapsed(SubtreeIds(sub, includeRoot: true), !Collapsed.Contains(sub.GetInstanceID()));
            return true;
        }

        private struct AppliedView
        {
            public Vector2 Pan;
            public float Zoom;
            public Vector2 Size;
        }

        private static AppliedView _lastApplied;

        private static bool IsValidView(Vector2 pan, float zoom) => !float.IsNaN(zoom) && !float.IsNaN(pan.x) && !float.IsNaN(pan.y);

        /// <summary>パン・ズーム・内容の大きさを VisualElement の変形へ反映する。</summary>
        private static void ApplyView()
        {
            if (_content == null)
                return;
            // 全体表示の確定前（_needFit）は記録しない。確定後の位置だけを BlendTree ごとに覚える
            PersistCurrentView();
            if (_pan == _lastApplied.Pan && _zoom == _lastApplied.Zoom && _contentSize == _lastApplied.Size)
                return;
            _lastApplied = new AppliedView { Pan = _pan, Zoom = _zoom, Size = _contentSize };
            _content.style.width = Mathf.Max(1f, _contentSize.x);
            _content.style.height = Mathf.Max(1f, _contentSize.y);
            _content.style.translate = new Translate(_pan.x, _pan.y);
            _content.style.scale = new Scale(new Vector3(_zoom, _zoom, 1f));
            RepaintOverlay();
        }

        private static void PersistCurrentView()
        {
            if (!_needFit && _lastRootId != 0 && IsValidView(_pan, _zoom))
                SavedViews[_lastRootId] = new SavedView { Pan = _pan, Zoom = _zoom };
        }

        /// <summary>
        /// 表示中ルートのパン / ズームを SavedViews へ書き、<see cref="_lastRootId"/> をクリアする。
        /// レイヤー切替で同じ BT に戻ったとき SavedViews から再適用するために使う。
        /// </summary>
        public static void FlushCurrentView()
        {
            PersistCurrentView();
            _lastRootId = 0;
        }

        private static void FitView(Rect canvas)
        {
            // レイアウト前は大きさが NaN / 0 になるので、確定するまで待つ
            if (!(canvas.width > 8f) || !(canvas.height > 8f))
            {
                _needFit = true;
                return;
            }

            _zoom = Mathf.Clamp(Mathf.Min(canvas.width / Mathf.Max(1f, _contentSize.x), canvas.height / Mathf.Max(1f, _contentSize.y)), _fitMinZoom, 1f);
            _pan = Vector2.zero;
        }

        /// <summary>指定カードが左上に来るよう表示位置を動かす。</summary>
        private static void ScrollToRect(Rect r)
        {
            _pan = new Vector2(24f, 24f) - r.position * _zoom;
            ApplyView();
        }

        // ---- 下部バー（表示切替） ----

        /// <summary>
        /// BlendTree 表示中の下部バー右側（ウィンドウ拡張トグルの左）に、カラム表示の切替と列の選択を描く。
        /// </summary>
        /// <param name="rightEdge">この X より左にコントロールを並べる（拡張/従来トグルの左端）。</param>
        public static void DrawBottomBarControls(Rect nameRect, float rightEdge)
        {
            if (AnimatorGraphAccess.CurrentBlendTreeRoot == null)
                return;

            const float h = 16f;
            var y = nameRect.y + (nameRect.height - h) * 0.5f;
            var menuRect = new Rect(rightEdge - 20f, y, 20f, h);
            var toggleRect = new Rect(menuRect.x - 2f - 24f, y, 24f, h);

            EditorGUI.BeginChangeCheck();
            var on = GUI.Toggle(toggleRect, AnimatorExtensionSettings.BlendTreeColumnView,
                SamirinUi.Icon("d_GridLayoutGroup Icon", "BlendTree をカラム状の表で編集する（オフでノードグラフ表示）", "列"), EditorStyles.miniButton);
            if (EditorGUI.EndChangeCheck())
            {
                AnimatorExtensionSettings.BlendTreeColumnView = on;
                Sync();
                AnimatorGraphAccess.RepaintTool();
            }

            using (new EditorGUI.DisabledScope(!AnimatorExtensionSettings.BlendTreeColumnView))
            {
                if (EditorGUI.DropdownButton(menuRect, new GUIContent(EditorGUIUtility.IconContent("_Popup").image, "表示する列を選ぶ"), FocusType.Passive, EditorStyles.label))
                    ShowColumnMenu(menuRect);
            }
        }

        private static void SetColumnMask(int mask)
        {
            AnimatorExtensionSettings.BlendTreeColumns = mask;
            AnimatorGraphAccess.RepaintTool();
            RepaintOverlay();
        }

        private static void ShowColumnMenu(Rect anchor)
        {
            var menu = new GenericMenu();
            menu.AddDisabledItem(new GUIContent("表示する列（Motion は常に表示）"));
            var mask = AnimatorExtensionSettings.BlendTreeColumns;
            foreach (var info in Columns)
            {
                var bit = (int)info.Id;
                var on = (mask & bit) != 0;
                menu.AddItem(new GUIContent(info.MenuLabel), on, () =>
                {
                    var current = AnimatorExtensionSettings.BlendTreeColumns;
                    SetColumnMask(on ? current & ~bit : current | bit);
                });
            }

            menu.AddSeparator("");
            menu.AddItem(new GUIContent("すべての列を表示"), false, () => SetColumnMask(Columns.Aggregate(0, (m, c) => m | (int)c.Id)));
            menu.AddItem(new GUIContent("既定の列に戻す"), false, () => SetColumnMask(DefaultColumnMask));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent("設定を開く..."), false, () => SettingsService.OpenUserPreferences(AnimatorExtensionSettingsProvider.SettingsPath));
            menu.DropDown(anchor);
        }

        // ---- カードの組み立て ----

        private static ChildMotion[] GetKids(BlendTree tree)
        {
            var id = tree.GetInstanceID();
            if (!KidsCache.TryGetValue(id, out var kids))
            {
                kids = tree.children ?? Array.Empty<ChildMotion>();
                KidsCache[id] = kids;
            }

            return kids;
        }

        private static void BuildPanels(BlendTree root)
        {
            EnsureCollapsedHydrated();
            Panels.Clear();
            KidsCache.Clear();
            PanelIndexById.Clear();
            Refs.Clear();
            TreePath.Clear();
            ColorById.Clear();
            _usedMask = 0;
            _neededW = 0f;
            _maxLevel = 0;
            // 折りたたみに関係なく色が変わらないよう、色は木全体の巡回順で先に決める
            var previous = BaseCardColor;
            var hasPrevious = false;
            AssignColors(root, 0, ref previous, ref hasPrevious);
            AppendTree(root, 0, -1, -1);
        }

        private static void AssignColors(BlendTree tree, int level, ref Color previous, ref bool hasPrevious)
        {
            var id = tree.GetInstanceID();
            if (level > MaxDepth || ColorById.ContainsKey(id))
                return;
            var color = AnimatorPersonalSettings.TryGetObjectColor(tree, out var stored)
                ? stored
                : hasPrevious ? AnimatorNodeGlow.ShiftHue(previous, HueStep) : BaseCardColor;
            ColorById[id] = color;
            previous = color;
            hasPrevious = true;
            foreach (var c in GetKids(tree))
            {
                if (c.motion is BlendTree sub)
                    AssignColors(sub, level + 1, ref previous, ref hasPrevious);
            }
        }

        private static void AppendTree(BlendTree tree, int level, int parentIndex, int parentRow)
        {
            var id = tree.GetInstanceID();
            if (level > MaxDepth || (level > 0 && Collapsed.Contains(id)))
                return;
            // 同じ BlendTree を複数の親が参照している（リンク）場合、カードは最初の 1 枚だけにして、他の参照元からはカーブでつなぐ
            if (PanelIndexById.ContainsKey(id))
                return;

            TreePath.Add(id);
            foreach (var info in Columns)
            {
                if (Applies(info.Id, tree.blendType))
                    _usedMask |= (int)info.Id;
            }

            var kids = GetKids(tree);
            _neededW = Mathf.Max(_neededW, SettingsRowWidth(tree));
            _maxLevel = Mathf.Max(_maxLevel, level);
            var index = Panels.Count;
            PanelIndexById[id] = index;
            Panels.Add(new Panel
            {
                Tree = tree,
                Level = level,
                Color = ColorOf(tree),
                ParentIndex = parentIndex,
                ParentRow = parentRow,
                Path = TreePath.ToArray(),
                Height = RowsOffset(tree) + Mathf.Max(1, kids.Length) * ChildRowH + PanelBottomPad,
            });

            for (var i = 0; i < kids.Length; i++)
            {
                if (!(kids[i].motion is BlendTree sub) || TreePath.Contains(sub.GetInstanceID()))
                    continue;
                var subId = sub.GetInstanceID();
                if (!Refs.TryGetValue(subId, out var refs))
                    Refs[subId] = refs = new List<Vector2Int>();
                refs.Add(new Vector2Int(index, i));
                AppendTree(sub, level + 1, index, i);
            }

            TreePath.RemoveAt(TreePath.Count - 1);
        }

        /// <summary>Motion 列を除いた、そのカードの行が必要とする幅。種類に当てはまらない列（1D の Pos X など）は含めない。</summary>
        private static float FixedWidth(BlendTree tree)
        {
            var w = IndexW + ColGap + ColGap + ActionsW + EndPad;
            if (_previewOn)
                w += WeightW + ColGap;
            foreach (var col in VisibleColumns)
            {
                if (Applies(col.Id, tree.blendType))
                    w += col.Width + ColGap;
            }

            return w;
        }

        /// <summary>これから描くカードの列（種類に当てはまるものだけ）と Motion 列の幅を決める。</summary>
        private static void SelectPanelColumns(BlendTree tree)
        {
            PanelColumns.Clear();
            foreach (var col in VisibleColumns)
            {
                if (Applies(col.Id, tree.blendType))
                    PanelColumns.Add(col);
            }

            _motionW = _panelW - FixedWidth(tree);
        }

        /// <summary>各カードの位置を決める。深さごとに右へ進み、同じ深さのカードは縦に積む（親より上には置かない）。</summary>
        private static void LayoutPanels()
        {
            // カード幅は全カード共通。列はカードの種類ごとに必要なものだけ出すので、いちばん広いカードに合わせる
            _panelW = _neededW + EndPad;
            foreach (var panel in Panels)
                _panelW = Mathf.Max(_panelW, FixedWidth(panel.Tree) + MinMotionW);
            var cardW = _panelW + CardSide * 2f;

            var laneY = new float[_maxLevel + 1];
            for (var i = 0; i < laneY.Length; i++)
                laneY[i] = GapY;

            var maxY = 0f;
            for (var i = 0; i < Panels.Count; i++)
            {
                var p = Panels[i];
                var y = laneY[p.Level];
                if (p.ParentIndex >= 0)
                    y = Mathf.Max(y, Panels[p.ParentIndex].Rect.y);
                p.Rect = new Rect(GapX + p.Level * (cardW + GapX), y, cardW, p.Height);
                laneY[p.Level] = p.Rect.yMax + GapY;
                maxY = Mathf.Max(maxY, laneY[p.Level]);
                Panels[i] = p;
            }

            _contentSize = new Vector2(GapX + (_maxLevel + 1) * (cardW + GapX), maxY);
        }

        /// <summary>設定欄の行数。1D は 2 行（種類 + スライダー / Auto Thresholds）、Direct は 2 行、2D は X・Y の 2 行に種類の行を足した 3 行。</summary>
        private static int SettingsLines(BlendTree tree) =>
            tree.blendType == BlendTreeType.Simple1D || tree.blendType == BlendTreeType.Direct ? 2 : 3;

        /// <summary>カード上端から子の行が始まるまでの高さ（見出し + 設定欄 + 列見出し）。</summary>
        private static float RowsOffset(BlendTree tree) => PanelHeadH + SettingsLines(tree) * SettingsRowH + ColHeaderH;

        /// <summary>設定欄（<see cref="DrawSettings"/>）が左から並べる部品の幅。カードが狭くても部品が切れないようにする。</summary>
        private static float SettingsRowWidth(BlendTree tree)
        {
            var w = PanelPad + TypeW + 4f + AddButtonsW;
            var slider = _previewOn ? 100f : 0f;
            switch (tree.blendType)
            {
                case BlendTreeType.Simple1D:
                    w += 26f + ParamW + 4f + slider;
                    w = Mathf.Max(w, PanelPad + 56f + 4f + 18f + 36f + 4f + 20f + 36f);
                    break;
                case BlendTreeType.Direct:
                    break;
                default:
                    w += 6f + Mathf.Max(slider, 60f);
                    break;
            }

            return w;
        }

        private static void BuildColumns()
        {
            VisibleColumns.Clear();
            var mask = AnimatorExtensionSettings.BlendTreeColumns;
            foreach (var info in Columns)
            {
                // 表に出ているどの BlendTree にも当てはまらない列（1D しかないのに Pos X など）は出さない
                if ((mask & (int)info.Id) != 0 && (_usedMask & (int)info.Id) != 0)
                    VisibleColumns.Add(info);
            }
        }

        private static bool Applies(Column column, BlendTreeType type)
        {
            switch (column)
            {
                case Column.Threshold:
                    return type == BlendTreeType.Simple1D;
                case Column.PositionX:
                case Column.PositionY:
                    return type == BlendTreeType.SimpleDirectional2D
                           || type == BlendTreeType.FreeformDirectional2D
                           || type == BlendTreeType.FreeformCartesian2D;
                case Column.DirectParameter:
                    return type == BlendTreeType.Direct;
                default:
                    return true;
            }
        }
    }
}
