using System;
using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        private void DrawTransitionSettingsEditor()
        {
            var rows = GetTransitionRowsForSettingsPanel();
            if (rows.Count == 0)
                return;

            EditorGUILayout.Space(8f);
            AnimatorUi.BeginSection();

            var sig = BuildSelectionSignature(rows);
            if (sig != _lastConditionBufferSignature)
            {
                // 行選択は次 Layout で確定済み。ここではバッファだけ差し替える。
                // 編集中テキストは ReleasePendingTransitionTextFocus 側で先に確定している。
                if (EditorGUIUtility.editingTextField)
                    CommitActiveTextFieldAndClearFocus();
                _lastConditionBufferSignature = sig;
                SyncConditionBufferFromTransition(rows[0].transition);
            }

            var transitions = rows.Select(r => r.transition).Where(t => t != null).ToList();
            var stateTransitions = transitions.OfType<AnimatorStateTransition>().ToList();

            EditorGUILayout.BeginVertical();
            if (stateTransitions.Count > 0)
            {
                if (stateTransitions.Count < transitions.Count)
                    SamirinUi.Message(
                        "ブレンド／中断の各項目は AnimatorStateTransition にのみ適用されます（Entry 等は対象外）。",
                        MessageType.Info);
                DrawAnimatorStateTransitionBlendFields(stateTransitions);
            }
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(4f);
            AnimatorUi.BeginSection();
            EditorGUILayout.LabelField("条件", EditorStyles.label);
            DrawConditionListEditor(transitions);
            EditorGUILayout.EndVertical();

            EditorGUILayout.EndVertical();
        }

        /// <summary>指定バケットの行を index 昇順で返す（範囲外は除外）。</summary>
        private List<TransitionRow> GetRowsAt(FocusedListBucket bucket, IEnumerable<int> indices)
        {
            var list = GetBucketRows(bucket);
            if (list == null || indices == null)
                return new List<TransitionRow>();
            return indices.OrderBy(i => i).Where(i => i >= 0 && i < list.Count).Select(i => list[i]).ToList();
        }

        private List<TransitionRow> GetSelectedRows() => GetRowsAt(_selectionBucket, _selectedRowIndices);

        private List<AnimatorTransitionBase> GetSelectedTransitions() =>
            GetSelectedRows().Select(r => r.transition).Where(t => t != null).ToList();

        /// <summary>
        /// 番号で選択された行。未選択時は、Unity 上でトランジションが選ばれていれば一覧の先頭（外向きを優先）を 1 件だけ返す。
        /// Animator ステートのみが選ばれている間は空（一覧で行を選ぶまでトランジション設定を出さない）。
        /// </summary>
        private List<TransitionRow> GetTransitionRowsForSettingsPanel()
        {
            var selected = GetSelectedRows();
            if (selected.Count > 0)
                return selected;

            if ((HasSelectionOfType<AnimatorState>() || HasSelectionOfType<AnimatorStateMachine>()) &&
                !HasSelectionOfType<AnimatorTransitionBase>())
                return new List<TransitionRow>();

            var row = TryGetFirstTransitionRowForUnitySelectedSameSrcDstTransition()
                      ?? _outgoing.FirstOrDefault()
                      ?? _incoming.FirstOrDefault();
            return row != null ? new List<TransitionRow> { row } : new List<TransitionRow>();
        }

        /// <summary>
        /// Unity で選ばれているトランジションの遷移元 / 遷移先がすべて同じなら、
        /// 一覧（外向き → 内向き）でその組み合わせに一致する先頭 1 件を返す。
        /// </summary>
        private TransitionRow TryGetFirstTransitionRowForUnitySelectedSameSrcDstTransition()
        {
            var seen = new HashSet<int>();
            var selectedTransitions = EnumerateSelectionObjects()
                .OfType<AnimatorTransitionBase>()
                .Where(tr => seen.Add(tr.GetInstanceID()))
                .ToList();
            if (selectedTransitions.Count == 0)
                return null;

            Object srcStateObj = null;
            Object dstStateObj = null;
            TransitionRow fallbackRow = null;

            foreach (var selectedTr in selectedTransitions)
            {
                var selectedTrId = selectedTr.GetInstanceID();
                var selectedRow = FindRowByTransitionId(_outgoing, selectedTrId) ??
                                  FindRowByTransitionId(_incoming, selectedTrId);
                if (selectedRow?.transition == null)
                    return null;

                ResolveEndpoints(selectedRow.group, selectedRow.transition, out _, out var srcObj, out _, out var dstObj);
                if (srcObj == null || dstObj == null)
                    return null;

                if (srcStateObj == null)
                {
                    srcStateObj = srcObj;
                    dstStateObj = dstObj;
                    fallbackRow = selectedRow;
                }
                else if (!ReferenceEquals(srcStateObj, srcObj) || !ReferenceEquals(dstStateObj, dstObj))
                {
                    return null;
                }
            }

            if (srcStateObj == null || dstStateObj == null)
                return null;

            foreach (var row in _outgoing.Concat(_incoming))
            {
                if (row?.transition == null) continue;
                ResolveEndpoints(row.group, row.transition, out _, out var rowSrc, out _, out var rowDst);
                if (rowSrc != null && rowDst != null &&
                    ReferenceEquals(rowSrc, srcStateObj) &&
                    ReferenceEquals(rowDst, dstStateObj))
                    return row;
            }

            return fallbackRow;
        }

        private static TransitionRow FindRowByTransitionId(List<TransitionRow> rows, int transitionId) =>
            rows?.FirstOrDefault(r => r.transition != null && r.transition.GetInstanceID() == transitionId);

        private static string BuildSelectionSignature(List<TransitionRow> rows)
        {
            if (rows == null || rows.Count == 0)
                return "";
            return string.Join("|", rows.Select(r => r.transition != null ? r.transition.GetInstanceID() : 0));
        }

        /// <summary>
        /// 編集中テキストのフォーカスを外す。値の書き戻しは、フォーカスを外す前にフィールドを描画した側で行う。
        /// </summary>
        private static void CommitActiveTextFieldAndClearFocus()
        {
            if (!EditorGUIUtility.editingTextField && GUIUtility.keyboardControl == 0)
                return;

            EditorGUIUtility.editingTextField = false;
            GUI.FocusControl(null);
            GUIUtility.keyboardControl = 0;
        }

        /// <summary>
        /// テキスト確定用に遅延した行選択を、コントロール数が揃う Layout で反映する。
        /// </summary>
        private void ApplyPendingTransitionRowSelectionOnLayout()
        {
            if (!_pendingTransitionSelectionActive || Event.current.type != EventType.Layout)
                return;

            _pendingTransitionSelectionActive = false;
            CommitActiveTextFieldAndClearFocus();
            SetRowSelection(_pendingSelectionBucket, _pendingSelectedRowIndices, _pendingSelectionIsOutgoing);
            _lastConditionBufferSignature = "";
        }

        /// <summary>
        /// 遅延選択のクリック／再描画では、いまのトランジション向けフィールドを描いたあとでフォーカスを外す。
        /// </summary>
        private void ReleasePendingTransitionTextFocus()
        {
            if (!_pendingTransitionSelectionActive || Event.current.type == EventType.Layout)
                return;

            CommitActiveTextFieldAndClearFocus();
        }

        private static void RegisterUndoTransitions(IEnumerable<AnimatorTransitionBase> transitions, string name)
        {
            foreach (var c in CollectAnimatorControllers(transitions))
                Undo.RegisterCompleteObjectUndo(c, name);
            // 条件はトランジション側のプロパティなので、サブアセットにも Undo を付けて確実に残す
            var trs = transitions.Where(t => t != null).Cast<Object>().Distinct().ToArray();
            if (trs.Length > 0)
                Undo.RecordObjects(trs, name);
        }

        private static void MarkTransitionsDirty(IEnumerable<AnimatorTransitionBase> transitions)
        {
            foreach (var c in CollectAnimatorControllers(transitions))
                EditorUtility.SetDirty(c);
        }

        private static List<AnimatorController> CollectAnimatorControllers(IEnumerable<AnimatorTransitionBase> transitions) =>
            transitions.Select(AnimatorTransitionEditOperations.GetController).Where(c => c != null).Distinct().ToList();

        private void DrawAnimatorStateTransitionBlendFields(List<AnimatorStateTransition> asts)
        {
            if (asts == null || asts.Count == 0)
                return;

            T? GetCommon<T>(Func<AnimatorStateTransition, T> read) where T : struct
            {
                var vals = asts.Select(read).Distinct().ToList();
                return vals.Count == 1 ? vals[0] : (T?)null;
            }

            // labelWidth 指定時は横並びに収めるためラベル幅を一時的に縮める
            void Apply<T>(Func<AnimatorStateTransition, T> read, Action<AnimatorStateTransition, T> write, string label,
                Func<string, T, T> field, float? labelWidth = null, string secondsHint = null) where T : struct
            {
                var common = GetCommon(read);
                var prevLabelWidth = EditorGUIUtility.labelWidth;
                if (labelWidth.HasValue)
                    EditorGUIUtility.labelWidth = labelWidth.Value;
                EditorGUI.showMixedValue = !common.HasValue;
                EditorGUI.BeginChangeCheck();
                var v = field(label, common ?? default);
                EditorGUI.showMixedValue = false;
                if (labelWidth.HasValue)
                    EditorGUIUtility.labelWidth = prevLabelWidth;
                if (!string.IsNullOrEmpty(secondsHint))
                    GUILayout.Label(secondsHint, EditorStyles.miniLabel, GUILayout.Width(56f));
                if (!EditorGUI.EndChangeCheck())
                    return;
                RegisterUndoTransitions(asts, label);
                foreach (var a in asts)
                    write(a, v);
                MarkTransitionsDirty(asts);
            }

            void ApplyBool(Func<AnimatorStateTransition, bool> read, Action<AnimatorStateTransition, bool> write,
                string label, float? labelWidth = null) =>
                Apply(read, write, label, (l, v) => EditorGUILayout.Toggle(l, v), labelWidth);

            void ApplyFloat(Func<AnimatorStateTransition, float> read, Action<AnimatorStateTransition, float> write,
                string label, float? labelWidth = null, string secondsHint = null) =>
                Apply(read, write, label, (l, v) => EditorGUILayout.FloatField(l, v), labelWidth, secondsHint);

            TryGetCommonTransitionClipLengths(asts, out var sourceLen, out var destLen);
            var hasExitTime = GetCommon(a => a.hasExitTime);
            var fixedDuration = GetCommon(a => a.hasFixedDuration);
            var exitTime = GetCommon(a => a.exitTime);
            var duration = GetCommon(a => a.duration);
            var offset = GetCommon(a => a.offset);
            // Fixed Duration オン時は Duration 自体が秒。オフ時は遷移元 Clip 長に対する正規化時間
            var durationHint = fixedDuration == true
                ? FormatSecondsHint(duration)
                : FormatNormalizedSecondsHint(duration, sourceLen);

            using (new EditorGUILayout.HorizontalScope())
            {
                ApplyBool(a => a.hasExitTime, (a, v) => a.hasExitTime = v, "Has Exit Time", 96f);
                using (new EditorGUI.DisabledScope(hasExitTime != true))
                {
                    ApplyFloat(a => a.exitTime, (a, v) => a.exitTime = v, "Exit Time", 64f,
                        hasExitTime == true ? FormatNormalizedSecondsHint(exitTime, sourceLen) : null);
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                ApplyFloat(a => a.duration, (a, v) => a.duration = v, "Duration", 64f, durationHint);
                ApplyBool(a => a.hasFixedDuration, (a, v) => a.hasFixedDuration = v, "Fixed", 40f);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                ApplyFloat(a => a.offset, (a, v) => a.offset = v, "Offset",
                    secondsHint: FormatNormalizedSecondsHint(offset, destLen));
            }

            Apply(a => a.interruptionSource, (a, v) => a.interruptionSource = v, "Interruption Source",
                (l, v) => (TransitionInterruptionSource)EditorGUILayout.EnumPopup(l, v));
            var interruptionSource = GetCommon(a => a.interruptionSource);
            if (interruptionSource.HasValue && interruptionSource.Value != TransitionInterruptionSource.None)
                ApplyBool(a => a.orderedInterruption, (a, v) => a.orderedInterruption = v, "Ordered Interruption");

            if (asts.All(AnimatorTransitionEditOperations.IsAnyStateTransition))
                ApplyBool(a => a.canTransitionToSelf, (a, v) => a.canTransitionToSelf = v, "Can Transition To Self");
        }

        /// <summary>
        /// 選択トランジションで共通の遷移元 / 遷移先 Clip 長を返す。混在や BlendTree / 不明時は 0。
        /// </summary>
        private static void TryGetCommonTransitionClipLengths(
            List<AnimatorStateTransition> asts, out float sourceLen, out float destLen)
        {
            sourceLen = 0f;
            destLen = 0f;
            if (asts == null || asts.Count == 0)
                return;

            float? commonSource = null;
            float? commonDest = null;
            foreach (var t in asts)
            {
                var src = GetStateClipLength(FindGroup(t)?.sourceState);
                var dst = GetStateClipLength(t.destinationState);
                commonSource = commonSource == null ? src : (Mathf.Approximately(commonSource.Value, src) ? commonSource : -1f);
                commonDest = commonDest == null ? dst : (Mathf.Approximately(commonDest.Value, dst) ? commonDest : -1f);
            }

            sourceLen = commonSource is > 0f ? commonSource.Value : 0f;
            destLen = commonDest is > 0f ? commonDest.Value : 0f;
        }

        private static float GetStateClipLength(AnimatorState state)
        {
            if (state == null)
                return 0f;
            var motion = state.motion;
            var controller = ResolveOwningController(state);
            if (controller != null)
            {
                var layer = AnimatorGraphAccess.SelectedLayerIndex;
                if (layer >= 0 && layer < controller.layers.Length)
                    motion = controller.GetStateEffectiveMotion(state, layer) ?? motion;
            }

            return motion is AnimationClip clip ? Mathf.Max(0f, clip.length) : 0f;
        }

        private static string FormatSecondsHint(float? seconds) =>
            seconds.HasValue ? $"{seconds.Value:0.00}s" : null;

        /// <summary>正規化時間 × Clip 長 を秒表示にする。Clip 長が不明・混在なら null。</summary>
        private static string FormatNormalizedSecondsHint(float? normalized, float clipLength)
        {
            if (!normalized.HasValue || clipLength <= 0f)
                return null;
            return $"{normalized.Value * clipLength:0.00}s";
        }
    }
}
