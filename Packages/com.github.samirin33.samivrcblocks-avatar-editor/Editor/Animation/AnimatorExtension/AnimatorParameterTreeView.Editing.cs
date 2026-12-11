using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterPathUtil;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorParameterTreeView
    {
        // ---- 名前変更 ----

        private void BeginRenameSelected()
        {
            var index = SelectedRowIndex();
            if (index >= 0)
                BeginRename(_visibleRows[index]);
        }

        private void BeginRename(TreeNode node)
        {
            if (AnimatorGraphAccess.LiveLink)
                return;
            _renamingPath = node.Path;
            _renamingIsFolder = node.IsFolder;
            _renameText = node.IsFolder || _search.Length == 0 ? node.Name : GetLeaf(node.Path);
            _renameFocusPending = true;
            AnimatorGraphAccess.RepaintTool();
        }

        private void CancelRename()
        {
            _renamingPath = null;
            GUIUtility.keyboardControl = _treeControlId;
            AnimatorGraphAccess.RepaintTool();
        }

        private void CommitRename()
        {
            if (_renamingPath == null)
                return;
            var oldPath = _renamingPath;
            var text = (_renameText ?? "").Trim().Trim('/');
            _renamingPath = null;
            GUIUtility.keyboardControl = _treeControlId;
            if (_controller == null || text.Length == 0)
                return;

            var newPath = Combine(GetFolderPath(oldPath), text);
            if (newPath == oldPath)
                return;

            if (_renamingIsFolder)
                RenameFolder(oldPath, newPath);
            else
                RenameParameterChecked(oldPath, newPath);
            AnimatorGraphAccess.RepaintTool();
        }

        private void RenameParameterChecked(string oldName, string newName)
        {
            if (_controller.parameters.Any(p => p.name == newName))
                newName = _controller.MakeUniqueParameterName(newName);
            RecordUndoForParameters(new[] { oldName }, "Parameter renamed");
            RenameParameterRaw(oldName, newName);
            PersistControllerParameters();
            VrcDynamicsParameterRename.ApplyToScene(oldName, newName);
            SelectOnly(newName, false);
        }

        private void RenameFolder(string oldPath, string newPath)
        {
            var prefix = oldPath + "/";
            var targets = _controller.parameters.Where(p => IsUnderFolder(p.name, oldPath)).Select(p => p.name).ToList();
            var existing = new HashSet<string>(_controller.parameters.Select(p => p.name), StringComparer.Ordinal);
            existing.ExceptWith(targets);
            var conflicts = targets.Select(t => newPath + "/" + t.Substring(prefix.Length)).Where(existing.Contains).ToList();
            if (conflicts.Count > 0)
            {
                EditorUtility.DisplayDialog("フォルダ名の変更",
                    "同じ名前のパラメーターが既にあるため変更できません。\n" + string.Join("\n", conflicts.Take(10)), "OK");
                return;
            }

            var renames = new Dictionary<string, string>(targets.Count, StringComparer.Ordinal);
            RecordUndoForParameters(targets, "Rename Parameter Folder");
            foreach (var t in targets)
            {
                var renamed = newPath + "/" + t.Substring(prefix.Length);
                RenameParameterRaw(t, renamed);
                renames[t] = renamed;
            }

            PersistControllerParameters();
            VrcDynamicsParameterRename.ApplyToScene(renames);
            RemapFolderState(oldPath, newPath);
            SelectOnly(newPath, true);
        }

        /// <summary>
        /// Unity の Parameters 一覧と同じ手順で名前を変える（遷移条件・BlendTree の参照も追従）。
        /// 先にインデックスを取り、RenameParameter（参照更新）の後に配列スロットの名前を書き戻す。
        /// </summary>
        private void RenameParameterRaw(string oldName, string newName)
        {
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || oldName == newName)
                return;

            var idx = IndexOfParameter(oldName);
            RenameParameterMethod?.Invoke(_controller, new object[] { oldName, newName });

            var parameters = _controller.parameters;
            if (idx < 0 || idx >= parameters.Length)
                idx = Array.FindIndex(parameters, p => p.name == oldName || p.name == newName);
            if (idx >= 0)
            {
                parameters[idx].name = newName;
                _controller.parameters = parameters;
            }

            UpdateColorKeyPrefixes();
            AnimatorPersonalSettings.RenameColorKey(ParamColorKey(oldName), ParamColorKey(newName));
            EditorUtility.SetDirty(_controller);
        }

        private int IndexOfParameter(string name)
        {
            if (IndexOfParameterMethod != null)
                return (int)IndexOfParameterMethod.Invoke(_controller, new object[] { name });
            return Array.FindIndex(_controller.parameters, p => p.name == name);
        }

        /// <summary>パラメーター変更をアセットへ確定し、遷移条件・ピッカーなどがすぐ新名・新パラメーターを認識できるようにする。</summary>
        private void PersistControllerParameters()
        {
            if (_controller == null)
                return;
            EditorUtility.SetDirty(_controller);
            AssetDatabase.SaveAssetIfDirty(_controller);
            InvalidateUsedParameterCache();
        }

        /// <summary>パラメーターを参照している遷移・BlendTree 等（Unity 内部の CollectObjectsUsingParameter）。重複は除かない。</summary>
        private List<Object> CollectObjectsUsing(IEnumerable<string> names)
        {
            var result = new List<Object>();
            if (CollectObjectsUsingParameterMethod == null)
                return result;
            foreach (var n in names)
            {
                if (CollectObjectsUsingParameterMethod.Invoke(_controller, new object[] { n }) is Object[] used)
                    result.AddRange(used.Where(o => o != null));
            }

            return result;
        }

        private void RecordUndoForParameters(IEnumerable<string> names, string label)
        {
            var objects = new List<Object> { _controller };
            objects.AddRange(CollectObjectsUsing(names));
            Undo.RegisterCompleteObjectUndo(objects.Distinct().ToArray(), label);
        }

        // ---- 作成 ----

        /// <summary>
        /// 新規作成・ペーストの挿入位置。選択があれば一番下の選択項目の直下（フォルダなら中の末尾）、無ければ最下部。
        /// </summary>
        private InsertPoint ResolveInsertPoint()
        {
            if (_selection.Count == 0)
                return new InsertPoint { Folder = "" };

            // 表示上いちばん下にある選択項目。折りたたみ・検索で見えていない場合は最後に操作した項目を使う
            var bottom = _visibleRows.LastOrDefault(IsSelected);
            var path = bottom?.Path ?? _selectedPath;
            var isFolder = bottom?.IsFolder ?? _selectedIsFolder;
            if (path == null)
                return new InsertPoint { Folder = "" };
            return isFolder
                ? new InsertPoint { Folder = path }
                : new InsertPoint { Folder = GetFolderPath(path), AfterName = path };
        }

        private static int FindInsertIndex(List<AnimatorControllerParameter> list, InsertPoint point)
        {
            if (point.AfterName != null)
            {
                var i = list.FindIndex(p => p.name == point.AfterName);
                if (i >= 0)
                    return i + 1;
            }

            return FindInsertIndexForFolder(list, point.Folder);
        }

        /// <summary>フォルダ内の最後のパラメーターの直後（フォルダが空なら末尾）。</summary>
        private static int FindInsertIndexForFolder(List<AnimatorControllerParameter> list, string folder)
        {
            if (folder.Length == 0)
                return list.Count;
            var last = list.FindLastIndex(p => IsUnderFolder(p.name, folder));
            return last < 0 ? list.Count : last + 1;
        }

        private void ShowCreateMenu(Rect anchor)
        {
            var menu = new GenericMenu();
            // ツールバーの + はパラメーター型のみ（フォルダは左隣のボタン）
            AddCreateItems(menu, "", ResolveInsertPoint(), includeFolder: false);
            menu.DropDown(anchor);
        }

        private void AddCreateItems(GenericMenu menu, string prefix, InsertPoint point, bool includeFolder = true)
        {
            foreach (AnimatorControllerParameterType type in Enum.GetValues(typeof(AnimatorControllerParameterType)))
                menu.AddItem(new GUIContent(prefix + type), false, () => CreateParameter(point, type));

            if (!includeFolder)
                return;
            menu.AddSeparator(prefix);
            menu.AddItem(new GUIContent(prefix + "フォルダ"), false, () => CreateFolder(point.Folder));
        }

        private void CreateParameter(InsertPoint point, AnimatorControllerParameterType type)
        {
            if (_controller == null)
                return;
            var folder = point.Folder;
            Undo.RegisterCompleteObjectUndo(_controller, "Parameter Added");
            var name = _controller.MakeUniqueParameterName(Combine(folder, "New " + type));
            var insertAt = FindInsertIndex(_controller.parameters.ToList(), point);
            AddParametersCommitted(new[] { new AnimatorControllerParameter { name = name, type = type } }, insertAt);
            VirtualFolders.Remove(folder);
            ExpandTo(folder);
            SelectOnly(name, false);
            RebuildTree();
            BeginRename(new TreeNode { Path = name, Name = GetLeaf(name) });
        }

        /// <summary>
        /// 新規パラメーターを <see cref="AnimatorController.AddParameter(AnimatorControllerParameter)"/> で追加し、
        /// 必要なら挿入位置へ並べ替えてからアセットへ保存する。
        /// <c>parameters</c> 配列の直接差し替えだけだと、一覧には出ても遷移条件や Parameter Driver から認識されないことがある。
        /// 呼び出し側で Undo を登録済みなら、AddParameter 内部の追加 Undo は抑止する。
        /// </summary>
        private void AddParametersCommitted(IReadOnlyList<AnimatorControllerParameter> toAdd, int insertAt)
        {
            if (_controller == null || toAdd.Count == 0)
                return;

            WithControllerUndoSuppressed(() =>
            {
                foreach (var p in toAdd)
                    _controller.AddParameter(p);
            });

            var list = _controller.parameters.ToList();
            var appendedStart = Mathf.Max(0, list.Count - toAdd.Count);
            insertAt = Mathf.Clamp(insertAt, 0, appendedStart);
            if (insertAt != appendedStart)
            {
                var added = list.GetRange(appendedStart, toAdd.Count);
                list.RemoveRange(appendedStart, toAdd.Count);
                list.InsertRange(insertAt, added);
                _controller.parameters = list.ToArray();
            }

            PersistControllerParameters();
        }

        /// <summary>
        /// AnimatorController.AddParameter 等が内部で追加する Undo を一時的に止める。
        /// undoHandler は struct のため、Get/Set でフィールドへ書き戻す。
        /// </summary>
        private void WithControllerUndoSuppressed(Action action)
        {
            if (UndoHandlerField == null || UndoHandlerPushUndoProp == null)
            {
                action();
                return;
            }

            var handler = UndoHandlerField.GetValue(_controller);
            var previous = UndoHandlerPushUndoProp.GetValue(handler) is bool b && b;
            try
            {
                UndoHandlerPushUndoProp.SetValue(handler, false);
                UndoHandlerField.SetValue(_controller, handler);
                action();
            }
            finally
            {
                handler = UndoHandlerField.GetValue(_controller);
                UndoHandlerPushUndoProp.SetValue(handler, previous);
                UndoHandlerField.SetValue(_controller, handler);
            }
        }

        private void CreateFolder(string parent)
        {
            var existing = new HashSet<string>(VirtualFolders, StringComparer.Ordinal);
            foreach (var p in _controller.parameters)
            {
                for (var f = GetFolderPath(p.name); f.Length > 0; f = GetFolderPath(f))
                    existing.Add(f);
            }

            var path = Combine(parent, "New Folder");
            for (var i = 1; existing.Contains(path); i++)
                path = Combine(parent, $"New Folder {i}");

            VirtualFolders.Add(path);
            ExpandTo(parent);
            SelectOnly(path, true);
            RebuildTree();
            BeginRename(new TreeNode { IsFolder = true, Path = path, Name = GetLeaf(path) });
        }

        // ---- コンテキストメニュー ----

        private void ShowContextMenu(TreeNode node)
        {
            var menu = new GenericMenu();
            var liveLink = AnimatorGraphAccess.LiveLink;
            var point = ResolveInsertPoint();
            var multi = _selection.Count > 1;
            var canPaste = !liveLink && Clipboard.Count > 0;
            string WithClipboardCount(string label) => Clipboard.Count > 0 ? $"{label}  [{Clipboard.Count}]" : label;

            if (!liveLink)
                AddCreateItems(menu, "新規追加/", point);

            if (node != null)
            {
                AddItem(menu, "名前を変更 (F2)", !liveLink && !multi, BeginRenameSelected);
                AddItem(menu, "複製 (Ctrl+D)", !liveLink, DuplicateSelected);
                AddItem(menu, "コピー (Ctrl+C)", true, CopySelected);
            }

            AddItem(menu, WithClipboardCount("ペースト (Ctrl+V)"), canPaste, () => Paste(point, preserveAbsolutePath: false));
            AddItem(menu, WithClipboardCount("絶対パスでペースト (Ctrl+Shift+V)"), canPaste, () => Paste(point, preserveAbsolutePath: true));

            if (node == null)
            {
                menu.ShowAsContext();
                return;
            }

            AddItem(menu, CopyNameLabel() + " (Ctrl+Shift+C)", CollectCopyNameText().Length > 0, CopyNamesToClipboard);
            menu.AddSeparator("");
            AddItem(menu, "削除 (Delete)", !liveLink, DeleteSelected);
            menu.AddSeparator("");

            var selectedParams = GetSelectedParameters(out _);
            AddItem(menu, "使用箇所を検索", !node.IsFolder && selectedParams.Count == 1, () =>
                AnimatorParameterUsageWindow.Open(_controller, selectedParams[0].name));
            menu.AddSeparator("");

            AddItem(menu, "名前でソート（アルファベット & 数字）", !liveLink && selectedParams.Count >= 2, SortSelectedByName);
            menu.AddSeparator("");

            if (selectedParams.Count > 0)
            {
                var names = selectedParams.Select(p => p.name).ToList();
                foreach (AnimatorControllerParameterType type in Enum.GetValues(typeof(AnimatorControllerParameterType)))
                {
                    var current = selectedParams.All(p => p.type == type);
                    var content = new GUIContent("型を変更/" + type);
                    if (liveLink)
                        menu.AddDisabledItem(content, current);
                    else
                        menu.AddItem(content, current, () =>
                        {
                            if (!current)
                                AnimatorParameterTypeChanger.ChangeTypes(_controller, names, type);
                        });
                }
            }

            var screen = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            AddItem(menu, multi ? $"色（選択 {_selection.Count} 項目）..." : node.IsFolder ? "色（フォルダ全体）..." : "色...", true, () => OpenColorPicker(screen));
            menu.ShowAsContext();
        }

        /// <summary>選択項目の名前（パラメーターはフルパス、パラメーターが無くフォルダだけならフォルダのパス）を改行区切りで返す。</summary>
        private string CollectCopyNameText()
        {
            var parameterNames = new HashSet<string>(SelectedPaths(folders: false), StringComparer.Ordinal);
            if (parameterNames.Count > 0)
            {
                // コントローラー上の並び順でそろえる
                var ordered = _controller != null
                    ? _controller.parameters.Select(p => p.name).Where(parameterNames.Contains).ToList()
                    : parameterNames.ToList();
                return string.Join("\n", ordered);
            }

            return string.Join("\n", SelectedPaths(folders: true).OrderBy(s => s, StringComparer.Ordinal));
        }

        private string CopyNameLabel()
        {
            var parameterCount = SelectedPaths(folders: false).Count();
            if (parameterCount == 0)
                return "フォルダのパスをクリップボードにコピー";
            return parameterCount > 1 ? "パラメーター名をクリップボードにコピー（改行区切り）" : "パラメーター名をクリップボードにコピー";
        }

        private void CopyNamesToClipboard()
        {
            var text = CollectCopyNameText();
            if (text.Length > 0)
                EditorGUIUtility.systemCopyBuffer = text;
        }

        // ---- 複製 / コピー / ペースト ----

        /// <summary>選択項目に含まれるパラメーター（フォルダは配下すべて）をコントローラー上の並び順で返す。</summary>
        /// <param name="basePath">選択項目すべての親フォルダに共通するフォルダ（コピー時に相対名の基準にする）。</param>
        private List<AnimatorControllerParameter> GetSelectedParameters(out string basePath)
        {
            basePath = "";
            if (_controller == null || _selection.Count == 0)
                return new List<AnimatorControllerParameter>();

            basePath = CommonFolder(_selection.Select(k => GetFolderPath(KeyPath(k))).ToList());
            var folders = SelectedPaths(folders: true).ToList();
            var names = new HashSet<string>(SelectedPaths(folders: false), StringComparer.Ordinal);
            return _controller.parameters
                .Where(p => names.Contains(p.name) || folders.Any(f => IsUnderFolder(p.name, f)))
                .ToList();
        }

        /// <summary>フォルダパス群の共通の祖先フォルダ（無ければ空）。</summary>
        private static string CommonFolder(List<string> folders)
        {
            if (folders.Count == 0)
                return "";
            var common = folders[0].Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var length = common.Length;
            foreach (var f in folders.Skip(1))
            {
                var parts = f.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
                var n = 0;
                while (n < length && n < parts.Length && common[n] == parts[n])
                    n++;
                length = n;
            }

            return string.Join("/", common.Take(length));
        }

        private void CopySelected()
        {
            var selected = GetSelectedParameters(out var basePath);
            if (selected.Count == 0)
                return;
            Clipboard.Clear();
            ClipboardBasePath = basePath;
            Clipboard.AddRange(selected.Select(ClipboardEntry.From));
        }

        /// <param name="preserveAbsolutePath">
        /// true ならコピー元のフルパスをそのまま使う（絶対パスでペースト）。
        /// false なら選択共通親からの相対パスを、挿入先フォルダの下へ貼る。
        /// </param>
        private void Paste(InsertPoint point, bool preserveAbsolutePath)
        {
            if (_controller == null || Clipboard.Count == 0)
                return;
            var folder = preserveAbsolutePath ? "" : point.Folder;
            Undo.RegisterCompleteObjectUndo(_controller, preserveAbsolutePath ? "Paste Parameters (Absolute)" : "Paste Parameters");
            var names = new HashSet<string>(_controller.parameters.Select(p => p.name), StringComparer.Ordinal);
            var insertAt = FindInsertIndex(_controller.parameters.ToList(), point);

            // 相対ペーストのリマップ対象は「コピー側の相対パス先頭」だけ。
            // フルパス先頭を見ると挿入先フォルダ（Dest）に " 1" が付いてしまう。
            // 絶対ペーストはフルパス先頭フォルダをリマップする。
            var pathNames = Clipboard
                .Select(e => preserveAbsolutePath ? e.absoluteName ?? "" : GetClipboardRelativeName(e))
                .ToList();
            var remapTop = BuildUniqueTopFolderRemap(pathNames, folder, names);

            var toAdd = new List<AnimatorControllerParameter>(Clipboard.Count);
            for (var i = 0; i < Clipboard.Count; i++)
            {
                var path = ApplyTopFolderRemap(pathNames[i], remapTop);
                var name = preserveAbsolutePath ? path : Combine(folder, path);
                if (names.Contains(name))
                    name = MakeUnique(name, names);
                names.Add(name);
                toAdd.Add(Clipboard[i].ToParameter(name));
            }

            AddParametersCommitted(toAdd, insertAt);

            if (preserveAbsolutePath)
            {
                foreach (var p in toAdd)
                    ExpandTo(GetFolderPath(p.name));
            }
            else
            {
                ExpandTo(folder);
            }

            // ペーストしたものをそのまま選択状態にする（続けて移動・色付けなどができる）
            SelectOnly(toAdd[0].name, false);
            foreach (var p in toAdd.Skip(1))
                _selection.Add(SelKey(false, p.name));

            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>クリップボード項目の、相対ペースト用パス（コピー時の共通親を除いた名前）。</summary>
        private static string GetClipboardRelativeName(ClipboardEntry entry)
        {
            var absolute = entry?.absoluteName ?? "";
            var basePath = ClipboardBasePath ?? "";
            if (basePath.Length == 0 || !IsUnderFolder(absolute, basePath))
                return absolute;
            return absolute.Substring(basePath.Length + 1);
        }

        private static string ApplyTopFolderRemap(string relativeName, Dictionary<string, string> remapTop)
        {
            if (remapTop.Count == 0 || string.IsNullOrEmpty(relativeName))
                return relativeName;
            var slash = relativeName.IndexOf('/');
            if (slash <= 0)
                return relativeName;
            var top = relativeName.Substring(0, slash);
            return remapTop.TryGetValue(top, out var newTop) ? newTop + relativeName.Substring(slash) : relativeName;
        }

        /// <summary>
        /// 相対パス先頭フォルダが、貼り付け先 <paramref name="folder"/> 配下ですでに使われていれば、
        /// その先頭フォルダだけを一意名へ振り直す（構造は保つ）。
        /// </summary>
        private static Dictionary<string, string> BuildUniqueTopFolderRemap(List<string> relativeNames, string folder, HashSet<string> names)
        {
            bool FolderInUse(string top) => names.Any(n => IsUnderFolder(n, Combine(folder, top)));

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var tops = relativeNames
                .Select(n => n != null && n.IndexOf('/') is var s && s > 0 ? n.Substring(0, s) : null)
                .Where(t => t != null)
                .Distinct();
            foreach (var top in tops)
            {
                if (FolderInUse(top))
                    result[top] = EnumerateUniqueNames(top).First(candidate => !FolderInUse(candidate));
            }

            return result;
        }

        /// <summary>
        /// 衝突時の一意名。末尾セグメントの既存番号（純数字、または " 名 N"）を進め、
        /// 番号が無ければ " 1", " 2", ... を付ける。
        /// </summary>
        private static string MakeUnique(string name, HashSet<string> names) =>
            EnumerateUniqueNames(name).First(candidate => !names.Contains(candidate));

        private static IEnumerable<string> EnumerateUniqueNames(string name)
        {
            var parent = GetFolderPath(name);
            var leaf = GetLeaf(name);

            // "0" / "12" は番号を進める。"01" など正規化できない表記はサフィックス扱いへ
            if (int.TryParse(leaf, out var pure) && pure >= 0 && leaf == pure.ToString())
            {
                for (var i = pure + 1; ; i++)
                    yield return Combine(parent, i.ToString());
            }
            else if (TryGetTrailingNumberSuffix(leaf, out var stem, out var number))
            {
                // "Foo 1" / "Foo 12" → Foo 2, Foo 3, ...（既存の " N" を無視して " 1" を重ねない）
                for (var i = number + 1; ; i++)
                    yield return Combine(parent, $"{stem} {i}");
            }
            else
            {
                for (var i = 1; ; i++)
                    yield return $"{name} {i}";
            }
        }

        /// <summary>末尾が " 非負整数" なら stem と番号を返す（例: "Foo 1" → stem=Foo, number=1）。</summary>
        private static bool TryGetTrailingNumberSuffix(string leaf, out string stem, out int number)
        {
            stem = null;
            number = 0;
            var space = leaf.LastIndexOf(' ');
            if (space <= 0 || space >= leaf.Length - 1)
                return false;
            var digits = leaf.Substring(space + 1);
            if (!int.TryParse(digits, out number) || number < 0 || digits != number.ToString())
                return false;
            stem = leaf.Substring(0, space);
            return true;
        }

        private void DuplicateSelected()
        {
            if (_controller == null || _selection.Count == 0)
                return;
            var selected = GetSelectedParameters(out var basePath);
            if (selected.Count == 0)
                return;
            var backup = Clipboard.ToList();
            var backupBase = ClipboardBasePath;
            CopySelected();
            // 複製は選択範囲の直下（選択の親フォルダの共通部分）へ入れる
            Paste(new InsertPoint { Folder = basePath, AfterName = selected[selected.Count - 1].name }, preserveAbsolutePath: false);
            Clipboard.Clear();
            Clipboard.AddRange(backup);
            ClipboardBasePath = backupBase;
        }

        // ---- 削除 ----

        private void DeleteSelected()
        {
            if (_controller == null || _selection.Count == 0 || AnimatorGraphAccess.LiveLink)
                return;

            var selectedFolders = SelectedPaths(folders: true).ToList();
            var hasFolder = selectedFolders.Count > 0;
            var single = _selection.Count == 1;
            var firstEntry = GetSelectedEntries()[0];

            // 中身のない（このセッション限りの）フォルダはパラメーター削除と無関係に消す
            var emptyFolders = selectedFolders.Where(f => !_controller.parameters.Any(p => IsUnderFolder(p.name, f))).ToList();

            var targets = GetSelectedParameters(out _);
            if (targets.Count == 0)
            {
                VirtualFolders.ExceptWith(emptyFolders);
                SelectOnly(null, false);
                AnimatorGraphAccess.RepaintTool();
                return;
            }

            var usedBy = CollectObjectsUsing(targets.Select(p => p.name)).Distinct().ToList();
            var title = !single ? $"{targets.Count} 個のパラメーターを削除"
                : firstEntry.isFolder ? $"フォルダ {firstEntry.path} を削除" : $"パラメーター {firstEntry.path} を削除";
            var message = hasFolder || !single ? $"{targets.Count} 個のパラメーターを削除します。" : "パラメーターを削除します。";
            if (usedBy.Count > 0)
                message += "\n\n使用箇所:\n" + string.Join("\n", usedBy.Take(12).Select(DescribeUsage));
            if ((hasFolder || !single || usedBy.Count > 0) && !EditorUtility.DisplayDialog(title, message, "削除", "キャンセル"))
                return;

            VirtualFolders.ExceptWith(emptyFolders);
            usedBy.Add(_controller);
            Undo.RegisterCompleteObjectUndo(usedBy.ToArray(), "Parameter removed");
            RemoveParameters(targets);
        }

        private void RemoveParameters(IEnumerable<AnimatorControllerParameter> parameters)
        {
            foreach (var p in parameters)
                _controller.RemoveParameter(p);
            EditorUtility.SetDirty(_controller);
            SelectOnly(null, false);
            InvalidateUsedParameterCache();
            AnimatorGraphAccess.RepaintTool();
        }

        private static string DescribeUsage(Object o)
        {
            if (o is AnimatorTransitionBase t)
            {
                if (t.destinationState != null)
                    return "Transition to " + t.destinationState.name;
                if (t.destinationStateMachine != null)
                    return "Transition to " + t.destinationStateMachine.name;
            }

            return o.name;
        }
    }
}
