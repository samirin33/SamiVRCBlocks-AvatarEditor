using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterPathUtil;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウ Parameters 一覧の階層表示。'/' 区切りの名前をフォルダとして疑似的に扱い、
    /// パラメーターとフォルダそれぞれに作成・名前変更・複製・コピー・ペースト・削除・ドラッグ移動を提供する。
    /// フォルダ自体はデータを持たない（空フォルダはこのセッション中だけ保持する）。
    /// </summary>
    internal sealed partial class AnimatorParameterTreeView
    {
        private const float RowHeight = 20f;
        private const float Indent = 14f;
        private const float ValueWidth = 66f;
        private const string RenameControlName = "SBAnimatorParameterRename";
        private static readonly int TreeControlHash = "SBAnimatorParameterTree".GetHashCode();

        private static readonly MethodInfo RenameParameterMethod =
            AccessTools.Method(typeof(AnimatorController), "RenameParameter", new[] { typeof(string), typeof(string) });
        private static readonly MethodInfo IndexOfParameterMethod =
            AccessTools.Method(typeof(AnimatorController), "IndexOfParameter", new[] { typeof(string) });
        private static readonly MethodInfo CollectObjectsUsingParameterMethod =
            AccessTools.Method(typeof(AnimatorController), "CollectObjectsUsingParameter", new[] { typeof(string) });
        private static readonly FieldInfo UndoHandlerField =
            AccessTools.Field(typeof(AnimatorController), "undoHandler");
        private static readonly PropertyInfo UndoHandlerPushUndoProp =
            UndoHandlerField != null ? AccessTools.Property(UndoHandlerField.FieldType, "pushUndo") : null;

        private sealed class TreeNode
        {
            public bool IsFolder;
            public string Path;
            public string Name;
            public int Depth;
            public AnimatorControllerParameter Parameter;
            public TreeNode Parent;
            public readonly List<TreeNode> Children = new List<TreeNode>();
            public int ParameterCount;
        }

        private enum DropPosition { Before, Into, After }

        [Serializable]
        private sealed class ClipboardEntry
        {
            /// <summary>コピー元のフルパス（絶対階層）。</summary>
            public string absoluteName;
            public AnimatorControllerParameterType type;
            public float defaultFloat;
            public int defaultInt;
            public bool defaultBool;

            public static ClipboardEntry From(AnimatorControllerParameter p) => new ClipboardEntry
            {
                absoluteName = p.name,
                type = p.type,
                defaultFloat = p.defaultFloat,
                defaultInt = p.defaultInt,
                defaultBool = p.defaultBool
            };

            public AnimatorControllerParameter ToParameter(string name) => new AnimatorControllerParameter
            {
                name = name,
                type = type,
                defaultFloat = defaultFloat,
                defaultInt = defaultInt,
                defaultBool = defaultBool
            };
        }

        private struct InsertPoint
        {
            public string Folder;
            /// <summary>この名前のパラメーターの直後へ挿入する。null ならフォルダ末尾。</summary>
            public string AfterName;
        }

        private static readonly List<ClipboardEntry> Clipboard = new List<ClipboardEntry>();
        /// <summary>コピー時の選択共通親フォルダ。相対ペーストで absoluteName から相対名を作る基準。</summary>
        private static string ClipboardBasePath = "";
        private static readonly Dictionary<int, HashSet<string>> VirtualFoldersByController = new Dictionary<int, HashSet<string>>();
        private static readonly Dictionary<int, HashSet<string>> CollapsedByController = new Dictionary<int, HashSet<string>>();

        private AnimatorController _controller;
        private readonly TreeNode _root = NewRoot();
        private readonly List<TreeNode> _visibleRows = new List<TreeNode>();
        private Vector2 _scroll;
        private string _search = "";
        private HashSet<string> _usedParameterNames = new HashSet<string>(StringComparer.Ordinal);

        // 複数選択。_selectedPath / _selectedIsFolder は最後に操作した項目（名前変更・キー移動の基準）
        private string _selectedPath;
        private bool _selectedIsFolder;
        private readonly HashSet<string> _selection = new HashSet<string>(StringComparer.Ordinal);
        private string _anchorKey;
        private TreeNode _pendingClickSelect;

        // Alt+クリックの色付け（MouseUp で確定する）
        private TreeNode _altColorNode;
        private Vector2 _altColorScreenPos;

        private string _renamingPath;
        private bool _renamingIsFolder;
        private string _renameText;
        private bool _renameFocusPending;

        private int _treeControlId;
        private Vector2 _mouseDownPos;
        private TreeNode _dragCandidate;
        private bool _dragging;
        private TreeNode _dropTarget;
        private DropPosition _dropPosition;
        private bool _dropAtRootEnd;

        private HashSet<string> VirtualFolders => GetSet(VirtualFoldersByController);
        private HashSet<string> Collapsed => GetSet(CollapsedByController);

        private HashSet<string> GetSet(Dictionary<int, HashSet<string>> dict)
        {
            var id = _controller != null ? _controller.GetInstanceID() : 0;
            if (!dict.TryGetValue(id, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                dict[id] = set;
            }

            return set;
        }

        // ---- ツールバー ----

        public void OnToolbarGUI(AnimatorController controller)
        {
            _controller = controller;
            using (new EditorGUI.DisabledScope(controller == null))
            {
                EditorGUI.BeginChangeCheck();
                var s = GUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(60f));
                if (EditorGUI.EndChangeCheck())
                    _search = s ?? "";

                GUILayout.Space(4f);
                var reload = SamirinUi.Icon(SamirinUi.Icons.Refresh, "パラメーター一覧を再読み込み", "↺");
                if (GUILayout.Button(reload, EditorStyles.toolbarButton, GUILayout.Width(28f)))
                    ReloadParameters();

                using (new EditorGUI.DisabledScope(AnimatorGraphAccess.LiveLink))
                {
                    if (GUILayout.Button(EditorGUIUtility.TrIconContent(FolderIconName, "フォルダを追加"), EditorStyles.toolbarButton, GUILayout.Width(28f)))
                    {
                        _search = "";
                        CreateFolder(ResolveInsertPoint().Folder);
                    }

                    var plus = SamirinUi.Icon(SamirinUi.Icons.Add, "パラメーターを追加", "+");
                    var r = GUILayoutUtility.GetRect(plus, EditorStyles.toolbarDropDown, GUILayout.Width(28f));
                    if (EditorGUI.DropdownButton(r, plus, FocusType.Passive, EditorStyles.toolbarDropDown))
                    {
                        _search = "";
                        ShowCreateMenu(r);
                    }
                }
            }
        }

        /// <summary>一覧・使用中判定・Unity 側パラメーター／グラフ／インスペクタのキャッシュを今すぐ捨て直す。</summary>
        public void ReloadParameters()
        {
            _controller = AnimatorGraphAccess.ActiveController;
            InvalidateUsedParameterCache();
            AnimatorGraphAccess.ReloadParameterCaches();
            if (_controller != null)
                RebuildTree();
            else
                AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>未使用パラメーターを確認ダイアログのうえまとめて削除する（Tools メニューから呼ぶ）。</summary>
        public void DeleteUnusedParameters()
        {
            _controller = AnimatorGraphAccess.ActiveController;
            if (_controller == null || AnimatorGraphAccess.LiveLink)
                return;
            RefreshUsedParameterCache();
            var unused = _controller.parameters.Where(p => !_usedParameterNames.Contains(p.name)).ToList();
            if (unused.Count == 0)
            {
                EditorUtility.DisplayDialog("未使用パラメーターの削除", "未使用のパラメーターはありません。", "OK");
                return;
            }

            var message = $"{unused.Count} 個の未使用パラメーターを削除します。\n\n" +
                          AnimatorParameterTypeChanger.BulletList(unused.Select(p => p.name).ToList(), 20);
            if (!EditorUtility.DisplayDialog("未使用パラメーターの削除", message, "削除", "キャンセル"))
                return;

            Undo.RegisterCompleteObjectUndo(_controller, "Remove Unused Parameters");
            RemoveParameters(unused);
        }

        public int CountUnusedParameters()
        {
            _controller = AnimatorGraphAccess.ActiveController;
            if (_controller == null)
                return 0;
            RefreshUsedParameterCache();
            return _controller.parameters.Count(p => !_usedParameterNames.Contains(p.name));
        }

        // ---- 一覧 ----

        public void OnGUI(AnimatorController controller)
        {
            _controller = controller;
            if (controller == null)
                return;
            EnsureStyles();
            _treeControlId = GUIUtility.GetControlID(TreeControlHash, FocusType.Keyboard);

            if (Event.current.type == EventType.Layout || _visibleRows.Count == 0)
                RebuildTree();

            HandleKeyboard();

            UpdateColorKeyPrefixes();
            _scroll = GUILayout.BeginScrollView(_scroll);
            var gapIndex = _dragging ? GetDropGapIndex() : -1;
            var rowCount = _visibleRows.Count + (gapIndex >= 0 ? 1 : 0);
            var listRect = GUILayoutUtility.GetRect(0f, rowCount * RowHeight, GUILayout.ExpandWidth(true));
            // ドロップ先の位置に 1 行分の隙間を空け、移動後の並びをプレビューする（当たり判定は隙間なしの行位置で行う）
            for (var i = 0; i < _visibleRows.Count; i++)
            {
                var shift = gapIndex >= 0 && i >= gapIndex ? RowHeight : 0f;
                DrawRow(new Rect(listRect.x, listRect.y + i * RowHeight + shift, listRect.width, RowHeight), _visibleRows[i], i);
            }

            if (gapIndex >= 0)
                DrawDragGhost(new Rect(listRect.x, listRect.y + gapIndex * RowHeight, listRect.width, RowHeight));

            var restRect = GUILayoutUtility.GetRect(0f, 40f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            if (Event.current.type == EventType.Repaint)
            {
                // 行の下の空白にもゼブラを続ける
                var extra = rowCount;
                for (var y = restRect.y; y < restRect.yMax; y += RowHeight, extra++)
                    DrawZebra(new Rect(restRect.x, y, restRect.width, Mathf.Min(RowHeight, restRect.yMax - y)), extra);
            }

            HandleBackground(restRect);
            HandleDrag(new Rect(listRect.x, listRect.y, listRect.width, _visibleRows.Count * RowHeight), restRect);
            HandleAltColor();
            GUILayout.EndScrollView();
        }

        private void InvalidateUsedParameterCache() => _usedParameterNames.Clear();

        /// <summary>
        /// 使用中パラメーター名を再収集する。遷移編集でも色が変わるよう Layout（RebuildTree）のたびに呼ぶ。
        /// コントローラー規模では 1 回の走査で済むため、パラメーターごとの CollectObjectsUsingParameter より軽い。
        /// </summary>
        private void RefreshUsedParameterCache() =>
            _usedParameterNames = AnimatorParameterUsageFinder.CollectUsedNames(_controller);

        private bool IsParameterUnused(string name) =>
            !string.IsNullOrEmpty(name) && !_usedParameterNames.Contains(name);

        private void RebuildTree()
        {
            _visibleRows.Clear();
            RefreshUsedParameterCache();
            var parameters = _controller.parameters;
            var folders = PopulateTree(_root, parameters);

            var virtualFolders = VirtualFolders;
            virtualFolders.RemoveWhere(v => folders.TryGetValue(v, out var f) && f.ParameterCount > 0);
            foreach (var v in virtualFolders.OrderBy(v => v, StringComparer.Ordinal))
                EnsureFolder(folders, v);

            PruneSelection(parameters, folders);

            if (_search.Length > 0)
            {
                var tokens = SplitSearchTokens(_search);
                foreach (var p in parameters)
                {
                    if (MatchesAllTokens(p.name, tokens))
                        _visibleRows.Add(new TreeNode { IsFolder = false, Path = p.name, Name = p.name, Depth = 0, Parameter = p, Parent = _root });
                }

                return;
            }

            var collapsed = Collapsed;
            void Flatten(TreeNode node)
            {
                foreach (var c in node.Children)
                {
                    _visibleRows.Add(c);
                    if (c.IsFolder && !collapsed.Contains(c.Path))
                        Flatten(c);
                }
            }

            Flatten(_root);
        }

        private static TreeNode NewRoot() => new TreeNode { IsFolder = true, Path = "", Name = "", Depth = -1 };

        /// <summary>root の下へパラメーターを、名前の '/' 区切りから作ったフォルダごとに並べる。戻り値はパス → フォルダ。</summary>
        private static Dictionary<string, TreeNode> PopulateTree(TreeNode root, AnimatorControllerParameter[] parameters)
        {
            root.Children.Clear();
            root.ParameterCount = 0;
            var folders = new Dictionary<string, TreeNode>(StringComparer.Ordinal) { [""] = root };
            foreach (var p in parameters)
            {
                var folder = EnsureFolder(folders, GetFolderPath(p.name));
                folder.Children.Add(new TreeNode
                {
                    IsFolder = false,
                    Path = p.name,
                    Name = GetLeaf(p.name),
                    Depth = folder.Depth + 1,
                    Parameter = p,
                    Parent = folder
                });
                for (var f = folder; f != null; f = f.Parent)
                    f.ParameterCount++;
            }

            return folders;
        }

        private static TreeNode EnsureFolder(Dictionary<string, TreeNode> folders, string path)
        {
            if (folders.TryGetValue(path, out var f))
                return f;
            var parent = EnsureFolder(folders, GetFolderPath(path));
            f = new TreeNode
            {
                IsFolder = true,
                Path = path,
                Name = GetLeaf(path),
                Depth = parent.Depth + 1,
                Parent = parent
            };
            parent.Children.Add(f);
            folders[path] = f;
            return f;
        }

        // 一覧は Layout ごとにノードが作り直されるため、保持しているノードとは参照ではなくパスで同一判定する
        private static bool SameNode(TreeNode a, TreeNode b) => a != null && b != null && a.Path == b.Path && a.IsFolder == b.IsFolder;

        private static bool IsDescendant(TreeNode node, TreeNode ancestor)
        {
            for (var p = node.Parent; p != null; p = p.Parent)
            {
                if (SameNode(p, ancestor))
                    return true;
            }

            return false;
        }

        private static bool IsUnderFolder(string path, string folder) => path.StartsWith(folder + "/", StringComparison.Ordinal);

        // ---- 折りたたみ / 疑似フォルダ ----

        private void ToggleCollapsed(string path)
        {
            var c = Collapsed;
            if (!c.Remove(path))
                c.Add(path);
            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>Alt+クリック：フォルダと配下のフォルダをまとめて開く / 閉じる。</summary>
        private void SetCollapsedRecursive(TreeNode folder, bool collapsed)
        {
            var c = Collapsed;
            void Apply(TreeNode n)
            {
                if (!n.IsFolder)
                    return;
                if (collapsed)
                    c.Add(n.Path);
                else
                    c.Remove(n.Path);
                foreach (var child in n.Children)
                    Apply(child);
            }

            Apply(folder);
            AnimatorGraphAccess.RepaintTool();
        }

        private void ExpandTo(string folder)
        {
            var c = Collapsed;
            for (var f = folder; f.Length > 0; f = GetFolderPath(f))
                c.Remove(f);
        }

        /// <summary>フォルダの名前変更・移動に合わせて、疑似フォルダ・折りたたみ状態・色のキーを移す。</summary>
        private void RemapFolderState(string oldPath, string newPath)
        {
            RemapPathSet(VirtualFolders, oldPath, newPath);
            RemapPathSet(Collapsed, oldPath, newPath);
            RemapFolderColorKeys(oldPath, newPath);
        }

        private static void RemapPathSet(HashSet<string> set, string oldPath, string newPath)
        {
            var moved = set.Where(s => s == oldPath || IsUnderFolder(s, oldPath)).ToList();
            foreach (var m in moved)
            {
                set.Remove(m);
                set.Add(newPath + m.Substring(oldPath.Length));
            }
        }

        private static void DeferAction(Action action)
        {
            EditorApplication.delayCall += () => action();
        }

        internal static void AddItem(GenericMenu menu, string label, bool enabled, GenericMenu.MenuFunction action)
        {
            if (enabled)
                menu.AddItem(new GUIContent(label), false, action);
            else
                menu.AddDisabledItem(new GUIContent(label));
        }
    }
}
