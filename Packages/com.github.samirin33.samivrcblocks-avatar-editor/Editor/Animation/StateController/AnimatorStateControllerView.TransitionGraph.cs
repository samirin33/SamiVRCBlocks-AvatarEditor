using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private static void SelectForInspector(Object o)
        {
            if (o == null) return;
            Selection.activeObject = o;
            EditorGUIUtility.PingObject(o);
        }

        /// <summary>
        /// 行表示用の遷移元・遷移先ラベルと、クリック選択で使うオブジェクトを解決する。
        /// </summary>
        private static void ResolveEndpoints(
            TransitionGroup g,
            AnimatorTransitionBase t,
            out string srcLabel,
            out Object srcObject,
            out string dstLabel,
            out Object dstObject)
        {
            srcLabel = "?";
            srcObject = null;
            dstLabel = "?";
            dstObject = null;

            if (g == null || t == null) return;

            switch (g.kind)
            {
                case GroupKind.Entry:
                    srcLabel = "Entry";
                    srcObject = g.stateMachine;
                    break;
                case GroupKind.AnyState:
                    srcLabel = "Any State";
                    srcObject = g.stateMachine;
                    break;
                case GroupKind.State when g.sourceState != null:
                    srcLabel = g.sourceState.name;
                    srcObject = g.sourceState;
                    break;
                case GroupKind.StateMachineNode when g.sourceStateMachine != null:
                    srcLabel = g.sourceStateMachine.name;
                    srcObject = g.sourceStateMachine;
                    break;
            }

            // Entry は AnimatorTransition のみ、Any State / State は AnimatorStateTransition のみを持つ
            var isTransitionKindValid = g.kind switch
            {
                GroupKind.Entry => t is AnimatorTransition,
                GroupKind.AnyState or GroupKind.State => t is AnimatorStateTransition,
                GroupKind.StateMachineNode => true,
                _ => false
            };
            if (isTransitionKindValid)
                ResolveDestination(t, g.stateMachine, out dstLabel, out dstObject);
        }

        /// <summary>遷移先のラベルとオブジェクト。Exit は AnimatorStateTransition のときだけ「(Exit)」として親ステートマシンを返す。</summary>
        private static void ResolveDestination(
            AnimatorTransitionBase t,
            AnimatorStateMachine owningStateMachine,
            out string dstLabel,
            out Object dstObject)
        {
            dstLabel = "?";
            dstObject = null;
            if (t is AnimatorStateTransition { isExit: true })
            {
                dstLabel = "(Exit)";
                dstObject = owningStateMachine;
            }
            else if (t.destinationState != null)
            {
                dstLabel = t.destinationState.name;
                dstObject = t.destinationState;
            }
            else if (t.destinationStateMachine != null)
            {
                dstLabel = t.destinationStateMachine.name;
                dstObject = t.destinationStateMachine;
            }
        }

        private static void SortRowsByOwnerOrder(List<TransitionRow> rows)
        {
            if (rows.Count < 2)
                return;
            var groupOrder = new Dictionary<string, int>();
            foreach (var r in rows)
            {
                var id = r.group.GroupId;
                if (!groupOrder.ContainsKey(id))
                    groupOrder[id] = groupOrder.Count;
            }

            var sorted = rows
                .Select((r, i) => (row: r, group: groupOrder[r.group.GroupId], owner: GetOwnerIndex(r), i))
                .OrderBy(x => x.group).ThenBy(x => x.owner).ThenBy(x => x.i)
                .Select(x => x.row)
                .ToList();
            rows.Clear();
            rows.AddRange(sorted);
        }

        private static int GetOwnerIndex(TransitionRow row)
        {
            var g = row.group;
            AnimatorTransitionBase[] owner = g.kind switch
            {
                GroupKind.State => g.sourceState != null ? g.sourceState.transitions : null,
                GroupKind.AnyState => g.stateMachine != null ? g.stateMachine.anyStateTransitions : null,
                GroupKind.Entry => g.stateMachine != null ? g.stateMachine.entryTransitions : null,
                GroupKind.StateMachineNode => g.stateMachine != null && g.sourceStateMachine != null
                    ? g.stateMachine.GetStateMachineTransitions(g.sourceStateMachine)
                    : null,
                _ => null
            };
            return owner != null ? Array.IndexOf(owner, row.transition) : int.MaxValue;
        }

        private void RefreshSelection()
        {
            // 行選択はトランジション ID で保持し、一覧再構築後に戻す（条件編集中の Undo 等で消えないように）
            var preservedBucket = _selectionBucket;
            var preservedIds = new HashSet<int>();
            if (_pendingTransitionSelectionActive)
            {
                preservedBucket = _pendingSelectionBucket;
                foreach (var row in GetRowsAt(_pendingSelectionBucket, _pendingSelectedRowIndices))
                {
                    if (row.transition != null)
                        preservedIds.Add(row.transition.GetInstanceID());
                }
            }
            else
            {
                foreach (var t in GetSelectedTransitions())
                    preservedIds.Add(t.GetInstanceID());
            }

            _outgoing.Clear();
            _incoming.Clear();
            _reorderOutgoing = null;
            _reorderIncoming = null;
            _selectionBucket = FocusedListBucket.None;
            _selectedRowIndices.Clear();
            _pendingTransitionSelectionActive = false;
            _pendingSelectedRowIndices.Clear();
            _lastConditionBufferSignature = "";
            var seen = new HashSet<int>();

            void TryAdd(AnimatorTransitionBase transition, List<TransitionRow> target)
            {
                if (transition == null || !seen.Add(transition.GetInstanceID())) return;
                var group = FindGroup(transition);
                if (group == null) return;
                target.Add(new TransitionRow { transition = transition, group = group });
            }

            void TryAddOutgoing(AnimatorTransitionBase transition) => TryAdd(transition, _outgoing);
            void TryAddIncoming(AnimatorTransitionBase transition) => TryAdd(transition, _incoming);

            void TryExpandState(AnimatorState state)
            {
                var controller = ResolveOwningController(state);
                if (controller == null) return;

                foreach (var tr in state.transitions)
                    TryAddOutgoing(tr);

                foreach (var layer in controller.layers)
                    CollectIncomingInStateMachine(layer.stateMachine, state, TryAddIncoming);
            }

            void TryExpandStateMachine(AnimatorStateMachine subRoot, AnimatorController c)
            {
                var states = new HashSet<AnimatorState>(AnimatorControllerWalker.EnumerateStates(subRoot));
                var sms = new HashSet<AnimatorStateMachine>();
                CollectSubtreeStateMachines(subRoot, sms);
                CollectOutgoingFromStateMachineSubTree(subRoot, TryAddOutgoing);
                foreach (var layer in c.layers)
                    CollectIncomingToStateMachineSubtree(layer.stateMachine, states, sms, TryAddIncoming);
            }

            void TryAddExplicit(AnimatorTransitionBase tr)
            {
                if (tr == null || !seen.Add(tr.GetInstanceID()))
                    return;
                // Play 中は選択トランジションと ActiveController 内の参照がずれることがあり、
                // FindGroup が null でも設定パネルは出せるようフォールバックする
                var group = FindGroup(tr) ?? CreateUnresolvedTransitionGroup(tr);
                if (group == null)
                    return;
                var row = new TransitionRow { transition = tr, group = group };
                (group.kind == GroupKind.Entry ? _incoming : _outgoing).Add(row);
            }

            var objects = EnumerateSelectionObjects(includeActive: false).ToList();
            if (objects.Count == 0 && Selection.activeObject != null)
                objects.Add(Selection.activeObject);

            var processedObjectIds = new HashSet<int>();
            foreach (var obj in objects)
            {
                if (!processedObjectIds.Add(obj.GetInstanceID())) continue;
                switch (obj)
                {
                    case AnimatorState st:
                        TryExpandState(st);
                        break;
                    case AnimatorStateMachine asm:
                    {
                        // レイヤー直下のルートStateMachine（Animatorで「何もない」扱いの時も選ばれる）だと
                        // サブツリー全体＝全トランジション列挙になってしまうため、ネストしたサブステートのときだけ展開する。
                        var ctrl = ResolveOwningController(asm);
                        if (ctrl != null && IsNestedStateMachine(asm, ctrl))
                            TryExpandStateMachine(asm, ctrl);
                        break;
                    }
                    case AnimatorTransitionBase tr:
                        TryAddExplicit(tr);
                        break;
                }
            }

            // 選択順ではなく実際の評価順（親配列内の並び）で表示する。並べ替え直後も選択し直さずに反映させるため
            SortRowsByOwnerOrder(_outgoing);
            SortRowsByOwnerOrder(_incoming);

            ApplyDefaultRowSelectionWhenUnityHasMultipleTransitionsSelected();
            if (preservedIds.Count > 0)
                RestoreRowSelection(preservedBucket, preservedIds);
        }

        /// <summary>
        /// Unity で <see cref="AnimatorTransitionBase"/> を複数選択しているとき、
        /// 外向き／内向き一覧のうち該当する行を選択する（未操作時の既定）。
        /// 同じ遷移元・遷移先ペアを持つ行が複数ある場合は、先頭の1行だけを選択する。
        /// </summary>
        private void ApplyDefaultRowSelectionWhenUnityHasMultipleTransitionsSelected()
        {
            var selectedTransitionIds = new HashSet<int>(EnumerateSelectionObjects(includeActive: false)
                .OfType<AnimatorTransitionBase>()
                .Select(tr => tr.GetInstanceID()));
            if (selectedTransitionIds.Count < 2)
                return;

            var outgoingHits = FilterByUniqueEndpointPair(_outgoing, selectedTransitionIds);
            var incomingHits = FilterByUniqueEndpointPair(_incoming, selectedTransitionIds);

            if (outgoingHits.Count == 0 && incomingHits.Count == 0)
                return;

            _lastConditionBufferSignature = "";
            var useOutgoing = incomingHits.Count == 0 || outgoingHits.Count >= incomingHits.Count;
            _selectionBucket = useOutgoing ? FocusedListBucket.Outgoing : FocusedListBucket.Incoming;
            _selectedRowIndices.Clear();
            _selectedRowIndices.UnionWith(useOutgoing ? outgoingHits : incomingHits);
        }

        /// <summary>
        /// rows のうち selectedIds に含まれる行を抽出し、遷移元・遷移先オブジェクトの組み合わせが
        /// 同じ行が複数あれば最初の1行だけを残したインデックスリストを返す。
        /// </summary>
        private static List<int> FilterByUniqueEndpointPair(List<TransitionRow> rows, HashSet<int> selectedIds)
        {
            var result = new List<int>();
            var seenPairs = new HashSet<(int, int)>();

            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.transition == null || !selectedIds.Contains(row.transition.GetInstanceID())) continue;

                ResolveEndpoints(row.group, row.transition, out _, out var srcObj, out _, out var dstObj);
                var pair = (srcObj != null ? srcObj.GetInstanceID() : 0, dstObj != null ? dstObj.GetInstanceID() : 0);
                if (seenPairs.Add(pair))
                    result.Add(i);
            }

            return result;
        }

        private static void CollectIncomingInStateMachine(
            AnimatorStateMachine sm,
            AnimatorState target,
            Action<AnimatorTransitionBase> add)
        {
            if (sm == null) return;

            foreach (var et in sm.entryTransitions)
            {
                if (et != null && et.destinationState == target)
                    add(et);
            }

            foreach (var t in sm.anyStateTransitions)
            {
                if (t != null && t.destinationState == target)
                    add(t);
            }

            foreach (var child in sm.states)
            {
                if (child.state == null) continue;
                foreach (var tr in child.state.transitions)
                {
                    if (tr != null && !tr.isExit && tr.destinationState == target)
                        add(tr);
                }
            }

            foreach (var sub in sm.stateMachines)
                CollectIncomingInStateMachine(sub.stateMachine, target, add);
        }

        private static void CollectSubtreeStateMachines(AnimatorStateMachine root, HashSet<AnimatorStateMachine> stateMachines)
        {
            if (root == null)
                return;
            stateMachines.Add(root);
            foreach (var sub in root.stateMachines)
                CollectSubtreeStateMachines(sub.stateMachine, stateMachines);
        }

        private static bool IsTransitionDestinationInSubtree(
            AnimatorTransitionBase t,
            HashSet<AnimatorState> targetStates,
            HashSet<AnimatorStateMachine> targetStateMachines)
        {
            if (t == null || t is AnimatorStateTransition { isExit: true })
                return false;
            if (t.destinationState != null) return targetStates.Contains(t.destinationState);
            if (t.destinationStateMachine != null) return targetStateMachines.Contains(t.destinationStateMachine);
            return false;
        }

        private static void CollectIncomingToStateMachineSubtree(
            AnimatorStateMachine sm,
            HashSet<AnimatorState> targetStates,
            HashSet<AnimatorStateMachine> targetStateMachines,
            Action<AnimatorTransitionBase> add)
        {
            CollectStateMachineTransitions(sm, includeEntry: true, t =>
            {
                if (IsTransitionDestinationInSubtree(t, targetStates, targetStateMachines))
                    add(t);
            });
        }

        private static void CollectOutgoingFromStateMachineSubTree(AnimatorStateMachine sm, Action<AnimatorTransitionBase> add) =>
            CollectStateMachineTransitions(sm, includeEntry: false, add);

        /// <summary>
        /// ステートマシン配下の遷移を、各階層で Entry → Any State → ステート → 子ステートマシン起点 → 子階層の順に列挙する。
        /// </summary>
        private static void CollectStateMachineTransitions(AnimatorStateMachine sm, bool includeEntry, Action<AnimatorTransitionBase> visit)
        {
            if (sm == null) return;

            void VisitAll(AnimatorTransitionBase[] transitions)
            {
                foreach (var t in transitions)
                {
                    if (t != null) visit(t);
                }
            }

            if (includeEntry)
                VisitAll(sm.entryTransitions);
            VisitAll(sm.anyStateTransitions);
            foreach (var c in sm.states)
            {
                if (c.state != null)
                    VisitAll(c.state.transitions);
            }

            foreach (var sub in sm.stateMachines)
            {
                if (sub.stateMachine == null) continue;
                VisitAll(sm.GetStateMachineTransitions(sub.stateMachine));
                CollectStateMachineTransitions(sub.stateMachine, includeEntry, visit);
            }
        }

        private static TransitionGroup FindGroup(AnimatorTransitionBase target)
        {
            if (target == null) return null;
            var controller = ResolveOwningController(target);
            var candidates = controller != null ? new[] { controller } : Enumerable.Empty<AnimatorController>();
            // Resolve 結果と別のコントローラー実体（Play 中のアセット / ランタイム複製）も探す
            if (Application.isPlaying)
                candidates = candidates.Concat(EnumeratePlayModeControllers(controller));

            foreach (var candidate in candidates)
            {
                foreach (var layer in candidate.layers)
                {
                    if (TryFindInStateMachine(layer.stateMachine, candidate, target, out var group))
                        return group;
                }
            }

            return null;
        }

        private static IEnumerable<AnimatorController> EnumeratePlayModeControllers(AnimatorController alreadyTried)
        {
            var active = AnimatorGraphAccess.ActiveController;
            if (active != null && !ReferenceEquals(active, alreadyTried))
                yield return active;
            var fromPreview = GetPreviewAnimatorController();
            if (fromPreview != null && !ReferenceEquals(fromPreview, alreadyTried) && !ReferenceEquals(fromPreview, active))
                yield return fromPreview;
        }

        /// <summary>
        /// 所属グループを特定できない選択トランジション用。条件・ブレンド設定の表示には足りる。
        /// </summary>
        private static TransitionGroup CreateUnresolvedTransitionGroup(AnimatorTransitionBase tr)
        {
            var controller = ResolveOwningController(tr)
                             ?? (Application.isPlaying ? AnimatorGraphAccess.ActiveController : null);
            if (controller == null && !Application.isPlaying)
                return null;

            return new TransitionGroup
            {
                controller = controller,
                stateMachine = AnimatorGraphAccess.ActiveStateMachine,
                kind = tr is AnimatorStateTransition ? GroupKind.State : GroupKind.Entry
            };
        }

        private static bool TryFindInStateMachine(
            AnimatorStateMachine stateMachine,
            AnimatorController controller,
            AnimatorTransitionBase target,
            out TransitionGroup group)
        {
            group = null;
            if (stateMachine == null || target == null) return false;

            TransitionGroup Make(GroupKind kind, AnimatorState sourceState = null, AnimatorStateMachine sourceStateMachine = null) =>
                new TransitionGroup
                {
                    controller = controller,
                    stateMachine = stateMachine,
                    sourceState = sourceState,
                    sourceStateMachine = sourceStateMachine,
                    kind = kind
                };

            if (stateMachine.entryTransitions.Any(t => t == target))
            {
                group = Make(GroupKind.Entry);
                return true;
            }

            if (stateMachine.anyStateTransitions.Any(t => t == target))
            {
                group = Make(GroupKind.AnyState);
                return true;
            }

            foreach (var child in stateMachine.states)
            {
                if (child.state.transitions.Any(t => t == target))
                {
                    group = Make(GroupKind.State, sourceState: child.state);
                    return true;
                }
            }

            foreach (var sub in stateMachine.stateMachines)
            {
                if (sub.stateMachine != null && stateMachine.GetStateMachineTransitions(sub.stateMachine).Any(t => t == target))
                {
                    group = Make(GroupKind.StateMachineNode, sourceStateMachine: sub.stateMachine);
                    return true;
                }
            }

            foreach (var sub in stateMachine.stateMachines)
            {
                if (TryFindInStateMachine(sub.stateMachine, controller, target, out group))
                    return true;
            }

            return false;
        }
    }
}
