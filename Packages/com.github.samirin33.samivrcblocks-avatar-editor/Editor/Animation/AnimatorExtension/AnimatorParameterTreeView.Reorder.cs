using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using static Samirin33.AvatarEditor.Tools.Editor.AnimatorParameterPathUtil;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorParameterTreeView
    {
        // ---- ドラッグ移動 ----

        /// <summary>sources（親フォルダごと選択されている項目は含まない）をまとめて移動する。</summary>
        private void PerformMove(List<TreeNode> sources, TreeNode target, DropPosition position, bool atRootEnd)
        {
            if (_controller == null || sources == null || sources.Count == 0)
                return;

            string newParent;
            if (atRootEnd)
                newParent = "";
            else if (target == null)
                return;
            else if (position == DropPosition.Into && target.IsFolder)
                newParent = target.Path;
            else
                newParent = GetFolderPath(target.Path);

            foreach (var s in sources)
            {
                if (s.IsFolder && (newParent == s.Path || IsUnderFolder(newParent, s.Path)))
                    return;
                // 自分自身、または移動する（フォルダの）中身を基準にした移動は意味が無い
                if (target != null && !atRootEnd && (SameNode(s, target) || s.IsFolder && IsUnderFolder(target.Path, s.Path)))
                    return;
            }

            var all = _controller.parameters.ToList();
            var moving = new List<AnimatorControllerParameter>();
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            var movedFolders = new List<(string oldPath, string newPath)>();
            foreach (var source in sources)
            {
                var oldParent = GetFolderPath(source.Path);
                var own = source.IsFolder
                    ? all.Where(p => IsUnderFolder(p.name, source.Path))
                    : all.Where(p => p.name == source.Path);
                if (source.IsFolder)
                    movedFolders.Add((source.Path, Combine(newParent, source.Name)));
                foreach (var p in own)
                {
                    if (moving.Contains(p))
                        continue;
                    moving.Add(p);
                    var rel = oldParent.Length == 0 ? p.name : p.name.Substring(oldParent.Length + 1);
                    var newName = Combine(newParent, rel);
                    if (newName != p.name)
                        renames[p.name] = newName;
                }
            }

            if (moving.Count == 0)
            {
                // パラメーターを持たない（セッション限りの）フォルダだけの移動
                foreach (var (oldPath, newPath) in movedFolders)
                    RemapPathSet(VirtualFolders, oldPath, newPath);
                ExpandTo(newParent);
                AnimatorGraphAccess.RepaintTool();
                return;
            }

            // 移動先で他のパラメーター、または一緒に移動する別の項目と名前が重なる場合は中止する
            var allNames = new HashSet<string>(all.Select(p => p.name), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var conflicts = renames.Values.Where(n => allNames.Contains(n) || !seen.Add(n)).Distinct().ToList();
            if (conflicts.Count > 0)
            {
                EditorUtility.DisplayDialog("パラメーターの移動", "移動先に同じ名前のパラメーターがあります。\n" + string.Join("\n", conflicts.Take(10)), "OK");
                return;
            }

            var movingNames = new HashSet<string>(moving.Select(p => p.name), StringComparer.Ordinal);
            // 並びはコントローラー上の順序を保つ
            moving = all.Where(p => movingNames.Contains(p.name)).ToList();
            var rest = all.Where(p => !movingNames.Contains(p.name)).ToList();
            var insertAt = atRootEnd ? rest.Count
                : position == DropPosition.Into ? FindInsertIndexForFolder(rest, target.Path)
                : FindInsertIndexAround(rest, target, position, newParent);

            RecordUndoForParameters(renames.Keys, "Move Parameter");
            foreach (var kv in renames)
                RenameParameterRaw(kv.Key, kv.Value);
            AnimatorParameterUsageFinder.RenameInParameterDrivers(_controller, renames);
            VrcDynamicsParameterRename.ApplyToScene(renames);

            var refreshed = _controller.parameters.ToDictionary(p => p.name, StringComparer.Ordinal);
            AnimatorControllerParameter Lookup(AnimatorControllerParameter p) =>
                refreshed.TryGetValue(renames.TryGetValue(p.name, out var n) ? n : p.name, out var r) ? r : p;

            var ordered = rest.Select(Lookup).ToList();
            ordered.InsertRange(Mathf.Clamp(insertAt, 0, ordered.Count), moving.Select(Lookup));
            if (ordered.Count == refreshed.Count)
                _controller.parameters = ordered.ToArray();
            PersistControllerParameters(renames.Count > 0
                ? AnimatorGraphAccess.ParameterRefreshKind.All
                : AnimatorGraphAccess.ParameterRefreshKind.ParameterList);

            foreach (var (oldPath, newPath) in movedFolders)
                RemapFolderState(oldPath, newPath);

            // 移動後の項目をそのまま選択状態にする
            SelectOnly(null, false);
            foreach (var source in sources)
            {
                var newPath = source.IsFolder
                    ? Combine(newParent, source.Name)
                    : renames.TryGetValue(source.Path, out var renamed) ? renamed : source.Path;
                _selection.Add(SelKey(source.IsFolder, newPath));
                SetPrimary(newPath, source.IsFolder);
            }

            _anchorKey = _selectedPath != null ? SelKey(_selectedIsFolder, _selectedPath) : null;

            ExpandTo(newParent);
            AnimatorGraphAccess.RepaintTool();
        }

        /// <summary>target（フォルダなら配下全体）の直前 / 直後の挿入位置。</summary>
        private static int FindInsertIndexAround(List<AnimatorControllerParameter> rest, TreeNode target, DropPosition position, string newParent)
        {
            var anchorNames = target.IsFolder
                ? rest.Where(p => IsUnderFolder(p.name, target.Path)).Select(p => p.name).ToList()
                : rest.Where(p => p.name == target.Path).Select(p => p.name).ToList();
            if (anchorNames.Count == 0)
                return FindInsertIndexForFolder(rest, newParent);
            if (position == DropPosition.Before)
                return rest.FindIndex(p => p.name == anchorNames[0]);
            return rest.FindLastIndex(p => anchorNames.Contains(p.name)) + 1;
        }

        // ---- ソート / 階層並び替え ----

        /// <summary>選択中パラメーターを、現在の配列スロット内で名前の自然順（文字＋数値）に並べ替える。</summary>
        private void SortSelectedByName()
        {
            if (_controller == null || AnimatorGraphAccess.LiveLink)
                return;
            var selected = GetSelectedParameters(out _);
            if (selected.Count < 2)
                return;

            Undo.RegisterCompleteObjectUndo(_controller, "Sort Parameters");
            var list = _controller.parameters.ToList();
            var nameSet = new HashSet<string>(selected.Select(p => p.name), StringComparer.Ordinal);
            var indices = Enumerable.Range(0, list.Count).Where(i => nameSet.Contains(list[i].name)).ToList();
            var sorted = indices.Select(i => list[i]).OrderBy(p => p.name, NaturalNameComparer.Instance).ToList();
            for (var i = 0; i < indices.Count; i++)
                list[indices[i]] = sorted[i];

            _controller.parameters = list.ToArray();
            EditorUtility.SetDirty(_controller);
            AnimatorGraphAccess.NotifyParameterDataChanged(AnimatorGraphAccess.ParameterRefreshKind.ParameterList);
        }

        /// <summary>
        /// Unity 従来の平坦パラメーター一覧向けに、'/' 階層の深さ優先順へ並べ替える。
        /// 拡張ツリー表示中は呼ばない（従来一覧の並びにだけ使う）。
        /// </summary>
        internal static void ReorderControllerParametersByHierarchy(AnimatorController controller)
        {
            if (controller == null || AnimatorGraphAccess.LiveLink || AnimatorParameterPanePatch.UsingTree)
                return;

            var parameters = controller.parameters;
            if (parameters == null || parameters.Length < 2)
                return;

            var ordered = BuildHierarchyOrder(parameters);
            var same = ordered.Count == parameters.Length;
            for (var i = 0; same && i < ordered.Count; i++)
                same = ReferenceEquals(ordered[i], parameters[i]) || ordered[i].name == parameters[i].name;
            if (same)
                return;

            Undo.RegisterCompleteObjectUndo(controller, "Reorder Parameters by Hierarchy");
            controller.parameters = ordered.ToArray();
            EditorUtility.SetDirty(controller);
            AnimatorGraphAccess.NotifyParameterDataChanged(AnimatorGraphAccess.ParameterRefreshKind.ParameterList);
        }

        private static List<AnimatorControllerParameter> BuildHierarchyOrder(AnimatorControllerParameter[] parameters)
        {
            var root = NewRoot();
            PopulateTree(root, parameters);

            void SortRecursive(TreeNode node)
            {
                node.Children.Sort((a, b) =>
                {
                    var byName = NaturalNameComparer.Instance.Compare(a.Name, b.Name);
                    if (byName != 0)
                        return byName;
                    // 同名ならフォルダを先に（配下が名前の直後に続く）
                    return (a.IsFolder ? 0 : 1).CompareTo(b.IsFolder ? 0 : 1);
                });
                foreach (var c in node.Children)
                {
                    if (c.IsFolder)
                        SortRecursive(c);
                }
            }

            SortRecursive(root);

            var result = new List<AnimatorControllerParameter>(parameters.Length);
            void Flatten(TreeNode node)
            {
                foreach (var c in node.Children)
                {
                    if (c.IsFolder)
                        Flatten(c);
                    else if (c.Parameter != null)
                        result.Add(c.Parameter);
                }
            }

            Flatten(root);
            return result;
        }

        /// <summary>文字と数字をチャンク分割して比較する（item2 &lt; item10）。</summary>
        private sealed class NaturalNameComparer : IComparer<string>
        {
            public static readonly NaturalNameComparer Instance = new NaturalNameComparer();

            public int Compare(string a, string b)
            {
                if (ReferenceEquals(a, b))
                    return 0;
                if (a == null)
                    return -1;
                if (b == null)
                    return 1;

                var ia = 0;
                var ib = 0;
                while (ia < a.Length && ib < b.Length)
                {
                    if (char.IsDigit(a[ia]) && char.IsDigit(b[ib]))
                    {
                        var za = SkipWhile(a, ia, c => c == '0');
                        var zb = SkipWhile(b, ib, c => c == '0');
                        var ea = SkipWhile(a, za, char.IsDigit);
                        var eb = SkipWhile(b, zb, char.IsDigit);

                        var lenA = ea - za;
                        var lenB = eb - zb;
                        if (lenA != lenB)
                            return lenA.CompareTo(lenB);
                        for (var k = 0; k < lenA; k++)
                        {
                            var d = a[za + k].CompareTo(b[zb + k]);
                            if (d != 0)
                                return d;
                        }

                        // 数値は同じなら桁の長さ（先頭ゼロ含む）で安定化
                        var digA = ea - ia;
                        var digB = eb - ib;
                        if (digA != digB)
                            return digA.CompareTo(digB);
                        ia = ea;
                        ib = eb;
                    }
                    else
                    {
                        var ca = char.ToUpperInvariant(a[ia]);
                        var cb = char.ToUpperInvariant(b[ib]);
                        if (ca != cb)
                            return ca.CompareTo(cb);
                        ia++;
                        ib++;
                    }
                }

                return (a.Length - ia).CompareTo(b.Length - ib);
            }

            private static int SkipWhile(string s, int start, Func<char, bool> predicate)
            {
                while (start < s.Length && predicate(s[start]))
                    start++;
                return start;
            }
        }
    }
}
