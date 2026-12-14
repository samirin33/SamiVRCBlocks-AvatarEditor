using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterPathUtil;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// "Param/Hoge" のような '/' 区切りのパラメーター名を、Mac Finder のカラム表示のように横へ階層を辿って選ぶポップアップ。
    /// 開いた直後から検索欄にフォーカスがあり、文字入力で全階層を絞り込める。
    /// </summary>
    internal sealed class AnimatorParameterColumnPicker : PopupWindowContent
    {
        private const float ColumnWidth = 180f;
        private const float RowHeight = 18f;
        private const float SearchHeight = 22f;
        private const float FooterHeight = 18f;
        private const string SearchControlName = "SBAnimatorParameterPickerSearch";

        private sealed class FolderNode
        {
            public string Name;
            public string Path;
            public readonly List<FolderNode> Folders = new List<FolderNode>();
            public readonly List<string> Items = new List<string>();
            public int Count => Folders.Count + Items.Count;
        }

        private readonly FolderNode _root = new FolderNode { Name = "", Path = "" };
        private readonly List<string> _allNames;
        private readonly Func<string, AnimatorControllerParameterType?> _typeOf;
        private readonly Action<string> _onPicked;
        private readonly float _minWidth;

        private readonly List<int> _highlight = new List<int>();
        private readonly List<Vector2> _columnScroll = new List<Vector2>();
        private int _activeColumn;
        private Vector2 _scroll;
        private int _lastColumnCount;

        private string _search = "";
        private readonly List<string> _results = new List<string>();
        private int _resultIndex;
        private Vector2 _resultScroll;
        private bool _focusRequested = true;
        private bool _scrollToHighlight = true;

        private static GUIStyle _rowStyle;
        private static GUIStyle _typeStyle;
        private static GUIStyle _pathStyle;
        private static GUIContent _folderIcon;
        private static readonly GUIContent TempContent = new GUIContent();

        public AnimatorParameterColumnPicker(
            IReadOnlyList<string> names,
            string current,
            Func<string, AnimatorControllerParameterType?> typeOf,
            Action<string> onPicked,
            float minWidth)
        {
            _allNames = names?.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList() ?? new List<string>();
            _typeOf = typeOf;
            _onPicked = onPicked;
            _minWidth = minWidth;
            foreach (var n in _allNames)
                AddToTree(n);
            InitHighlightFromCurrent(current);
        }

        public override Vector2 GetWindowSize()
        {
            return new Vector2(Mathf.Max(_minWidth, ColumnWidth * 3f + 4f), 340f);
        }

        public override void OnOpen()
        {
            editorWindow.wantsMouseMove = true;
        }

        private void AddToTree(string fullName)
        {
            var segments = fullName.Split('/');
            var node = _root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var seg = segments[i];
                var child = node.Folders.FirstOrDefault(f => f.Name == seg);
                if (child == null)
                {
                    child = new FolderNode { Name = seg, Path = Combine(node.Path, seg) };
                    node.Folders.Add(child);
                }

                node = child;
            }

            node.Items.Add(fullName);
        }

        private void InitHighlightFromCurrent(string current)
        {
            _highlight.Clear();
            _highlight.Add(_root.Count > 0 ? 0 : -1);
            _activeColumn = 0;
            if (string.IsNullOrEmpty(current) || !_allNames.Contains(current))
                return;

            var segments = current.Split('/');
            var node = _root;
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var fi = node.Folders.FindIndex(f => f.Name == segments[i]);
                if (fi < 0)
                    return;
                _highlight[i] = fi;
                _highlight.Add(0);
                node = node.Folders[fi];
            }

            var ii = node.Items.IndexOf(current);
            _highlight[_highlight.Count - 1] = ii >= 0 ? node.Folders.Count + ii : 0;
            _activeColumn = _highlight.Count - 1;
        }

        /// <summary>各カラムの表示フォルダ。前のカラムでフォルダがハイライトされている限り右へ続く（Finder と同じ）。</summary>
        private List<FolderNode> BuildColumns()
        {
            var columns = new List<FolderNode> { _root };
            var node = _root;
            for (var i = 0; ; i++)
            {
                // 新しく開いたカラムは未選択（先頭がフォルダでも連鎖的に開かない）
                if (i >= _highlight.Count)
                    _highlight.Add(-1);
                var h = _highlight[i];
                if (h < 0 || h >= node.Folders.Count)
                    break;
                node = node.Folders[h];
                columns.Add(node);
            }

            if (_highlight.Count > columns.Count)
                _highlight.RemoveRange(columns.Count, _highlight.Count - columns.Count);
            while (_columnScroll.Count < columns.Count)
                _columnScroll.Add(Vector2.zero);
            _activeColumn = Mathf.Clamp(_activeColumn, 0, columns.Count - 1);
            return columns;
        }

        public override void OnGUI(Rect rect)
        {
            EnsureStyles();
            var columns = BuildColumns();
            HandleKeyboard(columns);
            if (editorWindow == null)
                return;

            var searchRect = new Rect(rect.x + 4f, rect.y + 3f, rect.width - 8f, SearchHeight - 4f);
            GUI.SetNextControlName(SearchControlName);
            EditorGUI.BeginChangeCheck();
            var nextSearch = EditorGUI.TextField(searchRect, _search, EditorStyles.toolbarSearchField);
            if (EditorGUI.EndChangeCheck())
            {
                _search = nextSearch ?? "";
                RebuildResults();
            }

            if (_focusRequested)
            {
                EditorGUI.FocusTextInControl(SearchControlName);
                if (Event.current.type == EventType.Repaint)
                    _focusRequested = false;
            }

            var bodyRect = new Rect(rect.x, rect.y + SearchHeight, rect.width, rect.height - SearchHeight - FooterHeight);
            var footer = _search.Length > 0 ? DrawResults(bodyRect) : DrawColumns(bodyRect, columns);

            var footerRect = new Rect(rect.x + 4f, rect.yMax - FooterHeight, rect.width - 8f, FooterHeight);
            GUI.Label(footerRect, SamirinUi.EllipsizeMiddle(footer ?? "", _pathStyle, footerRect.width), _pathStyle);

            if (Event.current.type == EventType.MouseMove)
                editorWindow.Repaint();
        }

        private string DrawColumns(Rect bodyRect, List<FolderNode> columns)
        {
            if (_root.Count == 0)
            {
                GUI.Label(bodyRect, "パラメーターがありません", EditorStyles.centeredGreyMiniLabel);
                return "";
            }

            var contentWidth = Mathf.Max(bodyRect.width, columns.Count * ColumnWidth);
            var hasHScroll = contentWidth > bodyRect.width;
            var columnHeight = bodyRect.height - (hasHScroll ? GUI.skin.horizontalScrollbar.fixedHeight : 0f);

            if (columns.Count != _lastColumnCount || _scrollToHighlight)
            {
                // アクティブカラムと、その右に開いたカラムが見えるように横スクロールを合わせる
                var wantRight = Mathf.Min(columns.Count, _activeColumn + 2) * ColumnWidth;
                var wantLeft = _activeColumn * ColumnWidth;
                if (wantRight - _scroll.x > bodyRect.width)
                    _scroll.x = wantRight - bodyRect.width;
                if (wantLeft < _scroll.x)
                    _scroll.x = wantLeft;
                _scroll.x = Mathf.Clamp(_scroll.x, 0f, Mathf.Max(0f, contentWidth - bodyRect.width));
                _lastColumnCount = columns.Count;
            }

            _scroll = GUI.BeginScrollView(bodyRect, _scroll, new Rect(0f, 0f, contentWidth, columnHeight), hasHScroll, false);
            string footer = null;
            for (var c = 0; c < columns.Count; c++)
            {
                var colRect = new Rect(c * ColumnWidth, 0f, ColumnWidth, columnHeight);
                var f = DrawColumn(colRect, c, columns[c]);
                if (c == _activeColumn)
                    footer = f;
                if (Event.current.type == EventType.Repaint)
                    EditorGUI.DrawRect(new Rect(colRect.xMax - 1f, colRect.y, 1f, colRect.height), new Color(0f, 0f, 0f, 0.35f));
            }

            GUI.EndScrollView();
            return footer;
        }

        private string DrawColumn(Rect colRect, int columnIndex, FolderNode folder)
        {
            var count = folder.Count;
            var viewRect = new Rect(0f, 0f, colRect.width - 14f, count * RowHeight);
            var highlight = _highlight[columnIndex];

            if (_scrollToHighlight && highlight >= 0)
            {
                var sc = _columnScroll[columnIndex];
                sc.y = ScrollToRow(sc.y, highlight, colRect.height);
                _columnScroll[columnIndex] = sc;
            }

            _columnScroll[columnIndex] = GUI.BeginScrollView(colRect, _columnScroll[columnIndex], viewRect, false, false);
            string footer = null;
            var e = Event.current;
            for (var i = 0; i < count; i++)
            {
                var row = new Rect(0f, i * RowHeight, viewRect.width, RowHeight);
                var isFolder = i < folder.Folders.Count;
                var fullName = isFolder ? folder.Folders[i].Path : folder.Items[i - folder.Folders.Count];
                var label = isFolder ? folder.Folders[i].Name : GetLeaf(fullName);
                var isHighlighted = i == highlight;

                if (e.type == EventType.Repaint)
                {
                    if (!isFolder)
                        DrawTypeGradient(row, fullName);
                    DrawRowBackground(row, isHighlighted, columnIndex == _activeColumn, e.mousePosition);

                    var iconRect = new Rect(row.x + 3f, row.y + 1f, 16f, 16f);
                    if (isFolder)
                    {
                        GUI.DrawTexture(iconRect, _folderIcon.image, ScaleMode.ScaleToFit);
                        GUI.Label(new Rect(row.xMax - 14f, row.y, 12f, row.height), "▶", _typeStyle);
                    }
                    else
                    {
                        DrawTypeBadge(iconRect, fullName);
                    }

                    var nameRect = new Rect(row.x + 22f, row.y, row.width - 38f, row.height);
                    TempContent.text = SamirinUi.EllipsizeMiddle(label, _rowStyle, nameRect.width);
                    _rowStyle.Draw(nameRect, TempContent, false, false, isHighlighted, false);
                }

                if (e.type == EventType.MouseDown && e.button == 0 && row.Contains(e.mousePosition))
                {
                    if (isFolder)
                    {
                        _highlight[columnIndex] = i;
                        _activeColumn = columnIndex;
                        TruncateAfter(columnIndex);
                        _scrollToHighlight = true;
                    }
                    else
                    {
                        Pick(fullName);
                    }

                    e.Use();
                    GUIUtility.ExitGUI();
                }

                if (isHighlighted)
                    footer = isFolder ? fullName + "/" : DescribeItem(fullName);
            }

            GUI.EndScrollView();
            if (e.type == EventType.Repaint && columnIndex == _highlight.Count - 1)
                _scrollToHighlight = false;
            return footer;
        }

        private string DrawResults(Rect bodyRect)
        {
            if (_results.Count == 0)
            {
                GUI.Label(bodyRect, "一致するパラメーターがありません", EditorStyles.centeredGreyMiniLabel);
                return "";
            }

            var viewRect = new Rect(0f, 0f, bodyRect.width - 14f, _results.Count * RowHeight);
            var e = Event.current;
            if (_scrollToHighlight)
            {
                _resultScroll.y = ScrollToRow(_resultScroll.y, _resultIndex, bodyRect.height);
                if (e.type == EventType.Repaint)
                    _scrollToHighlight = false;
            }

            _resultScroll = GUI.BeginScrollView(bodyRect, _resultScroll, viewRect, false, false);
            for (var i = 0; i < _results.Count; i++)
            {
                var row = new Rect(0f, i * RowHeight, viewRect.width, RowHeight);
                var name = _results[i];
                if (e.type == EventType.Repaint)
                {
                    DrawTypeGradient(row, name);
                    DrawRowBackground(row, i == _resultIndex, true, e.mousePosition);
                    DrawTypeBadge(new Rect(row.x + 3f, row.y + 1f, 16f, 16f), name);
                    var leaf = GetLeaf(name);
                    TempContent.text = leaf;
                    var leafWidth = _rowStyle.CalcSize(TempContent).x;
                    var folderPath = GetFolderPath(name);
                    var maxLeafWidth = folderPath.Length > 0
                        ? Mathf.Max(24f, row.width - 34f - 40f)
                        : row.width - 34f;
                    if (leafWidth > maxLeafWidth)
                    {
                        leaf = SamirinUi.EllipsizeMiddle(leaf, _rowStyle, maxLeafWidth);
                        TempContent.text = leaf;
                        leafWidth = _rowStyle.CalcSize(TempContent).x;
                    }

                    _rowStyle.Draw(new Rect(row.x + 22f, row.y, leafWidth + 4f, row.height), TempContent, false, false, i == _resultIndex, false);
                    if (folderPath.Length > 0)
                    {
                        var pathRect = new Rect(row.x + 30f + leafWidth, row.y, row.width - leafWidth - 34f, row.height);
                        GUI.Label(pathRect, SamirinUi.EllipsizeMiddle(folderPath, _pathStyle, pathRect.width), _pathStyle);
                    }
                }

                if (e.type == EventType.MouseDown && e.button == 0 && row.Contains(e.mousePosition))
                {
                    Pick(name);
                    e.Use();
                    GUIUtility.ExitGUI();
                }
            }

            GUI.EndScrollView();
            return _resultIndex >= 0 && _resultIndex < _results.Count ? DescribeItem(_results[_resultIndex]) : "";
        }

        private void HandleKeyboard(List<FolderNode> columns)
        {
            var e = Event.current;
            if (e.type != EventType.KeyDown)
                return;

            switch (e.keyCode)
            {
                case KeyCode.Escape:
                    if (_search.Length > 0)
                    {
                        _search = "";
                        RebuildResults();
                    }
                    else
                    {
                        editorWindow.Close();
                    }

                    e.Use();
                    return;
                case KeyCode.Return:
                case KeyCode.KeypadEnter:
                    if (_search.Length > 0)
                    {
                        if (_resultIndex >= 0 && _resultIndex < _results.Count)
                            Pick(_results[_resultIndex]);
                    }
                    else
                    {
                        ActivateHighlighted(columns);
                    }

                    e.Use();
                    return;
                case KeyCode.UpArrow:
                case KeyCode.DownArrow:
                    MoveVertical(columns, e.keyCode == KeyCode.UpArrow ? -1 : 1);
                    e.Use();
                    return;
                case KeyCode.RightArrow:
                    if (_search.Length > 0)
                        return;
                    if (_activeColumn + 1 < columns.Count)
                        EnterNextColumn(columns);
                    e.Use();
                    return;
                case KeyCode.LeftArrow:
                    if (_search.Length > 0)
                        return;
                    if (_activeColumn > 0)
                    {
                        _activeColumn--;
                        _scrollToHighlight = true;
                    }

                    e.Use();
                    return;
            }
        }

        private void MoveVertical(List<FolderNode> columns, int delta)
        {
            _scrollToHighlight = true;
            if (_search.Length > 0)
            {
                if (_results.Count > 0)
                    _resultIndex = Mathf.Clamp(_resultIndex + delta, 0, _results.Count - 1);
                return;
            }

            var folder = columns[_activeColumn];
            if (folder.Count == 0)
                return;
            _highlight[_activeColumn] = Mathf.Clamp(_highlight[_activeColumn] + delta, 0, folder.Count - 1);
            TruncateAfter(_activeColumn);
        }

        private void ActivateHighlighted(List<FolderNode> columns)
        {
            var folder = columns[_activeColumn];
            var h = _highlight[_activeColumn];
            if (h < 0 || h >= folder.Count)
                return;
            if (h >= folder.Folders.Count)
                Pick(folder.Items[h - folder.Folders.Count]);
            else if (_activeColumn + 1 < columns.Count && folder.Folders[h].Count > 0)
                EnterNextColumn(columns);
        }

        /// <summary>右隣のカラムへ移り、未選択なら先頭を選ぶ。</summary>
        private void EnterNextColumn(List<FolderNode> columns)
        {
            _activeColumn++;
            if (_highlight[_activeColumn] < 0 && columns[_activeColumn].Count > 0)
                _highlight[_activeColumn] = 0;
            _scrollToHighlight = true;
        }

        private void TruncateAfter(int columnIndex)
        {
            if (_highlight.Count > columnIndex + 1)
                _highlight.RemoveRange(columnIndex + 1, _highlight.Count - columnIndex - 1);
        }

        private void RebuildResults()
        {
            _results.Clear();
            _resultIndex = 0;
            _resultScroll = Vector2.zero;
            var tokens = SplitSearchTokens(_search);
            if (tokens.Length == 0)
                return;

            var leafHits = new List<string>();
            var otherHits = new List<string>();
            foreach (var n in _allNames)
            {
                if (!MatchesAllTokens(n, tokens))
                    continue;
                if (GetLeaf(n).ToLowerInvariant().StartsWith(tokens[0], StringComparison.Ordinal))
                    leafHits.Add(n);
                else
                    otherHits.Add(n);
            }

            _results.AddRange(leafHits);
            _results.AddRange(otherHits);
        }

        private void Pick(string name)
        {
            _onPicked?.Invoke(name);
            editorWindow.Close();
        }

        private string DescribeItem(string fullName)
        {
            var t = _typeOf?.Invoke(fullName);
            return t.HasValue ? $"{fullName}  ({t.Value})" : fullName;
        }

        private string TypeBadge(string fullName)
        {
            switch (_typeOf?.Invoke(fullName))
            {
                case AnimatorControllerParameterType.Float: return "F";
                case AnimatorControllerParameterType.Int: return "I";
                case AnimatorControllerParameterType.Bool: return "B";
                case AnimatorControllerParameterType.Trigger: return "T";
                default: return "·";
            }
        }

        private void DrawTypeBadge(Rect iconRect, string fullName)
        {
            var type = _typeOf?.Invoke(fullName);
            var prev = GUI.contentColor;
            if (type.HasValue && TryGetParameterTypeColor(type.Value, out var color))
                GUI.contentColor = color;
            GUI.Label(iconRect, TypeBadge(fullName), _typeStyle);
            GUI.contentColor = prev;
        }

        /// <summary>型色をパラメーターリストと同じ右からのグラデーションで描く。</summary>
        private void DrawTypeGradient(Rect row, string fullName)
        {
            var type = _typeOf?.Invoke(fullName);
            if (type.HasValue)
                DrawParameterTypeGradient(row, type.Value);
        }

        /// <summary>行が表示範囲に収まるよう調整した縦スクロール位置。</summary>
        private static float ScrollToRow(float scrollY, int row, float viewHeight)
        {
            var top = row * RowHeight;
            if (top < scrollY)
                return top;
            if (top + RowHeight > scrollY + viewHeight)
                return top + RowHeight - viewHeight;
            return scrollY;
        }

        private static void DrawRowBackground(Rect row, bool highlighted, bool activeColumn, Vector2 mouse)
        {
            if (highlighted)
                EditorGUI.DrawRect(row, activeColumn ? new Color(0.24f, 0.48f, 0.9f, 0.85f) : new Color(0.5f, 0.5f, 0.5f, 0.35f));
            else if (row.Contains(mouse))
                EditorGUI.DrawRect(row, new Color(1f, 1f, 1f, 0.06f));
        }

        private static void EnsureStyles()
        {
            if (_rowStyle != null)
                return;
            _rowStyle = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            _rowStyle.onNormal.textColor = Color.white;
            _typeStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                fontStyle = FontStyle.Bold
            };
            _pathStyle = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
            _folderIcon = FolderIcon;
        }
    }

    /// <summary>
    /// <see cref="AnimatorParameterColumnPicker"/> を開くボタン。選択結果は次の描画で値として返す（Unity の ObjectField と同じ受け渡し方）。
    /// </summary>
    internal static class AnimatorParameterPickerField
    {
        private static readonly int ControlHash = "SBAnimatorParameterPicker".GetHashCode();
        private static readonly Dictionary<int, string> Pending = new Dictionary<int, string>();

        public static string DrawButton(
            Rect rect,
            string current,
            IReadOnlyList<string> options,
            Func<string, AnimatorControllerParameterType?> typeOf)
        {
            var id = GUIUtility.GetControlID(ControlHash, FocusType.Passive, rect);
            string picked = null;
            if (Pending.TryGetValue(id, out var value))
            {
                Pending.Remove(id);
                picked = value;
                GUI.changed = true;
            }

            var hasOptions = options != null && options.Count > 0;
            var fullLabel = !hasOptions ? "(候補なし)" : string.IsNullOrEmpty(current) ? "(選択)" : GetLeaf(current);
            var label = hasOptions && !string.IsNullOrEmpty(current)
                ? SamirinUi.EllipsizeMiddleForPopup(fullLabel, rect.width)
                : fullLabel;
            using (new EditorGUI.DisabledScope(!hasOptions))
            {
                if (EditorGUI.DropdownButton(rect, new GUIContent(label, current), FocusType.Passive, EditorStyles.popup))
                {
                    var owner = EditorWindow.focusedWindow;
                    var capturedId = id;
                    PopupWindow.Show(rect, new AnimatorParameterColumnPicker(options, current, typeOf, v =>
                    {
                        Pending[capturedId] = v;
                        if (owner != null)
                            owner.Repaint();
                    }, rect.width));
                    GUIUtility.ExitGUI();
                }
            }

            return picked;
        }

        public static string DrawButtonLayout(
            string current,
            IReadOnlyList<string> options,
            Func<string, AnimatorControllerParameterType?> typeOf,
            params GUILayoutOption[] layout)
        {
            var rect = GUILayoutUtility.GetRect(GUIContent.none, EditorStyles.popup, layout);
            return DrawButton(rect, current, options, typeOf);
        }

        private static string GetLeaf(string s)
        {
            var i = s.LastIndexOf('/');
            return i < 0 || i >= s.Length - 1 ? s : s.Substring(i + 1);
        }
    }
}
