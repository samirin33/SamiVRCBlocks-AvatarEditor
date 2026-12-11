using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private List<TransitionRow> GetBucketRows(FocusedListBucket bucket) => bucket switch
        {
            FocusedListBucket.Outgoing => _outgoing,
            FocusedListBucket.Incoming => _incoming,
            _ => null
        };

        private void RestoreRowSelection(FocusedListBucket bucket, HashSet<int> transitionIds)
        {
            if (transitionIds == null || transitionIds.Count == 0)
                return;

            var targetList = GetBucketRows(bucket);
            if (targetList == null)
                return;

            _selectionBucket = bucket;
            _selectedRowIndices.Clear();
            for (var i = 0; i < targetList.Count; i++)
            {
                var tr = targetList[i].transition;
                if (tr != null && transitionIds.Contains(tr.GetInstanceID()))
                    _selectedRowIndices.Add(i);
            }
        }

        /// <summary>
        /// 一覧の並び（<paramref name="bucket"/>）を、遷移元配列ごとに実データへ反映する。
        /// 一覧は複数の遷移元を含みうるため、同じ親配列に属する行だけを集めて並べ替える。
        /// </summary>
        private void ApplyOrder(List<TransitionRow> bucket, FocusedListBucket listBucket, HashSet<int> preservedSelection)
        {
            if (bucket == null || bucket.Count < 2) return;

            var touchedControllers = new HashSet<AnimatorController>();
            foreach (var groupEntries in bucket.Where(e => e.transition != null && e.group != null).GroupBy(e => e.group.GroupId))
            {
                var group = groupEntries.First().group;
                if (group.controller == null) continue;

                if (ApplyGroupOrder(group, groupEntries.Select(e => e.transition).ToList()))
                    touchedControllers.Add(group.controller);
            }

            if (touchedControllers.Count > 0)
                SaveOwningAssets(touchedControllers.Cast<Object>().ToArray());

            RefreshSelection();
            RestoreRowSelection(listBucket, preservedSelection);
            _lastStructureSignature = ComputeStructureSignature();
            InternalEditorUtility.RepaintAllViews();
            Repaint();
            // Unity 標準の遷移一覧はエディタ生成時の並びを保持しているため作り直す
            EditorApplication.delayCall += () => ActiveEditorTracker.sharedTracker.ForceRebuild();
        }

        private static bool ApplyGroupOrder(TransitionGroup group, List<AnimatorTransitionBase> orderedTransitions)
        {
            if (group == null || group.controller == null || orderedTransitions == null || orderedTransitions.Count < 2)
                return false;

            return group.kind switch
            {
                GroupKind.State => group.sourceState != null &&
                                   AnimatorTransitionEditOperations.TryReorderStateTransitions(
                                       group.sourceState,
                                       orderedTransitions.OfType<AnimatorStateTransition>().ToList(),
                                       "Reorder State Transitions"),
                GroupKind.AnyState => group.stateMachine != null &&
                                      AnimatorTransitionEditOperations.TryReorderAnyStateTransitions(
                                          group.stateMachine,
                                          orderedTransitions.OfType<AnimatorStateTransition>().ToList(),
                                          "Reorder Any State Transitions"),
                GroupKind.Entry => group.stateMachine != null &&
                                   AnimatorTransitionEditOperations.TryReorderEntryTransitions(
                                       group.stateMachine,
                                       orderedTransitions.OfType<AnimatorTransition>().ToList(),
                                       "Reorder Entry Transitions"),
                GroupKind.StateMachineNode => group.stateMachine != null && group.sourceStateMachine != null &&
                                              AnimatorTransitionEditOperations.TryReorderStateMachineNodeTransitions(
                                                  group.stateMachine,
                                                  group.sourceStateMachine,
                                                  orderedTransitions.OfType<AnimatorTransition>().ToList(),
                                                  "Reorder StateMachine Node Transitions"),
                _ => false
            };
        }
    }
}
