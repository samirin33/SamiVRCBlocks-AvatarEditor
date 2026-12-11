using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using Samirin33.AvatarEditor.Animation.Editor;
using Object = UnityEngine.Object;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// グラフ上で選ばれた遷移先（通常ステート / サブステートマシン / Exit ノード）を解決する。
    /// </summary>
    internal static class AnimatorGraphDestinationResolver
    {
        public static bool TryResolve(Object selected, out AnimatorState destState, out AnimatorStateMachine destStateMachine, out bool toExit)
        {
            destState = selected as AnimatorState;
            destStateMachine = selected as AnimatorStateMachine;
            toExit = destState == null && destStateMachine == null && IsAnimatorExitGraphNode(selected);
            return destState != null || destStateMachine != null || toExit;
        }

        /// <summary>Animator グラフの Exit ノード（通常の <see cref="AnimatorState"/> ではない）。</summary>
        public static bool IsAnimatorExitGraphNode(Object o)
        {
            if (!IsGraphNodeProxy(o)) return false;
            if (o.GetType().Name.IndexOf("Exit", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return !string.IsNullOrEmpty(o.name) && o.name.Trim().Equals("Exit", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Entry / Exit / Any State など、アセットではなくグラフ側のノードとして選択されるオブジェクトの候補か。</summary>
        internal static bool IsGraphNodeProxy(Object o) =>
            o != null && !(o is AnimatorState) && !(o is AnimatorController) && !(o is AnimatorTransition);
    }

    /// <summary>
    /// Unity 標準の「Make Transition」（ドラフト矢印）に相当する操作。
    /// 起点ノードが表示中のグラフにあれば <see cref="AnimatorGraphAccess.TryBeginTransitionDrag"/> で標準の矢印を出し、
    /// 無い場合（別階層のステート等）だけ「遷移先ステートを次に選択する」方式に切り替える。
    /// </summary>
    internal static class AnimatorMakeTransitionModeInternal
    {
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly string[] LinkMethodNameCandidates =
        {
            "StartLink", "BeginLink", "BeginMakeTransition", "StartMakeTransition", "EnterLinkMode",
            "StartLinking", "BeginLinking", "PrepareTransition", "DoMakeTransition", "MakeTransition",
            "BeginNewTransition", "StartNewTransition", "StartCreateTransition", "BeginCreateTransition"
        };

        public static bool TryEnterMakeTransitionPickMode(AnimatorState sourceState)
        {
            if (sourceState == null) return false;

            Selection.activeObject = sourceState;

            if (AnimatorGraphAccess.TryBeginTransitionDrag(AnimatorGraphAccess.FindNode(sourceState), fromShortcut: true))
                return true;

            // 旧 Unity の CONTEXT/AnimatorState/Make Transition は Unity 6 以降で登録が無く、
            // EditorApplication.ExecuteMenuItem が失敗のたびにコンソールへエラーを出すため使わない。

            if (TryInvokeAnimatorWindowLinkMethod(sourceState))
                return true;

            // Animator ウィンドウでは上記がほぼ失敗するため、2クリック方式へ
            return AnimatorTransitionPickSession.Begin(sourceState);
        }

        /// <summary>
        /// 開いている Animator ウィンドウ。静的な tool はフォーカス時にしか更新されないため、開いているウィンドウを総当たりする。
        /// </summary>
        internal static IEnumerable<EditorWindow> FindAnimatorWindows()
        {
            var toolType = AnimatorGraphAccess.ToolType;
            if (toolType == null)
                yield break;
            foreach (var w in Resources.FindObjectsOfTypeAll(toolType))
            {
                if (w is EditorWindow ew)
                    yield return ew;
            }
        }

        internal static EditorWindow FindAnimatorWindow() => FindAnimatorWindows().FirstOrDefault();

        private static bool TryInvokeAnimatorWindowLinkMethod(AnimatorState sourceState)
        {
            var toolType = AnimatorGraphAccess.ToolType;
            if (toolType == null)
                return false;

            try
            {
                var win = FindAnimatorWindow();
                if (win == null)
                    win = EditorWindow.GetWindow(toolType, false, null, false);
                if (win == null)
                    return false;

                win.Focus();
                var args = new object[] { sourceState };

                foreach (var name in LinkMethodNameCandidates)
                {
                    if (TryInvoke(FindLinkMethod(toolType, name), win, args))
                        return true;
                }

                foreach (var m in toolType.GetMethods(InstanceFlags))
                {
                    var ps = m.GetParameters();
                    if (ps.Length != 1 || ps[0].ParameterType != typeof(AnimatorState)) continue;
                    var n = m.Name;
                    if (n.IndexOf("Link", StringComparison.OrdinalIgnoreCase) < 0 &&
                        n.IndexOf("Transition", StringComparison.OrdinalIgnoreCase) < 0 &&
                        n.IndexOf("Edge", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    if (TryInvoke(m, win, args))
                        return true;
                }

                // ネスト型（グラフビュー本体）にメソッドがある場合
                foreach (var nested in toolType.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public))
                {
                    foreach (var name in LinkMethodNameCandidates)
                    {
                        var m = FindLinkMethod(nested, name);
                        if (m == null) continue;
                        foreach (var field in toolType.GetFields(InstanceFlags))
                        {
                            if (field.FieldType != nested && !nested.IsAssignableFrom(field.FieldType)) continue;
                            if (TryInvoke(m, field.GetValue(win), args))
                                return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[AnimatorMakeTransitionModeInternal] " + ex.Message);
            }

            return false;
        }

        private static MethodInfo FindLinkMethod(Type type, string name) =>
            type.GetMethod(name, InstanceFlags, null, new[] { typeof(AnimatorState) }, null);

        private static bool TryInvoke(MethodInfo method, object host, object[] args)
        {
            if (method == null || host == null)
                return false;
            try
            {
                method.Invoke(host, args);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>
    /// 遷移元を決めたあと、次の選択で遷移先 <see cref="AnimatorState"/> を選ぶと <see cref="AnimatorState.AddTransition"/> する。
    /// Unity がドラフト矢印 API を公開していないための実用的な代替。
    /// </summary>
    internal static class AnimatorTransitionPickSession
    {
        private const string SameControllerWarning = "[AnimatorBinding] 遷移元と遷移先は同一 Animator Controller アセット上である必要があります。";
        private const string AnySameControllerWarning = "[AnimatorBinding] Any State の遷移先は同一 Animator Controller 上である必要があります。";

        private static AnimatorState _from;
        private static AnimatorStateMachine _anyStateHost;
        private static bool _fromAnyState;
        private static bool _active;
        private static double _startedAt;
        private static double _lastLeftClickTime = -1d;
        private static int _backgroundCancelGeneration;
        private static AnimatorTransitionDestinationPickerWindow _destinationPicker;

        [InitializeOnLoadMethod]
        private static void RegisterGlobalEditorEvents()
        {
            var field = typeof(EditorApplication).GetField(
                "globalEventHandler",
                BindingFlags.Static | BindingFlags.NonPublic);
            if (field == null)
                return;

            var current = field.GetValue(null) as EditorApplication.CallbackFunction;
            field.SetValue(null, current + OnGlobalEditorEvent);
        }

        private static void OnGlobalEditorEvent()
        {
            var e = Event.current;
            if (e == null)
                return;

            if (e.type == EventType.MouseDown && e.button == 0)
                _lastLeftClickTime = EditorApplication.timeSinceStartup;

            if (!_active)
                return;

            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                Cancel();
                e.Use();
                return;
            }

            if (e.type == EventType.MouseDown && e.button == 0 && IsMouseOverAnimatorWindow())
                ArmBackgroundCancelCheck();
        }

        private static bool IsMouseOverAnimatorWindow()
        {
            var over = EditorWindow.mouseOverWindow;
            if (over == null || over is AnimatorTransitionDestinationPickerWindow)
                return false;

            var toolType = AnimatorGraphAccess.ToolType;
            return toolType != null && toolType.IsInstanceOfType(over);
        }

        /// <summary>
        /// クリック処理のあとで選択を見る。空白クリックは表示中ステートマシンのままなのでキャンセルする。
        /// ノード選択では <see cref="OnSelectionChanged"/> が先に遷移を作る。
        /// </summary>
        private static void ArmBackgroundCancelCheck()
        {
            var generation = ++_backgroundCancelGeneration;
            EditorApplication.delayCall += () => CheckBackgroundCancelAfterClick(generation);
        }

        private static void CheckBackgroundCancelAfterClick(int generation)
        {
            if (generation != _backgroundCancelGeneration || !_active)
                return;

            var selected = Selection.activeObject;
            if (selected is AnimatorState)
                return;
            if (AnimatorGraphDestinationResolver.IsAnimatorExitGraphNode(selected))
                return;
            if (selected is AnimatorStateMachine sm && !IsBackgroundGraphSelection(sm))
                return;

            Cancel();
        }

        public static bool Begin(AnimatorState sourceState)
        {
            if (sourceState == null) return false;

            End();
            StartSession(sourceState, null);

            // 単一ステート起点のショートカット開始時は、次のクリックを明確にするため選択を解除する。
            Selection.objects = Array.Empty<Object>();
            Selection.activeObject = null;

            return true;
        }

        /// <summary>
        /// Any State ノードを選択した状態で、次に選ぶ遷移先へ <see cref="AnimatorStateMachine.AddAnyStateTransition"/> する。
        /// </summary>
        public static bool BeginFromAnyState(AnimatorStateMachine hostStateMachine)
        {
            if (hostStateMachine == null) return false;
            hostStateMachine = AnimatorAnyStateGraphSelectionHelper.ToLayerRoot(hostStateMachine);

            End();

            if (AnimatorGraphAccess.RootStateMachine == hostStateMachine &&
                AnimatorGraphAccess.TryBeginTransitionDrag(AnimatorGraphAccess.FindNodeOfType(AnimatorGraphAccess.AnyStateNodeType), fromShortcut: true))
                return true;

            StartSession(null, hostStateMachine);
            return true;
        }

        private static void StartSession(AnimatorState from, AnimatorStateMachine anyStateHost)
        {
            _from = from;
            _fromAnyState = anyStateHost != null;
            _anyStateHost = anyStateHost;
            _active = true;
            _startedAt = EditorApplication.timeSinceStartup;

            Selection.selectionChanged += OnSelectionChanged;
            EditorApplication.update += OnEditorUpdate;
        }

        private static void OnEditorUpdate()
        {
            if (!_active) return;

            if (EditorApplication.timeSinceStartup - _startedAt > 120.0)
            {
                Debug.Log("[AnimatorBinding] トランジション選択モードをタイムアウトで終了しました。");
                End();
                return;
            }

            try
            {
                if (Input.GetKeyDown(KeyCode.Escape))
                    Cancel();
            }
            catch
            {
                // Input が使えない環境では無視
            }
        }

        private static void OnSelectionChanged()
        {
            if (!_active) return;

            if (_fromAnyState)
                OnAnyStateDestinationSelected(Selection.activeObject);
            else
                OnStateDestinationSelected(Selection.activeObject);
        }

        private static void OnAnyStateDestinationSelected(Object selected)
        {
            if (_anyStateHost == null)
            {
                End();
                return;
            }

            if (AnimatorGraphDestinationResolver.IsAnimatorExitGraphNode(selected))
            {
                Debug.LogWarning("[AnimatorBinding] Any State から Exit ノードへのトランジションは Unity の Animator では作成できません。");
                return;
            }

            var destState = selected as AnimatorState;
            var destSm = selected as AnimatorStateMachine;
            if (destState == null && destSm == null)
                return;

            if (destSm != null && (TryConsumeBackgroundClick(destSm) || destSm == _anyStateHost))
                return;

            var pathHost = AssetDatabase.GetAssetPath(_anyStateHost);
            if (string.IsNullOrEmpty(pathHost))
            {
                End();
                return;
            }

            if (AssetDatabase.GetAssetPath(destState != null ? (Object)destState : destSm) != pathHost)
            {
                Debug.LogWarning(AnySameControllerWarning);
                return;
            }

            if (destSm != null && TryShowStateMachineDestinationMenu(
                    destSm,
                    selectedSm => CreateAnyStateTransition(_anyStateHost, selectedSm, null),
                    selectedState => CreateAnyStateTransition(_anyStateHost, null, selectedState)))
                return;

            CreateAnyStateTransition(_anyStateHost, destSm, destState, logWithSelection: true);
        }

        private static void OnStateDestinationSelected(Object selected)
        {
            if (_from == null) return;

            if (!AnimatorGraphDestinationResolver.TryResolve(selected, out var destState, out var destSm, out var toExit))
                return;

            var pathA = AssetDatabase.GetAssetPath(_from);
            if (string.IsNullOrEmpty(pathA))
            {
                End();
                return;
            }

            if (!toExit)
            {
                if (destSm != null && TryConsumeBackgroundClick(destSm))
                    return;

                if (AssetDatabase.GetAssetPath(destState != null ? (Object)destState : destSm) != pathA)
                {
                    Debug.LogWarning(SameControllerWarning);
                    return;
                }

                if (destSm != null && TryShowStateMachineDestinationMenu(
                        destSm,
                        selectedSm => CreateStateTransition(_from, selectedSm, null, false),
                        selectedState => CreateStateTransition(_from, null, selectedState, false)))
                    return;
            }

            CreateStateTransition(_from, destSm, destState, toExit, logWithSelection: true);
        }

        private static bool TryShowStateMachineDestinationMenu(
            AnimatorStateMachine targetStateMachine,
            Action<AnimatorStateMachine> onSelectStateMachine,
            Action<AnimatorState> onSelectState)
        {
            if (targetStateMachine == null)
                return false;

            if (targetStateMachine.states.Length == 0 && targetStateMachine.stateMachines.Length == 0)
                return false;

            _destinationPicker = AnimatorTransitionDestinationPickerWindow.ShowWindow(
                $"遷移先を選択: {targetStateMachine.name}",
                targetStateMachine,
                onSelectStateMachine,
                onSelectState);
            return true;
        }

        /// <summary>
        /// グラフの空白クリックは、表示中のステートマシンが選択される。
        /// それは遷移先にせず、ユーザーのクリックなら選択モードを終了する。
        /// </summary>
        private static bool TryConsumeBackgroundClick(AnimatorStateMachine selectedSm)
        {
            if (!IsBackgroundGraphSelection(selectedSm))
                return false;

            if (IsUserPointerClick())
                Cancel();

            return true;
        }

        private static bool IsBackgroundGraphSelection(AnimatorStateMachine selectedSm)
        {
            if (selectedSm == null)
                return false;

            if (TryGetAnimatorWindowViewedStateMachine(out var viewed))
                return ReferenceEquals(selectedSm, viewed);

            if (_from != null)
            {
                var parent = AnimatorAssetQueries.FindParentStateMachine(_from);
                return parent != null && ReferenceEquals(parent, selectedSm);
            }

            return _fromAnyState && _anyStateHost != null && ReferenceEquals(selectedSm, _anyStateHost);
        }

        private static bool IsUserPointerClick()
        {
            var e = Event.current;
            if (e != null && e.button == 0)
            {
                var type = e.type == EventType.Used ? e.rawType : e.type;
                if (type == EventType.MouseDown || type == EventType.MouseUp)
                    return true;
            }

            return _lastLeftClickTime >= 0d &&
                   EditorApplication.timeSinceStartup - _lastLeftClickTime <= 0.75d;
        }

        private static bool TryGetAnimatorWindowViewedStateMachine(out AnimatorStateMachine stateMachine)
        {
            stateMachine = null;
            var window = AnimatorMakeTransitionModeInternal.FindAnimatorWindow();
            if (window == null)
                return false;

            var field = AnimatorGraphAccess.ToolType.GetField("m_ActiveStateMachine", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field == null || field.FieldType != typeof(AnimatorStateMachine))
                return false;

            stateMachine = field.GetValue(window) as AnimatorStateMachine;
            return stateMachine != null;
        }

        private static void CreateAnyStateTransition(
            AnimatorStateMachine sourceAnyStateMachine,
            AnimatorStateMachine destinationStateMachine,
            AnimatorState destinationState,
            bool logWithSelection = false)
        {
            if (sourceAnyStateMachine == null) return;
            var host = AnimatorAnyStateGraphSelectionHelper.ToLayerRoot(sourceAnyStateMachine);

            CreateTransitionAndEnd(
                host,
                "Create Any State Transition (Pick Destination)",
                () => destinationState != null
                    ? host.AddAnyStateTransition(destinationState)
                    : host.AddAnyStateTransition(destinationStateMachine),
                host,
                () => $"[AnimatorBinding] Any State からトランジションを作成しました → {(destinationState != null ? destinationState.name : destinationStateMachine.name)}",
                logWithSelection);
        }

        private static void CreateStateTransition(
            AnimatorState sourceState,
            AnimatorStateMachine destinationStateMachine,
            AnimatorState destinationState,
            bool toExit,
            bool logWithSelection = false)
        {
            if (sourceState == null) return;

            CreateTransitionAndEnd(
                sourceState,
                "Create Transition (Pick Destination)",
                () => toExit
                    ? sourceState.AddExitTransition()
                    : destinationStateMachine != null
                        ? sourceState.AddTransition(destinationStateMachine)
                        : sourceState.AddTransition(destinationState),
                null,
                () => $"[AnimatorBinding] トランジションを作成しました: {sourceState.name} → {(toExit ? "Exit" : destinationStateMachine != null ? destinationStateMachine.name : destinationState.name)}",
                logWithSelection);
        }

        private static void CreateTransitionAndEnd(
            Object asset,
            string undoName,
            Func<AnimatorStateTransition> add,
            AnimatorStateMachine dirtyStateMachine,
            Func<string> message,
            bool logWithSelection)
        {
            var controller = AnimatorAssetQueries.LoadController(asset);
            if (controller == null)
            {
                End();
                return;
            }

            try
            {
                Undo.RegisterCompleteObjectUndo(controller, undoName);
                var tr = add();
                AnimatorDefaultSetting.ApplyDefaultsToTransitionFromScript(tr);
                RefreshAnimatorGraphAfterTransitionEdit(controller, dirtyStateMachine);
                Debug.Log(message(), logWithSelection ? Selection.activeObject : tr);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
            finally
            {
                End();
            }
        }

        public static void Cancel()
        {
            if (!_active) return;
            Debug.Log("[AnimatorBinding] トランジション選択モードをキャンセルしました。");
            End();
        }

        private static void End()
        {
            Selection.selectionChanged -= OnSelectionChanged;
            EditorApplication.update -= OnEditorUpdate;
            _active = false;
            _from = null;
            _fromAnyState = false;
            _anyStateHost = null;
            _backgroundCancelGeneration++;
            CloseDestinationPicker();
        }

        private static void CloseDestinationPicker()
        {
            var picker = _destinationPicker;
            _destinationPicker = null;
            if (picker == null)
                return;

            try
            {
                picker.Close();
            }
            catch
            {
            }
        }

        /// <summary>
        /// スクリプトで Any State 遷移などを追加した直後、Animator グラフが更新されないことがあるため再描画を促す。
        /// </summary>
        internal static void RefreshAnimatorGraphAfterTransitionEdit(AnimatorController controller, AnimatorStateMachine stateMachine)
        {
            if (controller != null)
                EditorUtility.SetDirty(controller);
            if (stateMachine != null)
            {
                EditorUtility.SetDirty(stateMachine);
                MarkStateMachineAncestorsDirty(controller, stateMachine);
            }

            void RepaintAnimatorTools()
            {
                AnimatorGraphAccess.RebuildGraph();
                foreach (var w in AnimatorMakeTransitionModeInternal.FindAnimatorWindows())
                    w.Repaint();
                InternalEditorUtility.RepaintAllViews();
            }

            RepaintAnimatorTools();
            EditorApplication.delayCall += RepaintAnimatorTools;
            EditorApplication.delayCall += () =>
            {
                EditorApplication.delayCall += RepaintAnimatorTools;
            };
        }

        /// <summary>ネストしたステートマシンを変更したとき、親チェーンも Dirty にしてグラフの再評価を確実にする。</summary>
        private static void MarkStateMachineAncestorsDirty(AnimatorController controller, AnimatorStateMachine target)
        {
            if (controller == null || target == null) return;
            foreach (var layer in controller.layers)
                MarkDirtyIfContainsDescendant(layer.stateMachine, target);
        }

        private static bool MarkDirtyIfContainsDescendant(AnimatorStateMachine root, AnimatorStateMachine target)
        {
            if (root == null) return false;
            if (root != target && !root.stateMachines.Any(child => MarkDirtyIfContainsDescendant(child.stateMachine, target)))
                return false;

            EditorUtility.SetDirty(root);
            return true;
        }
    }

    /// <summary>
    /// Animator ウィンドウで「Any State」ノードが選択されたとき、
    /// 紐づく <see cref="AnimatorStateMachine"/> をグラフノード内部から取得する。
    /// </summary>
    internal static class AnimatorAnyStateGraphSelectionHelper
    {
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>Animator グラフ上の Any State ノードか（<see cref="AnimatorState"/> 等は除外）。</summary>
        internal static bool IsAnyStateGraphNode(Object o)
        {
            if (!AnimatorGraphDestinationResolver.IsGraphNodeProxy(o)) return false;
            if (o.GetType().Name.IndexOf("AnyState", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (string.IsNullOrEmpty(o.name)) return false;
            var nn = o.name.Trim();
            return nn.Equals("Any State", StringComparison.OrdinalIgnoreCase)
                   || nn.Equals("AnyState", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Any State グラフノードから、<see cref="AnimatorStateMachine.AddAnyStateTransition"/> を呼ぶべきホストを推定する。
        /// 反射で複数の <see cref="AnimatorStateMachine"/> が取れる場合はコントローラー階層で最も深いものを採用（サブステート内 Any State 対策）。
        /// </summary>
        internal static bool TryResolveBestHostStateMachineFromAnyStateGraphNode(Object graphNode, out AnimatorStateMachine host)
        {
            host = null;
            if (!IsAnyStateGraphNode(graphNode)) return false;

            var candidates = new List<AnimatorStateMachine>();
            CollectAnimatorStateMachinesFromGraphObject(graphNode, 0, new HashSet<object>(), candidates, new HashSet<int>());

            var controller = candidates.Count > 0 ? AnimatorAssetQueries.LoadController(candidates[0]) : null;
            if (controller == null)
                return TryExtractAnimatorStateMachine(graphNode, out host);

            AnimatorStateMachine best = null;
            var bestDepth = -1;
            foreach (var sm in candidates)
            {
                if (sm == null) continue;
                var d = GetStateMachineDepthInController(controller, sm);
                if (d > bestDepth)
                {
                    bestDepth = d;
                    best = sm;
                }
            }

            if (best != null)
            {
                host = best;
                return true;
            }

            return TryExtractAnimatorStateMachine(graphNode, out host);
        }

        /// <summary>
        /// Any State 遷移の保存先（レイヤーのルート）。Unity のグラフはサブステート内の Any State でもルートの
        /// anyStateTransitions だけを表示するため、サブステートに追加すると描画されない遷移になる。
        /// </summary>
        internal static AnimatorStateMachine ToLayerRoot(AnimatorStateMachine sm)
        {
            if (sm == null) return null;
            var controller = AnimatorAssetQueries.LoadController(sm);
            if (controller == null) return sm;
            foreach (var layer in controller.layers)
            {
                if (GetStateMachineDepthRecursive(layer.stateMachine, sm, 0) >= 0)
                    return layer.stateMachine;
            }

            return sm;
        }

        private static int GetStateMachineDepthInController(AnimatorController controller, AnimatorStateMachine sm)
        {
            var best = -1;
            foreach (var layer in controller.layers)
                best = Mathf.Max(best, GetStateMachineDepthRecursive(layer.stateMachine, sm, 0));
            return best;
        }

        private static int GetStateMachineDepthRecursive(AnimatorStateMachine root, AnimatorStateMachine target, int depth)
        {
            if (root == null) return -1;
            if (root == target) return depth;
            foreach (var child in root.stateMachines)
            {
                var d = GetStateMachineDepthRecursive(child.stateMachine, target, depth + 1);
                if (d >= 0) return d;
            }

            return -1;
        }

        private static void CollectAnimatorStateMachinesFromGraphObject(
            object obj,
            int depth,
            HashSet<object> visited,
            List<AnimatorStateMachine> results,
            HashSet<int> seenSmIds)
        {
            if (obj == null || depth > 14) return;
            if (!visited.Add(obj)) return;

            var t = obj.GetType();
            if (t.IsPrimitive || t == typeof(string)) return;

            foreach (var f in t.GetFields(InstanceFlags))
            {
                if (f.FieldType == typeof(AnimatorStateMachine))
                {
                    if (f.GetValue(obj) is AnimatorStateMachine v && v != null && seenSmIds.Add(v.GetInstanceID()))
                        results.Add(v);
                    continue;
                }

                if (f.FieldType.IsPrimitive || f.FieldType == typeof(string)) continue;
                if (TryGetValue(f, obj, out var fv) && fv != null)
                    CollectAnimatorStateMachinesFromGraphObject(fv, depth + 1, visited, results, seenSmIds);
            }

            foreach (var p in t.GetProperties(InstanceFlags))
            {
                if (p.PropertyType != typeof(AnimatorStateMachine) || !p.CanRead) continue;
                if (TryGetValue(p, obj, out var pv) && pv is AnimatorStateMachine v && v != null && seenSmIds.Add(v.GetInstanceID()))
                    results.Add(v);
            }
        }

        public static bool TryGetAnyStateHostStateMachine(out AnimatorStateMachine stateMachine)
        {
            foreach (var o in Selection.objects)
            {
                if (TryResolveBestHostStateMachineFromAnyStateGraphNode(o, out stateMachine) && stateMachine != null)
                    return true;
            }

            if (TryResolveBestHostStateMachineFromAnyStateGraphNode(Selection.activeObject, out stateMachine) && stateMachine != null)
                return true;

            stateMachine = null;
            return false;
        }

        private static bool TryExtractAnimatorStateMachine(Object root, out AnimatorStateMachine found)
        {
            found = null;
            if (root is AnimatorStateMachine asm)
            {
                found = asm;
                return true;
            }

            return root != null && TryExtractAnimatorStateMachineDepth(root, 0, new HashSet<object>(), out found);
        }

        private static bool TryExtractAnimatorStateMachineDepth(object obj, int depth, HashSet<object> visited, out AnimatorStateMachine found)
        {
            found = null;
            if (obj == null || depth > 12) return false;
            if (!visited.Add(obj)) return false;

            var t = obj.GetType();
            if (t.IsPrimitive || t == typeof(string)) return false;

            var fields = t.GetFields(InstanceFlags);
            foreach (var f in fields)
            {
                if (f.FieldType != typeof(AnimatorStateMachine)) continue;
                if (f.GetValue(obj) is AnimatorStateMachine v && v != null)
                {
                    found = v;
                    return true;
                }
            }

            foreach (var p in t.GetProperties(InstanceFlags))
            {
                if (p.PropertyType != typeof(AnimatorStateMachine) || !p.CanRead) continue;
                if (TryGetValue(p, obj, out var pv) && pv is AnimatorStateMachine v && v != null)
                {
                    found = v;
                    return true;
                }
            }

            foreach (var f in fields)
            {
                if (f.FieldType == typeof(AnimatorStateMachine)) continue;
                if (f.FieldType.IsPrimitive || f.FieldType == typeof(string)) continue;
                if (TryGetValue(f, obj, out var fv) && fv != null &&
                    TryExtractAnimatorStateMachineDepth(fv, depth + 1, visited, out found))
                    return true;
            }

            return false;
        }

        private static bool TryGetValue(FieldInfo field, object obj, out object value)
        {
            try
            {
                value = field.GetValue(obj);
                return true;
            }
            catch
            {
                value = null;
                return false;
            }
        }

        private static bool TryGetValue(PropertyInfo property, object obj, out object value)
        {
            try
            {
                value = property.GetValue(obj);
                return true;
            }
            catch
            {
                value = null;
                return false;
            }
        }
    }

    /// <summary>ステート / ステートマシンを含む AnimatorController アセットの検索。</summary>
    internal static class AnimatorAssetQueries
    {
        /// <summary>アセットパスから AnimatorController を読み込む（Play 中の複製などパスを持たないものは null）。</summary>
        public static AnimatorController LoadController(Object asset)
        {
            var path = asset != null ? AssetDatabase.GetAssetPath(asset) : null;
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }

        /// <summary>ステートを直接保持するステートマシン（サブステートマシン内ならそのサブステートマシン）。</summary>
        public static AnimatorStateMachine FindParentStateMachine(AnimatorState state)
        {
            var controller = LoadController(state);
            if (controller == null) return null;

            foreach (var layer in controller.layers)
            {
                var found = FindStateMachineContainingState(layer.stateMachine, state);
                if (found != null) return found;
            }

            return null;
        }

        private static AnimatorStateMachine FindStateMachineContainingState(AnimatorStateMachine sm, AnimatorState target)
        {
            if (sm == null) return null;

            foreach (var s in sm.states)
            {
                if (s.state == target) return sm;
            }

            foreach (var sub in sm.stateMachines)
            {
                var found = FindStateMachineContainingState(sub.stateMachine, target);
                if (found != null) return found;
            }

            return null;
        }
    }
}
