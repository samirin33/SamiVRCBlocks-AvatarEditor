using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.ShortcutManagement;
using UnityEditorInternal;
using UnityEngine;
using Samirin33.AvatarEditor.Animation.Editor;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator 関連のショートカット（Unity のショートカット管理に登録）。
    /// キー割り当ては「Edit &gt; Shortcuts...」で変更できます（検索: Samirin）。
    /// </summary>
    public static class AnimatorBinding
    {
        private const string MenuPathConvergeToLast = "SBAvatarEditor/Animator Binding/新しいトランジションを作成、最後に収束";
        private const string MenuPathDivergeFromFirst = "SBAvatarEditor/Animator Binding/新しいトランジションを作成、最初から拡散";
        private const string MenuPathNewStateAtCenter = "SBAvatarEditor/Animator Binding/新しいステートを作成";

        private const string SameAssetDestinationWarning = "[AnimatorBinding] 遷移先は同じ Animator Controller アセット上である必要があります。";

        /// <summary>ショートカット ID（<see cref="ShortcutManager"/> / 設定画面と共通）。</summary>
        public static class ShortcutIds
        {
            public const string MergedCopy = "Samirin Animator Tools/Merged Copy";
            public const string MergedPasteOverwrite = "Samirin Animator Tools/Merged Paste Overwrite";
            public const string MergedPasteAdditive = "Samirin Animator Tools/Merged Paste Additive";
            /// <summary>複数: 最後に選んだステートへ収束 / 1件: Make Transition モード</summary>
            public const string NewTransitionConvergeToLast = "Samirin Animator Tools/New Transition Converge To Last";
            /// <summary>複数: 先頭から拡散（AnimatorState または Any State）/ 1件: Make Transition モード</summary>
            public const string NewTransitionDivergeFromFirst = "Samirin Animator Tools/New Transition Diverge From First";
            /// <summary>Animator グラフの表示中心に新規ステートを作成</summary>
            public const string NewStateAtCursor = "Samirin Animator Tools/New State At Screen Center";
        }

        /// <summary>ステート名変更ウィンドウの入力中は Animator のショートカットを無視する。</summary>
        private static void RunUnlessRenaming(Action action)
        {
            if (!AnimatorStateRenameWindow.IsOpen)
                action();
        }

        [Shortcut(ShortcutIds.MergedCopy, KeyCode.C, ShortcutModifiers.Alt)]
        public static void ShortcutMergedCopy() =>
            RunUnlessRenaming(AnimatorTransitionMultiCopy.PerformMergedCopyFromSelection);

        [Shortcut(ShortcutIds.MergedPasteOverwrite, KeyCode.V, ShortcutModifiers.Alt)]
        public static void ShortcutMergedPasteOverwrite() =>
            RunUnlessRenaming(AnimatorTransitionMultiCopy.PerformMergedPasteOverwriteFromSelection);

        [Shortcut(ShortcutIds.MergedPasteAdditive, KeyCode.A, ShortcutModifiers.Alt)]
        public static void ShortcutMergedPasteAdditive() =>
            RunUnlessRenaming(AnimatorTransitionMultiCopy.PerformMergedPasteAdditiveFromSelection);

        /// <summary>最後に選択したステートへ収束（複数）／1件なら Make Transition モード。</summary>
        [Shortcut(ShortcutIds.NewTransitionConvergeToLast, KeyCode.M, ShortcutModifiers.Alt)]
        public static void ShortcutNewTransitionConvergeToLast() =>
            RunUnlessRenaming(() => TryNewTransitionConvergeToLast());

        /// <summary>最初に選択したステートから拡散（複数）／1件なら Make Transition モード。</summary>
        [Shortcut(ShortcutIds.NewTransitionDivergeFromFirst, KeyCode.T)]
        public static void ShortcutNewTransitionDivergeFromFirst() =>
            RunUnlessRenaming(() => TryNewTransitionDivergeFromFirst());

        /// <summary>
        /// Animator グラフ上の表示中心（取得不能時は選択付近）に新規ステートを作成。
        /// Action ではなく Clutch にし、OS キーリピートで Begin が再発火しないようにする（離すまで 1 回のみ）。
        /// </summary>
        [ClutchShortcut(ShortcutIds.NewStateAtCursor, KeyCode.N)]
        public static void ShortcutNewStateAtCursor(ShortcutArguments args)
        {
            if (args.stage != ShortcutStage.Begin)
                return;
            RunUnlessRenaming(() => TryCreateNewStateAtCursor());
        }

        /// <summary>
        /// 選択が1つのときは Make Transition（矢印がカーソルについて次のクリックで確定）。2つ以上なら最後のステートへ収束するトランジションを追加。
        /// </summary>
        public static bool TryNewTransitionConvergeToLast() =>
            TryNewTransition(TryAddTransitionsConvergeToLastFromSelectionObjects, TryAddTransitionsConvergeToLastForStatesOnly);

        /// <summary>
        /// 選択が1つのときは <see cref="TryNewTransitionConvergeToLast"/> と同じく遷移先選択モード。
        /// 2つ以上で先頭が <see cref="AnimatorState"/> なら先頭から他へ通常トランジションを拡散。
        /// 先頭が Any State グラフノードなら、そのホストの Any State から 2 番目以降へ <see cref="AnimatorStateMachine.AddAnyStateTransition"/> で拡散。
        /// </summary>
        public static bool TryNewTransitionDivergeFromFirst() =>
            TryNewTransition(TryAddTransitionsDivergeFromFirstFromSelectionObjects, TryAddTransitionsDivergeFromFirstForStatesOnly);

        private static bool TryNewTransition(
            Func<Object[], bool> tryFromSelectionObjects,
            Func<IReadOnlyList<AnimatorState>, bool> tryForStatesOnly)
        {
            var objs = Selection.objects;
            if (objs != null && objs.Length >= 2 && tryFromSelectionObjects(objs))
                return true;

            var states = CollectAnimatorStatesInSelectionOrder();
            if (states.Count == 0)
            {
                if (AnimatorGraphAccess.TryBeginTransitionDragFromSelectedSpecialNode())
                    return true;
                if (AnimatorAnyStateGraphSelectionHelper.TryGetAnyStateHostStateMachine(out var anySm))
                    return AnimatorTransitionPickSession.BeginFromAnyState(anySm);

                Debug.LogWarning("[AnimatorBinding] AnimatorState か Any State を選択してください。");
                return false;
            }

            // 収束・拡散のどちらでも、単一ステート選択時は同じ「遷移先を次に選ぶ」モードに入る
            if (states.Count == 1)
                return AnimatorMakeTransitionModeInternal.TryEnterMakeTransitionPickMode(states[0]);

            return tryForStatesOnly(states);
        }

        private static List<AnimatorState> CollectAnimatorStatesInSelectionOrder()
        {
            var list = new List<AnimatorState>();
            var seen = new HashSet<int>();

            void TryAdd(Object o)
            {
                if (o is AnimatorState st && seen.Add(st.GetInstanceID()))
                    list.Add(st);
            }

            foreach (var o in Selection.objects)
                TryAdd(o);

            foreach (var id in Selection.instanceIDs)
                TryAdd(EditorUtility.InstanceIDToObject(id));

            if (list.Count == 0)
                TryAdd(Selection.activeObject);

            return list;
        }

        /// <summary>
        /// <paramref name="objs"/> の<strong>最後</strong>を遷移先（ステート / サブステートマシン / Exit）、
        /// それ以外の <see cref="AnimatorState"/> を遷移元として収束トランジションを追加。
        /// </summary>
        private static bool TryAddTransitionsConvergeToLastFromSelectionObjects(Object[] objs)
        {
            var destObj = objs[objs.Length - 1];
            if (!AnimatorGraphDestinationResolver.TryResolve(destObj, out var destState, out var destSm, out var toExit))
            {
                Debug.LogWarning("[AnimatorBinding] 遷移先を認識できませんでした（ステート・サブステートマシン・Exit ノードを最後に選択してください）。");
                return true;
            }

            var sources = new List<AnimatorState>();
            for (var i = 0; i < objs.Length - 1; i++)
            {
                if (objs[i] is AnimatorState st)
                    sources.Add(st);
            }

            if (sources.Count == 0)
            {
                Debug.LogWarning("[AnimatorBinding] 収束では、最後以外に遷移元の AnimatorState を1つ以上選択してください。");
                return true;
            }

            if (!ValidateSameController(sources, out var controller))
                return true;

            if (!ValidateDestinationSameControllerAsset(AssetDatabase.GetAssetPath(sources[0]), destState, destSm, toExit))
            {
                Debug.LogWarning(SameAssetDestinationWarning);
                return true;
            }

            AddTransitions(controller, "Create Transitions (Converge To Last)", 0, sources.Count, i =>
                {
                    var from = sources[i];
                    if (toExit)
                        return from.AddExitTransition();
                    if (destSm != null)
                        return from.AddTransition(destSm);
                    return from == destState ? null : from.AddTransition(destState);
                },
                "[AnimatorBinding] 収束用に追加したトランジションはありません（条件を満たしませんでした）。");
            return true;
        }

        /// <summary>
        /// <paramref name="objs"/> の<strong>先頭</strong>を遷移元（<see cref="AnimatorState"/> または Any State ノード）、2番目以降を遷移先として拡散。
        /// </summary>
        private static bool TryAddTransitionsDivergeFromFirstFromSelectionObjects(Object[] objs)
        {
            if (AnimatorAnyStateGraphSelectionHelper.TryResolveBestHostStateMachineFromAnyStateGraphNode(objs[0], out var anyHost) &&
                anyHost != null)
                return TryAddAnyStateTransitionsDivergeFromSelection(anyHost, objs);

            if (!(objs[0] is AnimatorState first))
            {
                Debug.LogWarning("[AnimatorBinding] 拡散では、最初に遷移元の AnimatorState または Any State を選択してください。");
                return true;
            }

            var path = AssetDatabase.GetAssetPath(first);
            var controller = AnimatorAssetQueries.LoadController(first);
            if (controller == null)
                return true;

            AddTransitions(controller, "Create Transitions (Diverge From First)", 1, objs.Length, i =>
                {
                    if (!TryResolveDestination(objs[i], path, out var destState, out var destSm, out var toExit))
                        return null;
                    if (toExit)
                        return first.AddExitTransition();
                    if (destSm != null)
                        return first.AddTransition(destSm);
                    return destState == first ? null : first.AddTransition(destState);
                },
                "[AnimatorBinding] 拡散用に追加したトランジションはありません（条件を満たしませんでした）。");
            return true;
        }

        /// <summary>
        /// 先頭が Any State ノード、2番目以降が遷移先のとき、ホストの Any State から各遷移先へ拡散。
        /// </summary>
        private static bool TryAddAnyStateTransitionsDivergeFromSelection(AnimatorStateMachine host, Object[] objs)
        {
            host = AnimatorAnyStateGraphSelectionHelper.ToLayerRoot(host);

            var path = AssetDatabase.GetAssetPath(host);
            var controller = AnimatorAssetQueries.LoadController(host);
            if (controller == null)
                return true;

            AddTransitions(controller, "Create Any State Transitions (Diverge From First)", 1, objs.Length, i =>
                {
                    if (!TryResolveDestination(objs[i], path, out var destState, out var destSm, out _, rejectExit: true))
                        return null;
                    if (destSm != null)
                        return destSm == host ? null : host.AddAnyStateTransition(destSm);
                    return host.AddAnyStateTransition(destState);
                },
                "[AnimatorBinding] Any State 拡散で追加したトランジションはありません（条件を満たしませんでした）。",
                anyStateHost: host);
            return true;
        }

        /// <summary>拡散の遷移先 1 件を解決する。使えない場合は警告を出して false。</summary>
        private static bool TryResolveDestination(
            Object obj,
            string controllerAssetPath,
            out AnimatorState destState,
            out AnimatorStateMachine destSm,
            out bool toExit,
            bool rejectExit = false)
        {
            if (!AnimatorGraphDestinationResolver.TryResolve(obj, out destState, out destSm, out toExit))
            {
                Debug.LogWarning($"[AnimatorBinding] 遷移先を認識できませんでした: {(obj != null ? obj.name : "(null)")}");
                return false;
            }

            if (rejectExit && toExit)
            {
                Debug.LogWarning("[AnimatorBinding] Any State から Exit ノードへのトランジションは Unity の Animator では作成できません。");
                return false;
            }

            if (!ValidateDestinationSameControllerAsset(controllerAssetPath, destState, destSm, toExit))
            {
                Debug.LogWarning(SameAssetDestinationWarning);
                return false;
            }

            return true;
        }

        /// <summary>各ステート（最後以外）から最後に選択したステートへ遷移を追加（選択がすべて <see cref="AnimatorState"/> のみのとき）。</summary>
        private static bool TryAddTransitionsConvergeToLastForStatesOnly(IReadOnlyList<AnimatorState> states)
        {
            var last = states[states.Count - 1];
            if (!ValidateSameController(states, out var controller))
                return false;

            AddTransitions(controller, "Create Transitions (Converge To Last)", 0, states.Count - 1,
                i => states[i] == last ? null : states[i].AddTransition(last),
                "[AnimatorBinding] 収束用に追加したトランジションはありません（最後と遷移元がすべて同一、または追加に失敗しました）。");
            return true;
        }

        /// <summary>先頭のステートから他の各ステートへ遷移を追加（選択がすべて <see cref="AnimatorState"/> のみのとき）。</summary>
        private static bool TryAddTransitionsDivergeFromFirstForStatesOnly(IReadOnlyList<AnimatorState> states)
        {
            var first = states[0];
            if (!ValidateSameController(states, out var controller))
                return false;

            AddTransitions(controller, "Create Transitions (Diverge From First)", 1, states.Count,
                i => states[i] == first ? null : first.AddTransition(states[i]),
                "[AnimatorBinding] 拡散用に追加したトランジションはありません（先頭と遷移先がすべて同一、または追加に失敗しました）。");
            return true;
        }

        /// <summary>
        /// [<paramref name="start"/>, <paramref name="end"/>) の各要素について <paramref name="add"/> で遷移を追加し、既定値を適用する。
        /// <paramref name="add"/> が null を返した要素は追加数に数えない。
        /// </summary>
        private static void AddTransitions(
            AnimatorController controller,
            string undoName,
            int start,
            int end,
            Func<int, AnimatorStateTransition> add,
            string noneAddedMessage,
            AnimatorStateMachine anyStateHost = null)
        {
            Undo.RegisterCompleteObjectUndo(controller, undoName);
            var added = 0;
            for (var i = start; i < end; i++)
            {
                try
                {
                    var tr = add(i);
                    if (tr == null)
                        continue;
                    AnimatorDefaultSetting.ApplyDefaultsToTransitionFromScript(tr);
                    added++;
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }

            if (added == 0)
            {
                Debug.Log(noneAddedMessage);
                return;
            }

            EditorUtility.SetDirty(controller);
            if (anyStateHost != null)
                AnimatorTransitionPickSession.RefreshAnimatorGraphAfterTransitionEdit(controller, anyStateHost);
            else
                RepaintAnimatorControllerGraph(controller);
        }

        private static bool ValidateDestinationSameControllerAsset(string controllerAssetPath, AnimatorState destState, AnimatorStateMachine destSm, bool toExit)
        {
            if (toExit) return !string.IsNullOrEmpty(controllerAssetPath);
            if (destState != null)
                return AssetDatabase.GetAssetPath(destState) == controllerAssetPath;
            if (destSm != null)
                return AssetDatabase.GetAssetPath(destSm) == controllerAssetPath;
            return false;
        }

        private static void RepaintAnimatorControllerGraph(AnimatorController controller)
        {
            if (controller != null)
                EditorUtility.SetDirty(controller);
            AnimatorGraphAccess.RebuildGraph();
            EditorApplication.delayCall += () => InternalEditorUtility.RepaintAllViews();
        }

        private static bool ValidateSameController(IReadOnlyList<AnimatorState> states, out AnimatorController controller)
        {
            controller = null;
            if (states == null || states.Count == 0) return false;
            var path = AssetDatabase.GetAssetPath(states[0]);
            if (string.IsNullOrEmpty(path))
            {
                Debug.LogWarning("[AnimatorBinding] AnimatorController のパスを取得できませんでした。");
                return false;
            }

            for (var i = 1; i < states.Count; i++)
            {
                if (AssetDatabase.GetAssetPath(states[i]) != path)
                {
                    Debug.LogWarning("[AnimatorBinding] 選択したステートは同一の Animator Controller アセット上である必要があります。");
                    return false;
                }
            }

            controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
            if (controller == null)
            {
                Debug.LogWarning("[AnimatorBinding] AnimatorController を読み込めませんでした。");
                return false;
            }

            return true;
        }

        public static bool TryCreateNewStateAtCursor()
        {
            if (!TryResolveTargetStateMachine(out var stateMachine, out var controller))
            {
                Debug.LogWarning("[AnimatorBinding] AnimatorState か AnimatorStateMachine を選択した状態で実行してください。");
                return false;
            }

            Vector2 position;
            var hasCenterPos = true;
            if (AnimatorGraphPatch.TryGetLastGraphMousePosition(stateMachine, out var mouse))
                position = mouse - new Vector2(100f, 20f);
            else if (!(hasCenterPos = TryGetAnimatorGraphCenterPosition(out position)))
                position = GetFallbackPosition(stateMachine);
            position = AnimatorGraphPatch.SnapToGrid(position);
            position = ResolveNonOverlappingStatePosition(stateMachine, position);

            var name = GetUniqueStateName(stateMachine, "New State");

            Undo.RegisterCompleteObjectUndo(controller, "Create State At Cursor");
            var created = stateMachine.AddState(name, position);
            AnimatorDefaultSetting.ApplyDefaultsToStateFromScript(created);
            EditorUtility.SetDirty(controller);

            Selection.activeObject = created;
            Debug.Log(
                hasCenterPos
                    ? $"[AnimatorBinding] Animator グラフのカーソル位置にステートを作成しました: {created.name}"
                    : $"[AnimatorBinding] カーソル位置を取得できなかったため、フォールバック位置にステートを作成しました: {created.name}",
                created);
            return true;
        }

        private static bool TryResolveTargetStateMachine(out AnimatorStateMachine stateMachine, out AnimatorController controller)
        {
            stateMachine = null;
            controller = null;

            if (Selection.activeObject is AnimatorStateMachine sm)
                stateMachine = sm;
            else if (Selection.activeObject is AnimatorState st)
                stateMachine = AnimatorAssetQueries.FindParentStateMachine(st);
            else
            {
                foreach (var o in Selection.objects)
                {
                    if (o is AnimatorStateMachine s)
                    {
                        stateMachine = s;
                        break;
                    }

                    if (o is AnimatorState state)
                    {
                        stateMachine = AnimatorAssetQueries.FindParentStateMachine(state);
                        if (stateMachine != null)
                            break;
                    }
                }
            }

            if (stateMachine == null)
                return false;

            controller = AnimatorAssetQueries.LoadController(stateMachine);
            return controller != null;
        }

        private static string GetUniqueStateName(AnimatorStateMachine stateMachine, string baseName)
        {
            var names = new HashSet<string>();
            foreach (var child in stateMachine.states)
            {
                if (child.state != null && !string.IsNullOrEmpty(child.state.name))
                    names.Add(child.state.name);
            }

            if (!names.Contains(baseName))
                return baseName;

            var index = 1;
            while (names.Contains($"{baseName} {index}"))
                index++;
            return $"{baseName} {index}";
        }

        private static Vector2 GetFallbackPosition(AnimatorStateMachine stateMachine)
        {
            var states = stateMachine.states;
            if (states == null || states.Length == 0)
                return Vector2.zero;

            return states[states.Length - 1].position + new Vector3(240f, 0f, 0f);
        }

        private static Vector2 ResolveNonOverlappingStatePosition(AnimatorStateMachine stateMachine, Vector2 desiredPosition)
        {
            if (stateMachine == null) return desiredPosition;

            const float epsilon = 0.01f;
            const int maxAttempts = 500;
            var offset = new Vector2(40f, 30f);
            var position = desiredPosition;

            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                var p = position;
                var overlapped = Array.Exists(stateMachine.states, child =>
                    child.state != null &&
                    Mathf.Abs(child.position.x - p.x) <= epsilon &&
                    Mathf.Abs(child.position.y - p.y) <= epsilon);
                if (!overlapped)
                    return position;

                position += offset;
            }

            return position;
        }

        private static readonly string[] GraphCenterMemberNames =
        {
            "m_ViewCenter", "viewCenter", "m_GraphCenter", "graphCenter", "m_Center", "center", "m_ContentCenter", "contentCenter"
        };

        private static bool TryGetAnimatorGraphCenterPosition(out Vector2 position)
        {
            position = default;
            var window = AnimatorMakeTransitionModeInternal.FindAnimatorWindow();
            return window != null &&
                   TryGetVector2WithLikelyNames(window, out position, 0, new HashSet<object>(ReferenceEqualityComparer.Instance));
        }

        private static bool TryGetVector2WithLikelyNames(object root, out Vector2 value, int depth, HashSet<object> visited)
        {
            value = default;
            if (root == null || depth > 4 || !visited.Add(root)) return false;

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var type = root.GetType();

            foreach (var name in GraphCenterMemberNames)
            {
                var field = type.GetField(name, flags);
                if (field != null && field.FieldType == typeof(Vector2))
                {
                    value = (Vector2)field.GetValue(root);
                    return true;
                }

                var prop = type.GetProperty(name, flags);
                if (prop != null && prop.PropertyType == typeof(Vector2) && prop.CanRead)
                {
                    value = (Vector2)prop.GetValue(root);
                    return true;
                }
            }

            foreach (var field in type.GetFields(flags))
            {
                var fieldValue = field.GetValue(root);
                if (fieldValue == null) continue;
                if (field.FieldType.IsPrimitive || field.FieldType == typeof(string)) continue;

                if (TryGetVector2WithLikelyNames(fieldValue, out value, depth + 1, visited))
                    return true;
            }

            return false;
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new();

            public new bool Equals(object x, object y) => ReferenceEquals(x, y);

            public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }

        [InitializeOnLoadMethod]
        private static void SyncMenuHotkeysFromCurrentShortcutSettings()
        {
            AnimatorMenuHotkeyDisplay.TrySetFromShortcutId(MenuPathConvergeToLast, ShortcutIds.NewTransitionConvergeToLast);
            AnimatorMenuHotkeyDisplay.TrySetFromShortcutId(MenuPathDivergeFromFirst, ShortcutIds.NewTransitionDivergeFromFirst);
            AnimatorMenuHotkeyDisplay.TrySetFromShortcutId(MenuPathNewStateAtCenter, ShortcutIds.NewStateAtCursor);
        }

        [MenuItem("SBAvatarEditor/Settings/Animator Binding", false, 10)]
        public static void OpenAnimatorBindingPreferences()
        {
            SettingsService.OpenUserPreferences("Preferences/Samirin Editor Tools/Animator Binding");
        }
    }

    /// <summary>
    /// <see cref="ShortcutManager"/> の現在の割当を <c>Menu.SetHotkey</c> へ反映し、メニュー上は <c>(表記)</c> 形式にする。
    /// </summary>
    internal static class AnimatorMenuHotkeyDisplay
    {
        private static readonly MethodInfo SetHotkeyMethod = typeof(MenuItem).Assembly.GetType("UnityEditor.Menu")?.GetMethod(
            "SetHotkey",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new[] { typeof(string), typeof(string) },
            null);

        public static void TrySetFromShortcutId(string menuPath, string shortcutId)
        {
            if (string.IsNullOrEmpty(menuPath) || string.IsNullOrEmpty(shortcutId) || SetHotkeyMethod == null)
                return;

            var hotkeyText = ShortcutManager.instance.GetShortcutBinding(shortcutId).ToString();
            var display = string.IsNullOrWhiteSpace(hotkeyText) ? "" : $"({hotkeyText})";
            SetHotkeyMethod.Invoke(null, new object[] { menuPath, display });
        }
    }
}
