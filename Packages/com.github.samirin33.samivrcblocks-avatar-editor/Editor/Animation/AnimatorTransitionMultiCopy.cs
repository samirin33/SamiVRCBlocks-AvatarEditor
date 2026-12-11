using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator のトランジションについて、選択をまとめてコピー・ペーストする。
    /// Unity 2022.3 ではタイミング系は <see cref="AnimatorStateTransition"/> のみ（Any State 遷移も同型）。
    /// <see cref="AnimatorTransition"/>（Entry 等）は条件のみが API 上取り扱える。
    /// ショートカット、またはインスペクター等でトランジションを右クリックしたときの CONTEXT メニューから実行する。
    /// </summary>
    public static class AnimatorTransitionMultiCopy
    {
        private const string MenuContextStateCopy = "CONTEXT/AnimatorStateTransition/トランジション設定をまとめてコピー";
        private const string MenuContextStatePasteOverwrite = "CONTEXT/AnimatorStateTransition/トランジション設定をまとめて上書きペースト";
        private const string MenuContextStatePasteAdditive = "CONTEXT/AnimatorStateTransition/トランジション設定をまとめて追加ペースト";
        private const string MenuContextEntryCopy = "CONTEXT/AnimatorTransition/トランジション設定をまとめてコピー";
        private const string MenuContextEntryPasteOverwrite = "CONTEXT/AnimatorTransition/トランジション設定をまとめて上書きペースト";
        private const string MenuContextEntryPasteAdditive = "CONTEXT/AnimatorTransition/トランジション設定をまとめて追加ペースト";
        private const string MenuToolsCopy = "SBAvatarEditor/Animator Binding/トランジション設定をまとめてコピー";
        private const string MenuToolsPasteOverwrite = "SBAvatarEditor/Animator Binding/トランジション設定をまとめて上書きペースト";
        private const string MenuToolsPasteAdditive = "SBAvatarEditor/Animator Binding/トランジション設定をまとめて追加ペースト";

        private const string EditorPrefsKey = "SamirinEditorTools.AnimatorTransitionMultiCopy.Json";

        private static string ClipboardJson
        {
            get => EditorPrefs.GetString(EditorPrefsKey, "");
            set => EditorPrefs.SetString(EditorPrefsKey, value ?? "");
        }

        public static bool HasClipboard => !string.IsNullOrEmpty(ClipboardJson);

        private enum PasteMode
        {
            /// <summary>条件・ブレンド等をクリップボードで置き換え。</summary>
            Overwrite,
            /// <summary>既存トランジションには条件のみ追加。新規作成したトランジションにはクリップボードをそのまま適用。</summary>
            Additive
        }

        [Serializable]
        private sealed class ClipboardPayload
        {
            public AnimatorTransitionEditOperations.TransitionSettings[] items =
                Array.Empty<AnimatorTransitionEditOperations.TransitionSettings>();
        }

        /// <param name="command">CONTEXT から呼ぶときは指定。ショートカットからは null。</param>
        private static List<AnimatorTransitionBase> GetOrderedSelection(MenuCommand command, Func<Object, bool> filter)
        {
            var list = new List<AnimatorTransitionBase>();
            var seen = new HashSet<int>();

            void TryAdd(Object o)
            {
                if (o == null || !filter(o) || !(o is AnimatorTransitionBase tb)) return;
                if (seen.Add(tb.GetInstanceID()))
                    list.Add(tb);
            }

            foreach (var o in Selection.objects)
                TryAdd(o);

            // Selection.objects に含まれないサブアセットがある環境向けに instanceID でも拾う
            foreach (var id in Selection.instanceIDs)
                TryAdd(EditorUtility.InstanceIDToObject(id));

            if (list.Count == 0)
                TryAdd(command != null ? command.context : Selection.activeObject);

            return list;
        }

        /// <summary>Entry 等の <see cref="AnimatorTransition"/>（ステート間の <see cref="AnimatorStateTransition"/> は除外）。</summary>
        private static bool IsEntryTransition(Object o) => o is AnimatorTransition && !(o is AnimatorStateTransition);

        private static bool IsStateTransition(Object o) => o is AnimatorStateTransition;

        private static bool IsAnyKnownTransition(Object o) => o is AnimatorTransitionBase;

        private static void CopyFromSelection(MenuCommand command, Func<Object, bool> filter)
        {
            var list = GetOrderedSelection(command, filter);
            if (list.Count == 0) return;

            var items = new AnimatorTransitionEditOperations.TransitionSettings[list.Count];
            for (var i = 0; i < list.Count; i++)
                items[i] = AnimatorTransitionEditOperations.Capture(list[i]);
            WriteClipboard(items);
        }

        private static void WriteClipboard(AnimatorTransitionEditOperations.TransitionSettings[] items) =>
            ClipboardJson = JsonUtility.ToJson(new ClipboardPayload { items = items });

        private static void PasteToSelection(MenuCommand command, Func<Object, bool> filter, PasteMode mode) =>
            PasteToTargetList(GetOrderedSelection(command, filter), mode, filter);

        /// <summary>
        /// クリップボードを指定トランジション列に適用する。クリップボードの件数に足りない分は先頭と同じトポロジで新規作成する。
        /// </summary>
        private static void PasteToTargetList(
            IReadOnlyList<AnimatorTransitionBase> selected,
            PasteMode mode,
            Func<Object, bool> filter)
        {
            var clip = GetMergedClipboardItems();
            if (clip.Count == 0) return;
            if (selected == null || selected.Count == 0) return;

            var controller = AnimatorTransitionEditOperations.GetController(selected[0]);
            var loc = AnimatorTransitionEditOperations.FindTransitionLocation(selected[0], controller);

            var work = new List<(AnimatorTransitionBase tr, bool isNew)>();
            foreach (var t in selected)
                work.Add((t, false));

            var guard = 0;
            while (work.Count < clip.Count && loc != null && guard < 512)
            {
                guard++;
                var neu = AnimatorTransitionEditOperations.TryCreateParallelTransition(loc);
                if (neu == null || !filter(neu))
                {
                    Debug.LogWarning(
                        "[AnimatorTransitionMultiCopy] クリップボード件数に足りない分のトランジションを追加できませんでした（先頭選択と同一トポロジで作成する必要があります）。");
                    break;
                }

                work.Add((neu, true));
            }

            var controllers = new HashSet<AnimatorController>();
            foreach (var (tr, _) in work)
            {
                var c = AnimatorTransitionEditOperations.GetController(tr);
                if (c != null) controllers.Add(c);
            }

            foreach (var c in controllers)
                Undo.RegisterCompleteObjectUndo(c, mode == PasteMode.Overwrite
                    ? "トランジション設定をまとめて上書きペースト"
                    : "トランジション設定をまとめて追加ペースト");

            // 選択・生成したすべてのトランジションに適用（クリップボードは i % clip.Count で巡回）
            for (var i = 0; i < work.Count; i++)
            {
                var (tr, isNew) = work[i];
                var src = clip[i % clip.Count];
                if (mode == PasteMode.Overwrite || isNew)
                    AnimatorTransitionEditOperations.ApplyOverwrite(tr, src);
                else
                    AnimatorTransitionEditOperations.ApplyAdditiveConditionsOnly(tr, src);

                AnimatorTransitionEditOperations.MarkControllerDirty(tr);
            }
        }

        private static bool ValidateCopy(MenuCommand command, Func<Object, bool> filter)
        {
            SyncMenuHotkeyDisplayFromShortcutSettings();
            return GetOrderedSelection(command, filter).Count > 0;
        }

        private static bool ValidatePaste(MenuCommand command, Func<Object, bool> filter)
        {
            SyncMenuHotkeyDisplayFromShortcutSettings();
            return HasClipboard && GetOrderedSelection(command, filter).Count > 0;
        }

        [InitializeOnLoadMethod]
        private static void SyncMenuHotkeyDisplayFromShortcutSettings()
        {
            foreach (var (copy, overwrite, additive) in new[]
                     {
                         (MenuContextStateCopy, MenuContextStatePasteOverwrite, MenuContextStatePasteAdditive),
                         (MenuContextEntryCopy, MenuContextEntryPasteOverwrite, MenuContextEntryPasteAdditive),
                         (MenuToolsCopy, MenuToolsPasteOverwrite, MenuToolsPasteAdditive)
                     })
            {
                AnimatorMenuHotkeyDisplay.TrySetFromShortcutId(copy, AnimatorBinding.ShortcutIds.MergedCopy);
                AnimatorMenuHotkeyDisplay.TrySetFromShortcutId(overwrite, AnimatorBinding.ShortcutIds.MergedPasteOverwrite);
                AnimatorMenuHotkeyDisplay.TrySetFromShortcutId(additive, AnimatorBinding.ShortcutIds.MergedPasteAdditive);
            }
        }

        // --- AnimatorStateTransition（ステート間・Any State 含む） ---

        [MenuItem(MenuContextStateCopy, false, 400)]
        private static void CopyStateTransitions(MenuCommand command) => CopyFromSelection(command, IsStateTransition);

        [MenuItem(MenuContextStateCopy, true)]
        private static bool CopyStateTransitionsValidate(MenuCommand command) => ValidateCopy(command, IsStateTransition);

        [MenuItem(MenuContextStatePasteOverwrite, false, 401)]
        private static void PasteStateTransitionsOverwrite(MenuCommand command) =>
            PasteToSelection(command, IsStateTransition, PasteMode.Overwrite);

        [MenuItem(MenuContextStatePasteOverwrite, true)]
        private static bool PasteStateTransitionsOverwriteValidate(MenuCommand command) => ValidatePaste(command, IsStateTransition);

        [MenuItem(MenuContextStatePasteAdditive, false, 402)]
        private static void PasteStateTransitionsAdditive(MenuCommand command) =>
            PasteToSelection(command, IsStateTransition, PasteMode.Additive);

        [MenuItem(MenuContextStatePasteAdditive, true)]
        private static bool PasteStateTransitionsAdditiveValidate(MenuCommand command) => ValidatePaste(command, IsStateTransition);

        // --- AnimatorTransition（Entry 等・タイミング API なし） ---

        [MenuItem(MenuContextEntryCopy, false, 400)]
        private static void CopyAnimatorTransitions(MenuCommand command) => CopyFromSelection(command, IsEntryTransition);

        [MenuItem(MenuContextEntryCopy, true)]
        private static bool CopyAnimatorTransitionsValidate(MenuCommand command) => ValidateCopy(command, IsEntryTransition);

        [MenuItem(MenuContextEntryPasteOverwrite, false, 401)]
        private static void PasteAnimatorTransitionsOverwrite(MenuCommand command) =>
            PasteToSelection(command, IsEntryTransition, PasteMode.Overwrite);

        [MenuItem(MenuContextEntryPasteOverwrite, true)]
        private static bool PasteAnimatorTransitionsOverwriteValidate(MenuCommand command) => ValidatePaste(command, IsEntryTransition);

        [MenuItem(MenuContextEntryPasteAdditive, false, 402)]
        private static void PasteAnimatorTransitionsAdditive(MenuCommand command) =>
            PasteToSelection(command, IsEntryTransition, PasteMode.Additive);

        [MenuItem(MenuContextEntryPasteAdditive, true)]
        private static bool PasteAnimatorTransitionsAdditiveValidate(MenuCommand command) => ValidatePaste(command, IsEntryTransition);

        #region 公開 API（ショートカット・AnimatorBinding からの呼び出し用）

        /// <summary>選択中の <see cref="AnimatorTransitionBase"/> をまとめてコピー。</summary>
        public static void PerformMergedCopyFromSelection() => CopyFromSelection(null, IsAnyKnownTransition);

        public static void PerformMergedPasteOverwriteFromSelection() =>
            PasteToSelection(null, IsAnyKnownTransition, PasteMode.Overwrite);

        public static void PerformMergedPasteAdditiveFromSelection() =>
            PasteToSelection(null, IsAnyKnownTransition, PasteMode.Additive);

        /// <summary>単一トランジションの設定を、まとめてコピーと同じクリップボード形式で保存する。</summary>
        public static void CopyMergedSettings(AnimatorTransitionBase transition)
        {
            if (transition == null) return;
            WriteClipboard(new[] { AnimatorTransitionEditOperations.Capture(transition) });
        }

        public static bool TryPasteMergedOverwrite(AnimatorTransitionBase target) => TryPasteMerged(target, PasteMode.Overwrite);

        public static bool TryPasteMergedAdditive(AnimatorTransitionBase target) => TryPasteMerged(target, PasteMode.Additive);

        private static bool TryPasteMerged(AnimatorTransitionBase target, PasteMode mode)
        {
            if (target == null || !HasClipboard) return false;
            PasteToTargetList(new List<AnimatorTransitionBase> { target }, mode, IsAnyKnownTransition);
            return true;
        }

        /// <summary>現在のクリップボードに格納されているコピー件（まとめてコピーと同一形式）。</summary>
        public static IReadOnlyList<AnimatorTransitionEditOperations.TransitionSettings> GetMergedClipboardItems()
        {
            if (!HasClipboard) return Array.Empty<AnimatorTransitionEditOperations.TransitionSettings>();
            var payload = JsonUtility.FromJson<ClipboardPayload>(ClipboardJson);
            if (payload?.items == null || payload.items.Length == 0)
                return Array.Empty<AnimatorTransitionEditOperations.TransitionSettings>();
            return payload.items;
        }

        #endregion
    }
}
