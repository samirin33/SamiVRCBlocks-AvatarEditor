using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private void DrawEdgeSection(string title, List<TransitionRow> rows, ref ReorderableList reorderable, bool isOutgoingBucket)
        {
            if (rows.Count == 0)
                return;

            EditorGUILayout.LabelField(title, EditorStyles.label);

            EnsureReorderableList(rows, ref reorderable, isOutgoingBucket);
            reorderable.DoLayoutList();
            EditorGUILayout.Space(-EditorGUIUtility.standardVerticalSpacing);

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (AnimatorUi.IconButton(SamirinUi.Icons.Add, "同じ経路のトランジションを追加", 28f))
                TryAddParallelTransition(rows, isOutgoingBucket);
            EditorGUILayout.EndHorizontal();
        }

        private static FocusedListBucket BucketOf(bool isOutgoingBucket) =>
            isOutgoingBucket ? FocusedListBucket.Outgoing : FocusedListBucket.Incoming;

        private void EnsureReorderableList(List<TransitionRow> rows, ref ReorderableList reorderable, bool isOutgoingBucket)
        {
            if (reorderable != null && reorderable.list == rows)
            {
                ApplyReorderableListCompactChrome(reorderable);
                return;
            }

            var bucket = BucketOf(isOutgoingBucket);

            reorderable = new ReorderableList(rows, typeof(TransitionRow), true, false, false, false)
            {
                drawElementCallback = (rect, index, _, _) =>
                {
                    if (index >= 0 && index < rows.Count)
                        DrawEdgeRow(rect, rows[index], index, bucket, isOutgoingBucket);
                },
                elementHeight = EditorGUIUtility.singleLineHeight + 4f
            };

            ApplyReorderableListCompactChrome(reorderable);

            reorderable.onReorderCallbackWithDetails = (_, oldIndex, newIndex) =>
            {
                if (oldIndex == newIndex) return;
                if (EditorGUIUtility.editingTextField)
                    CommitActiveTextFieldAndClearFocus();
                var preserved = new HashSet<int>();
                if (newIndex >= 0 && newIndex < rows.Count && rows[newIndex].transition != null)
                    preserved.Add(rows[newIndex].transition.GetInstanceID());
                _lastConditionBufferSignature = "";
                ApplyOrder(rows, bucket, preserved);
            };
        }

        private void DrawEdgeRow(Rect rect, TransitionRow item, int index, FocusedListBucket bucket, bool isOutgoingBucket)
        {
            if (IsTransitionRowHighlighted(bucket, index))
                EditorGUI.DrawRect(rect, new Color(0.25f, 0.45f, 0.85f, 0.18f));

            ResolveEndpoints(item.group, item.transition,
                out var srcLabel, out var srcObj,
                out var dstLabel, out var dstObj);

            const float iconW = 18f;
            const float gap = 4f;
            const float actionBtnW = 22f;
            var y = rect.y + 1f;
            var h = EditorGUIUtility.singleLineHeight;
            var x = rect.x + 12f;

            EditorGUI.LabelField(new Rect(x, y, 28f, h), $"{index + 1}.", EditorStyles.miniLabel);
            x += 28f;

            var remaining = rect.xMax - x - 4f;
            var actionReserve = actionBtnW * 3f + gap * 2f;
            var pairW = Mathf.Max(40f, (remaining - iconW - actionReserve - gap) * 0.5f);

            var srcRect = new Rect(x, y, pairW, h);
            x += pairW + gap * 0.5f;
            var iconRect = new Rect(x, y, iconW, h);
            x += iconW + gap * 0.5f;
            var dstRect = new Rect(x, y, pairW, h);
            x += pairW + gap * 0.5f;

            var activeState = Selection.activeObject as AnimatorState;
            void DrawEndpoint(Rect r, string label, Object obj)
            {
                if (activeState != null && ReferenceEquals(obj, activeState))
                    EditorGUI.LabelField(r, label, CenteredLabelStyle);
                else if (GUI.Button(r, label, EditorStyles.miniButton))
                    SelectForInspector(obj);
            }

            DrawEndpoint(srcRect, srcLabel, srcObj);
            GUI.Label(iconRect, BetweenIcon, EditorStyles.label);
            DrawEndpoint(dstRect, dstLabel, dstObj);

            var copyRect = new Rect(x, y, actionBtnW, h);
            var pasteOwRect = new Rect(copyRect.xMax + gap, y, actionBtnW, h);
            var deleteRect = new Rect(pasteOwRect.xMax + gap, y, actionBtnW, h);

            var e = Event.current;
            var clickedOnInteractiveControl =
                copyRect.Contains(e.mousePosition) ||
                pasteOwRect.Contains(e.mousePosition) ||
                deleteRect.Contains(e.mousePosition);

            // ReorderableList は要素描画の後にドラッグ開始を判定するため、ここで Use すると行をつかめなくなる
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition) && !clickedOnInteractiveControl)
            {
                HandleTransitionRowClicked(bucket, index, isOutgoingBucket, e.control || e.command);
                Repaint();
            }

            if (e.type == EventType.ContextClick && rect.Contains(e.mousePosition))
            {
                // コンテキストメニューは今の選択が必要なので即時適用（通常クリックは Layout 遅延）
                _pendingTransitionSelectionActive = false;
                if (!(_selectionBucket == bucket && _selectedRowIndices.Contains(index)))
                {
                    SetRowSelection(bucket, new[] { index }, isOutgoingBucket);
                    _lastConditionBufferSignature = "";
                }
                ShowTransitionContextMenu(item, srcObj, dstObj);
                e.Use();
            }

            if (GUI.Button(copyRect, CopyIcon))
            {
                AnimatorTransitionMultiCopy.CopyMergedSettings(item.transition);
                Repaint();
            }

            if (GUI.Button(pasteOwRect, PasteOverwriteIcon))
            {
                var preservedBucket = _selectionBucket;
                var preservedTransitionIds = GetSelectedTransitions().Select(t => t.GetInstanceID()).ToHashSet();
                if (AnimatorTransitionMultiCopy.TryPasteMergedOverwrite(item.transition))
                {
                    SaveOwningAssets(item.transition);
                    RefreshSelection();
                    RestoreRowSelection(preservedBucket, preservedTransitionIds);
                    InternalEditorUtility.RepaintAllViews();
                }
                Repaint();
            }

            if (GUI.Button(deleteRect, DeleteIcon))
            {
                var tr = item.transition;
                EditorApplication.delayCall += () =>
                {
                    if (tr == null)
                        return;
                    var ownerController = AnimatorTransitionEditOperations.GetController(tr);
                    if (AnimatorTransitionEditOperations.TryDeleteTransition(tr, "Delete Transition"))
                    {
                        SaveOwningAssets(ownerController);
                        RefreshSelection();
                        Repaint();
                    }
                };
            }
        }

        /// <summary>
        /// 一覧の行クリック。選択は常に次の Layout で適用する。
        /// MouseDown は Layout と Repaint の間に来るため、ここで即時に選ぶと
        /// 条件パネルのコントロール数が Layout/Repaint で食い違い、遷移条件を編集できなくなる。
        /// </summary>
        private void HandleTransitionRowClicked(FocusedListBucket bucket, int index, bool isOutgoingBucket, bool addToSelection)
        {
            var nextIndices = new HashSet<int>();
            if (addToSelection)
            {
                // 遅延中の選択があればそれを基準にする（連続 Ctrl クリック）
                if (_pendingTransitionSelectionActive && _pendingSelectionBucket == bucket)
                    nextIndices.UnionWith(_pendingSelectedRowIndices);
                else if (_selectionBucket == bucket)
                    nextIndices.UnionWith(_selectedRowIndices);

                if (!nextIndices.Add(index))
                    nextIndices.Remove(index);
            }
            else
            {
                nextIndices.Add(index);
            }

            _pendingTransitionSelectionActive = true;
            _pendingSelectionBucket = bucket;
            _pendingSelectionIsOutgoing = isOutgoingBucket;
            _pendingSelectedRowIndices.Clear();
            _pendingSelectedRowIndices.AddRange(nextIndices.OrderBy(i => i));
        }

        private bool IsTransitionRowHighlighted(FocusedListBucket bucket, int index)
        {
            if (_pendingTransitionSelectionActive && _pendingSelectionBucket == bucket)
                return _pendingSelectedRowIndices.Contains(index);
            return _selectionBucket == bucket && _selectedRowIndices.Contains(index);
        }

        /// <summary>行選択を差し替え、もう一方の一覧の ReorderableList 側の選択を外す。</summary>
        private void SetRowSelection(FocusedListBucket bucket, IEnumerable<int> indices, bool isOutgoingBucket)
        {
            _selectionBucket = bucket;
            _selectedRowIndices.Clear();
            _selectedRowIndices.UnionWith(indices);

            var other = isOutgoingBucket ? _reorderIncoming : _reorderOutgoing;
            if (other != null)
                other.index = -1;
        }

        /// <summary>
        /// 追加／削除ボタン非表示でもフッター高さが残ることがあるため、下のボタン行との隙間を詰める。
        /// </summary>
        private static void ApplyReorderableListCompactChrome(ReorderableList list)
        {
            if (list == null)
                return;
            list.footerHeight = 0f;
            list.headerHeight = 0f;
        }

        /// <summary>Unity 標準の遷移一覧の右クリックメニュー（パラメーターのコピー / ペースト）に、拡張の操作を加えたもの。</summary>
        private void ShowTransitionContextMenu(TransitionRow clicked, Object srcObj, Object dstObj)
        {
            var targets = GetSelectedTransitions();
            if (clicked.transition != null && !targets.Contains(clicked.transition))
                targets = new List<AnimatorTransitionBase> { clicked.transition };
            if (targets.Count == 0)
                return;

            var menu = new GenericMenu();
            var first = targets[0];

            void AddItem(string label, bool enabled, GenericMenu.MenuFunction action)
            {
                if (enabled)
                    menu.AddItem(new GUIContent(label), false, action);
                else
                    menu.AddDisabledItem(new GUIContent(label));
            }

            menu.AddItem(new GUIContent("遷移パラメーターをコピー"), false, () => AnimatorTransitionPasteboard.Copy(first));
            var hasPasteboard = AnimatorTransitionPasteboard.HasData;
            AddItem("設定をペースト", hasPasteboard, () => PasteFromUnityPasteboard(targets, false, true));
            AddItem("条件をペースト", hasPasteboard, () => PasteFromUnityPasteboard(targets, true, false));
            AddItem("設定と条件をペースト", hasPasteboard, () => PasteFromUnityPasteboard(targets, true, true));

            menu.AddSeparator("");
            menu.AddItem(new GUIContent("結合コピー（複数遷移の設定と条件）"), false, () => AnimatorTransitionMultiCopy.CopyMergedSettings(first));
            if (AnimatorTransitionMultiCopy.HasClipboard)
            {
                menu.AddItem(new GUIContent("結合ペースト（上書き）"), false, () =>
                {
                    foreach (var t in targets)
                        AnimatorTransitionMultiCopy.TryPasteMergedOverwrite(t);
                    AfterTransitionContentPasted(targets);
                });
                menu.AddItem(new GUIContent("結合ペースト（条件を追加）"), false, () =>
                {
                    foreach (var t in targets)
                        AnimatorTransitionMultiCopy.TryPasteMergedAdditive(t);
                    AfterTransitionContentPasted(targets);
                });
            }

            menu.AddSeparator("");
            var allSolo = targets.All(t => t.solo);
            var allMute = targets.All(t => t.mute);
            menu.AddItem(new GUIContent("Solo"), allSolo, () => SetDebugFlags(targets, solo: !allSolo, mute: null));
            menu.AddItem(new GUIContent("Mute"), allMute, () => SetDebugFlags(targets, solo: null, mute: !allMute));
            menu.AddSeparator("");
            if (srcObj != null)
                menu.AddItem(new GUIContent("遷移元を選択"), false, () => SelectForInspector(srcObj));
            if (dstObj != null)
                menu.AddItem(new GUIContent("遷移先を選択"), false, () => SelectForInspector(dstObj));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent(targets.Count > 1 ? $"{targets.Count} 件のトランジションを削除" : "トランジションを削除"), false, () =>
            {
                var controllers = targets.Select(AnimatorTransitionEditOperations.GetController).Where(c => c != null).Distinct().ToArray();
                foreach (var t in targets)
                    AnimatorTransitionEditOperations.TryDeleteTransition(t, "Delete Transition");
                if (controllers.Length > 0)
                    SaveOwningAssets(controllers.Cast<Object>().ToArray());
                RefreshSelection();
                Repaint();
                InternalEditorUtility.RepaintAllViews();
            });
            menu.ShowAsContext();
        }

        private void PasteFromUnityPasteboard(List<AnimatorTransitionBase> targets, bool conditions, bool settings)
        {
            AnimatorTransitionPasteboard.Paste(targets, conditions, settings, notifyInspectors: false);
            AfterTransitionContentPasted(targets);
        }

        /// <summary>行選択を保ったまま、条件・設定パネルを貼り付け後の内容で作り直す。</summary>
        private void AfterTransitionContentPasted(IEnumerable<AnimatorTransitionBase> targets)
        {
            foreach (var t in targets)
            {
                if (t != null)
                    SaveOwningAssets(t);
            }

            _lastConditionBufferSignature = "";
            Repaint();
            InternalEditorUtility.RepaintAllViews();
            EditorApplication.delayCall += () => ActiveEditorTracker.sharedTracker.ForceRebuild();
        }

        private void SetDebugFlags(List<AnimatorTransitionBase> targets, bool? solo, bool? mute)
        {
            Undo.RecordObjects(targets.Cast<Object>().ToArray(), "Set Transition Solo/Mute");
            foreach (var t in targets)
            {
                if (solo.HasValue) t.solo = solo.Value;
                if (mute.HasValue) t.mute = mute.Value;
                EditorUtility.SetDirty(t);
            }

            AnimatorGraphAccess.RebuildGraph();
            Repaint();
        }

        /// <summary>トランジション行の選択中に Ctrl+C / Ctrl+V で遷移条件をコピー / ペーストする（Unity 標準のペーストボード）。</summary>
        private void HandleTransitionClipboardCommands()
        {
            var e = Event.current;
            if (e.type != EventType.ValidateCommand && e.type != EventType.ExecuteCommand)
                return;
            if (e.commandName != "Copy" && e.commandName != "Paste")
                return;
            if (EditorGUIUtility.editingTextField)
                return;
            var targets = GetSelectedTransitions();
            if (targets.Count == 0)
                targets = Selection.objects.OfType<AnimatorTransitionBase>().ToList();
            if (targets.Count == 0)
                return;
            var isCopy = e.commandName == "Copy";
            if (!isCopy && !AnimatorTransitionPasteboard.HasData)
                return;
            var validateOnly = e.type == EventType.ValidateCommand;
            e.Use();
            if (validateOnly)
                return;
            if (isCopy)
                AnimatorTransitionPasteboard.Copy(targets[0]);
            else
                PasteFromUnityPasteboard(targets, true, false);
        }

        private void TryAddParallelTransition(List<TransitionRow> rows, bool isOutgoingBucket)
        {
            if (rows == null || rows.Count == 0)
                return;

            TransitionRow template = null;
            if (_selectionBucket == BucketOf(isOutgoingBucket) && _selectedRowIndices.Count > 0)
            {
                var ix = _selectedRowIndices.Min();
                if (ix >= 0 && ix < rows.Count)
                    template = rows[ix];
            }

            template ??= rows[0];

            var t = template.transition;
            var c = template.group?.controller;
            if (c == null || t == null)
                return;

            var loc = AnimatorTransitionEditOperations.FindTransitionLocation(t, c);
            if (loc == null)
                return;

            Undo.RegisterCompleteObjectUndo(c, "Add Parallel Transition");
            var neu = AnimatorTransitionEditOperations.TryCreateParallelTransition(loc);
            if (neu == null)
            {
                EditorUtility.DisplayDialog("AnimatorStateController", "同じ経路のトランジションを追加できませんでした。", "OK");
                return;
            }

            SaveOwningAssets(c);
            // RefreshSelection() は Selection だけから再構築するため、未選択の新規トランジションが一覧に載らない。
            // 追加した行は現在のバケットのリストへ直接載せる（rows は _outgoing または _incoming と同一参照）。
            var g = FindGroup(neu);
            if (g != null)
            {
                rows.Add(new TransitionRow { transition = neu, group = g });
                if (isOutgoingBucket)
                    _reorderOutgoing = null;
                else
                    _reorderIncoming = null;
            }
            else
            {
                RefreshSelection();
            }

            Repaint();
            InternalEditorUtility.RepaintAllViews();
        }

        private static GUIContent BetweenIcon =>
            _cachedBetweenIcon ??= EditorGUIUtility.IconContent("d_preAudioPlayOn");

        private static GUIContent CopyIcon =>
            _cachedCopyIcon ??= SamirinUi.Icon(SamirinUi.Icons.Copy, "コピー");

        private static GUIContent PasteOverwriteIcon =>
            _cachedPasteOwIcon ??= SamirinUi.Icon(SamirinUi.Icons.Paste, "ペースト");

        private static GUIContent DeleteIcon =>
            _cachedDeleteIcon ??= SamirinUi.Icon(SamirinUi.Icons.Delete, "削除");
    }
}
