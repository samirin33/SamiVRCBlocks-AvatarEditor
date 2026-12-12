using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterPathUtil;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorParameterTreeView
    {
        // ---- マウス ----

        private void HandleRowMouseDown(Event e, TreeNode node, bool onFoldout)
        {
            if (e.button == 0)
            {
                var additive = e.control || e.command;
                if (onFoldout)
                {
                    if (e.alt)
                        SetCollapsedRecursive(node, !Collapsed.Contains(node.Path));
                    else
                        ToggleCollapsed(node.Path);
                }
                else if (e.alt)
                {
                    // Alt+クリック: 色付け。選択外の行なら、その行だけを選択して対象にする（選択内なら選択全体が対象）
                    if (!IsSelected(node))
                        Select(node);
                    _altColorNode = node;
                    _altColorScreenPos = GUIUtility.GUIToScreenPoint(e.mousePosition);
                    GUIUtility.hotControl = _treeControlId;
                }
                else if (e.shift)
                {
                    SelectRange(node, additive);
                }
                else if (additive)
                {
                    ToggleSelect(node);
                }
                else
                {
                    var canDrag = _search.Length == 0 && !AnimatorGraphAccess.LiveLink;
                    // 複数選択中の項目を掴んだときは、ドラッグか単なるクリックか分かるまで選択を保つ
                    if (IsSelected(node) && _selection.Count > 1 && e.clickCount < 2 && canDrag)
                    {
                        _pendingClickSelect = node;
                        SetPrimary(node.Path, node.IsFolder);
                    }
                    else
                    {
                        Select(node);
                    }

                    if (e.clickCount == 2)
                    {
                        BeginRename(node);
                    }
                    else if (canDrag)
                    {
                        _dragCandidate = node;
                        _mouseDownPos = e.mousePosition;
                        GUIUtility.hotControl = _treeControlId;
                    }
                }

                GUIUtility.keyboardControl = _treeControlId;
                e.Use();
            }
            else if (e.button == 1)
            {
                if (!IsSelected(node))
                    Select(node);
                GUIUtility.keyboardControl = _treeControlId;
                ShowContextMenu(node);
                e.Use();
            }
        }

        private void HandleBackground(Rect rest)
        {
            var e = Event.current;
            if (e.type != EventType.MouseDown || !rest.Contains(e.mousePosition))
                return;
            if (_renamingPath != null)
                CommitRename();
            GUIUtility.keyboardControl = _treeControlId;
            if (e.button == 0 && (e.control || e.command || e.shift))
            {
                // 修飾キー付きで空白を押しても選択は維持する（誤操作で選択が消えないように）
                e.Use();
                return;
            }

            SelectOnly(null, false);
            if (e.button == 1)
                ShowContextMenu(null);
            e.Use();
        }

        private void HandleDrag(Rect listRect, Rect restRect)
        {
            var e = Event.current;
            if (GUIUtility.hotControl != _treeControlId || _dragCandidate == null)
                return;

            switch (e.type)
            {
                case EventType.MouseDrag:
                    if (!_dragging && (e.mousePosition - _mouseDownPos).sqrMagnitude > 16f)
                        _dragging = true;
                    if (_dragging)
                        UpdateDropTarget(listRect, restRect, e.mousePosition);
                    e.Use();
                    AnimatorGraphAccess.RepaintTool();
                    break;
                case EventType.MouseUp:
                    GUIUtility.hotControl = 0;
                    if (_dragging)
                    {
                        var sources = GetDragSources();
                        var target = _dropTarget;
                        var pos = _dropPosition;
                        var atEnd = _dropAtRootEnd;
                        EditorApplication.delayCall += () => PerformMove(sources, target, pos, atEnd);
                    }
                    else if (_pendingClickSelect != null)
                    {
                        Select(_pendingClickSelect);
                    }

                    ResetDrag();
                    e.Use();
                    AnimatorGraphAccess.RepaintTool();
                    break;
                case EventType.KeyDown when e.keyCode == KeyCode.Escape:
                    GUIUtility.hotControl = 0;
                    ResetDrag();
                    e.Use();
                    break;
            }
        }

        private void ResetDrag()
        {
            _pendingClickSelect = null;
            _dragging = false;
            _dragCandidate = null;
            _dropTarget = null;
        }

        private void UpdateDropTarget(Rect listRect, Rect restRect, Vector2 mouse)
        {
            _dropTarget = null;
            _dropAtRootEnd = false;
            if (mouse.y >= listRect.yMax || restRect.Contains(mouse))
            {
                _dropAtRootEnd = true;
                if (_visibleRows.Count > 0)
                {
                    _dropTarget = _visibleRows[_visibleRows.Count - 1];
                    _dropPosition = DropPosition.After;
                }

                return;
            }

            var index = Mathf.Clamp(Mathf.FloorToInt((mouse.y - listRect.y) / RowHeight), 0, _visibleRows.Count - 1);
            if (index < 0)
                return;
            var node = _visibleRows[index];
            var local = (mouse.y - listRect.y - index * RowHeight) / RowHeight;
            if (node.IsFolder)
                _dropPosition = local < 0.25f ? DropPosition.Before : local > 0.75f ? DropPosition.After : DropPosition.Into;
            else
                _dropPosition = local < 0.5f ? DropPosition.Before : DropPosition.After;
            _dropTarget = node;
        }

        /// <summary>Alt+クリックで MouseDown 時に対象を覚え、MouseUp でピッカーを開く（MouseDown で開くとボタン解放でフォーカスを奪われ即閉じるため）。</summary>
        private void HandleAltColor()
        {
            if (_altColorNode == null)
                return;
            var e = Event.current;
            switch (e.type)
            {
                case EventType.MouseDrag:
                    e.Use();
                    break;
                case EventType.MouseUp:
                    ReleaseAltColor();
                    var screen = _altColorScreenPos;
                    e.Use();
                    EditorApplication.delayCall += () => OpenColorPicker(screen);
                    break;
                case EventType.MouseMove:
                    // MouseUp を受け取れなかった（ウィンドウ外で離した等）場合の後始末
                    ReleaseAltColor();
                    break;
            }
        }

        private void ReleaseAltColor()
        {
            _altColorNode = null;
            if (GUIUtility.hotControl == _treeControlId)
                GUIUtility.hotControl = 0;
        }

        /// <summary>ドラッグ移動の対象。掴んだ項目が選択内なら選択全体（親フォルダごと選択されている項目は除く）、外ならその項目だけ。</summary>
        private List<TreeNode> GetDragSources()
        {
            var result = new List<TreeNode>();
            if (_dragCandidate == null)
                return result;
            if (!IsSelected(_dragCandidate))
            {
                result.Add(_dragCandidate);
                return result;
            }

            foreach (var (path, isFolder) in GetSelectedEntries())
            {
                if (!IsAncestorFolderSelected(path))
                    result.Add(new TreeNode { IsFolder = isFolder, Path = path, Name = GetLeaf(path) });
            }

            return result;
        }

        private bool IsBeingDragged(TreeNode node)
        {
            foreach (var s in GetDragSources())
            {
                if (SameNode(node, s) || s.IsFolder && IsUnderFolder(node.Path, s.Path))
                    return true;
            }

            return false;
        }

        // ---- キーボード ----

        private void HandleKeyboard()
        {
            var e = Event.current;
            if (GUIUtility.keyboardControl != _treeControlId || _renamingPath != null)
                return;

            if (e.type == EventType.ValidateCommand)
            {
                if (e.commandName is "Copy" or "Paste" or "Duplicate" or "Delete" or "SoftDelete" or "Rename" or "SelectAll")
                    e.Use();
                return;
            }

            if (e.type == EventType.ExecuteCommand)
            {
                switch (e.commandName)
                {
                    case "SelectAll": SelectAllVisible(); e.Use(); break;
                    case "Copy": CopySelected(); e.Use(); break;
                    // Ctrl+V: 絶対階層を維持してペースト（相対は Ctrl+Shift+V）
                    case "Paste": DeferAction(() => Paste(ResolveInsertPoint(), preserveAbsolutePath: true)); e.Use(); break;
                    case "Duplicate": DeferAction(DuplicateSelected); e.Use(); break;
                    case "Delete":
                    case "SoftDelete": DeferAction(DeleteSelected); e.Use(); break;
                    case "Rename": BeginRenameSelected(); e.Use(); break;
                }

                return;
            }

            if (e.type != EventType.KeyDown)
                return;

            var index = SelectedRowIndex();
            var ctrlShift = (e.control || e.command) && e.shift && !e.alt;
            switch (e.keyCode)
            {
                case KeyCode.UpArrow:
                    if (_visibleRows.Count > 0)
                        Navigate(_visibleRows[Mathf.Max(0, index - 1)], e.shift);
                    e.Use();
                    break;
                case KeyCode.DownArrow:
                    if (_visibleRows.Count > 0)
                        Navigate(_visibleRows[Mathf.Min(_visibleRows.Count - 1, index + 1)], e.shift);
                    e.Use();
                    break;
                case KeyCode.LeftArrow:
                    if (index >= 0)
                    {
                        var n = _visibleRows[index];
                        if (n.IsFolder && !Collapsed.Contains(n.Path))
                            ToggleCollapsed(n.Path);
                        else if (n.Parent != null && n.Parent != _root)
                            Select(n.Parent);
                    }

                    e.Use();
                    break;
                case KeyCode.RightArrow:
                    if (index >= 0 && _visibleRows[index].IsFolder && Collapsed.Contains(_visibleRows[index].Path))
                        ToggleCollapsed(_visibleRows[index].Path);
                    e.Use();
                    break;
                case KeyCode.F2:
                    BeginRenameSelected();
                    e.Use();
                    break;
                case KeyCode.C when ctrlShift:
                    CopyLeafNamesToClipboard();
                    e.Use();
                    break;
                // Ctrl+Shift+V: 選択階層へ名前のみ（相対）ペースト（絶対は通常の Ctrl+V = ExecuteCommand）
                case KeyCode.V when ctrlShift && Clipboard.Count > 0 && !AnimatorGraphAccess.LiveLink:
                    DeferAction(() => Paste(ResolveInsertPoint(), preserveAbsolutePath: false));
                    e.Use();
                    break;
                case KeyCode.Delete:
                    DeferAction(DeleteSelected);
                    e.Use();
                    break;
            }
        }

        // ---- 選択 ----

        private static string SelKey(bool isFolder, string path) => (isFolder ? "f:" : "p:") + path;
        private static string SelKey(TreeNode node) => SelKey(node.IsFolder, node.Path);
        private static bool IsFolderKey(string key) => key[0] == 'f';
        private static string KeyPath(string key) => key.Substring(2);

        /// <summary>選択中のフォルダ（folders = true）またはパラメーターのパス。</summary>
        private IEnumerable<string> SelectedPaths(bool folders) => _selection.Where(k => IsFolderKey(k) == folders).Select(KeyPath);

        private bool IsSelected(TreeNode node) => node != null && _selection.Contains(SelKey(node));

        private bool IsAncestorFolderSelected(string path)
        {
            for (var f = GetFolderPath(path); f.Length > 0; f = GetFolderPath(f))
            {
                if (_selection.Contains(SelKey(true, f)))
                    return true;
            }

            return false;
        }

        /// <summary>この名前のパラメーターが、直接またはフォルダごと選択されているか。</summary>
        private bool IsParameterSelected(string name) =>
            _selection.Contains(SelKey(false, name)) || IsAncestorFolderSelected(name);

        private int SelectedRowIndex() =>
            _visibleRows.FindIndex(n => n.Path == _selectedPath && n.IsFolder == _selectedIsFolder);

        private void SetPrimary(string path, bool isFolder)
        {
            _selectedPath = path;
            _selectedIsFolder = isFolder;
        }

        /// <summary>最後に操作した項目が選択から外れたとき、残りの選択の先頭へ移す。</summary>
        private void ResetPrimaryToRemaining()
        {
            var rest = GetSelectedEntries();
            SetPrimary(rest.Count > 0 ? rest[0].path : null, rest.Count > 0 && rest[0].isFolder);
        }

        /// <summary>1 項目だけを選択する（null で選択解除）。</summary>
        private void SelectOnly(string path, bool isFolder)
        {
            _selection.Clear();
            SetPrimary(path, path != null && isFolder);
            _anchorKey = null;
            if (path == null)
                return;
            _anchorKey = SelKey(isFolder, path);
            _selection.Add(_anchorKey);
        }

        private void Select(TreeNode node)
        {
            if (_renamingPath != null && (node == null || node.Path != _renamingPath))
                CommitRename();
            SelectOnly(node?.Path, node != null && node.IsFolder);
            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>Ctrl / Cmd+クリック: 1 項目の選択を切り替える。</summary>
        private void ToggleSelect(TreeNode node)
        {
            if (_renamingPath != null)
                CommitRename();
            var key = SelKey(node);
            if (!_selection.Remove(key))
            {
                _selection.Add(key);
                SetPrimary(node.Path, node.IsFolder);
            }
            else if (_selectedPath == node.Path && _selectedIsFolder == node.IsFolder)
            {
                ResetPrimaryToRemaining();
            }

            _anchorKey = key;
            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>Shift+クリック / Shift+矢印: アンカーから対象までの範囲を選択する。additive なら既存の選択に加える。</summary>
        private void SelectRange(TreeNode node, bool additive)
        {
            if (_renamingPath != null)
                CommitRename();
            var anchor = _anchorKey ?? (_selectedPath != null ? SelKey(_selectedIsFolder, _selectedPath) : null);
            var from = anchor == null ? -1 : _visibleRows.FindIndex(n => SelKey(n) == anchor);
            var to = _visibleRows.FindIndex(n => SameNode(n, node));
            if (to < 0)
                return;
            if (from < 0)
                from = to;
            if (!additive)
                _selection.Clear();
            for (var i = Mathf.Min(from, to); i <= Mathf.Max(from, to); i++)
                _selection.Add(SelKey(_visibleRows[i]));
            _anchorKey ??= SelKey(_visibleRows[from]);
            SetPrimary(node.Path, node.IsFolder);
            AnimatorGraphAccess.RepaintTool();
        }

        private void Navigate(TreeNode node, bool extend)
        {
            if (extend)
                SelectRange(node, false);
            else
                Select(node);
        }

        private void SelectAllVisible()
        {
            _selection.Clear();
            foreach (var n in _visibleRows)
                _selection.Add(SelKey(n));
            if (_visibleRows.Count > 0)
            {
                SetPrimary(_visibleRows[0].Path, _visibleRows[0].IsFolder);
                _anchorKey = SelKey(_visibleRows[0]);
            }

            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>存在しなくなった項目（削除・Undo など）を選択から外す。</summary>
        private void PruneSelection(AnimatorControllerParameter[] parameters, Dictionary<string, TreeNode> folders)
        {
            if (_selection.Count == 0)
                return;
            var names = new HashSet<string>(parameters.Select(p => p.name), StringComparer.Ordinal);
            _selection.RemoveWhere(k => IsFolderKey(k) ? !folders.ContainsKey(KeyPath(k)) : !names.Contains(KeyPath(k)));
            if (_selectedPath != null && !_selection.Contains(SelKey(_selectedIsFolder, _selectedPath)))
                ResetPrimaryToRemaining();
        }

        /// <summary>選択項目（最後に操作した項目が先頭）。</summary>
        private List<(string path, bool isFolder)> GetSelectedEntries()
        {
            var result = new List<(string path, bool isFolder)>();
            if (_selectedPath != null && _selection.Contains(SelKey(_selectedIsFolder, _selectedPath)))
                result.Add((_selectedPath, _selectedIsFolder));
            foreach (var key in _selection)
            {
                var entry = (KeyPath(key), IsFolderKey(key));
                if (!result.Contains(entry))
                    result.Add(entry);
            }

            return result;
        }
    }
}
