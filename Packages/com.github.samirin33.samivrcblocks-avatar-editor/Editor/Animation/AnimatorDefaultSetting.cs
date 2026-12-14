using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEditor;
using UnityEditor.Animations;
using Samirin33.Editor;
using Samirin33.AvatarEditor.Tools.Editor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public static class AnimatorDefaultSetting
    {
        private const string PrefsKeyPrefix = "SamirinEditorTools.AnimatorDefaultSetting.";
        private const string PrefsKeyWriteDefaults = PrefsKeyPrefix + "WriteDefaults";
        private const string PrefsKeyMirror = PrefsKeyPrefix + "Mirror";
        private const string PrefsKeySpeed = PrefsKeyPrefix + "Speed";
        private const string PrefsKeyEnabled = PrefsKeyPrefix + "Enabled";
        private const string PrefsKeyTransitionDuration = PrefsKeyPrefix + "Transition.Duration";
        private const string PrefsKeyTransitionHasFixedDuration = PrefsKeyPrefix + "Transition.HasFixedDuration";
        private const string PrefsKeyTransitionHasExitTime = PrefsKeyPrefix + "Transition.HasExitTime";
        private const string PrefsKeyTransitionExitTime = PrefsKeyPrefix + "Transition.ExitTime";
        private const string PrefsKeyTransitionOffset = PrefsKeyPrefix + "Transition.Offset";
        private const string PrefsKeyTransitionCanTransitionToSelf = PrefsKeyPrefix + "Transition.CanTransitionToSelf";
        private const string PrefsKeyLayerDefaultWeight = PrefsKeyPrefix + "Layer.DefaultWeight";
        private const string PrefsKeyStateDefaultMotionGUID = PrefsKeyPrefix + "State.DefaultMotionGUID";
        private const string PrefsKeyStateNameNumberingEnabled = PrefsKeyPrefix + "StateNameNumbering.Enabled";
        private const string PrefsKeyStateNameNumberingSeparator = PrefsKeyPrefix + "StateNameNumbering.Separator";
        // 新規遷移条件 / BlendTree 初期パラメーター（下部バー左でも編集）
        private const string PrefsKeyDefaultConditionParameter = PrefsKeyPrefix + "Condition.Parameter";
        private const string PrefsKeyDefaultConditionMode = PrefsKeyPrefix + "Condition.Mode";
        private const string PrefsKeyDefaultConditionThreshold = PrefsKeyPrefix + "Condition.Threshold";
        private const string PrefsKeyDefaultBlendTreeParameter = PrefsKeyPrefix + "BlendTree.Parameter";
        private const string PrefsKeyDefaultBlendTreeParameterY = PrefsKeyPrefix + "BlendTree.ParameterY";

        private const bool DefaultWriteDefaults = false; // VRChat等では false が推奨
        private const bool DefaultMirror = false;
        private const float DefaultSpeed = 1f;
        private const bool DefaultEnabled = true;
        private const float DefaultTransitionDuration = 0f;
        private const bool DefaultTransitionHasFixedDuration = true;
        private const bool DefaultTransitionHasExitTime = false;
        private const float DefaultTransitionExitTime = 1f;
        private const float DefaultTransitionOffset = 0f;
        private const bool DefaultTransitionCanTransitionToSelf = false;
        private const float DefaultLayerDefaultWeight = 1f; // 新規レイヤーのWeight（0だと重み0のまま）
        private const bool DefaultStateNameNumberingEnabled = true;
        private const string DefaultStateNameNumberingSeparator = " ";
        private const string ProxyEmptyAnimPath = "Packages/com.vrchat.avatars/Samples/AV3 Demo Assets/Animation/ProxyAnim/proxy_empty.anim";
        private static readonly HashSet<int> ScriptAppliedStateInstanceIds = new HashSet<int>();
        private static readonly HashSet<int> ScriptAppliedTransitionInstanceIds = new HashSet<int>();
        private static readonly HashSet<int> ScriptAppliedBlendTreeInstanceIds = new HashSet<int>();
        /// <summary>ステート＋トランジションのコピペ直後は、続く Change イベントでもデフォルト適用を抑止する。</summary>
        private static double _graphPasteGraceUntil;

        public static bool Enabled
        {
            get => EditorPrefs.GetBool(PrefsKeyEnabled, DefaultEnabled);
            set => EditorPrefs.SetBool(PrefsKeyEnabled, value);
        }

        public static bool WriteDefaults
        {
            get => EditorPrefs.GetBool(PrefsKeyWriteDefaults, DefaultWriteDefaults);
            set => EditorPrefs.SetBool(PrefsKeyWriteDefaults, value);
        }

        public static bool Mirror
        {
            get => EditorPrefs.GetBool(PrefsKeyMirror, DefaultMirror);
            set => EditorPrefs.SetBool(PrefsKeyMirror, value);
        }

        public static float Speed
        {
            get => EditorPrefs.GetFloat(PrefsKeySpeed, DefaultSpeed);
            set => EditorPrefs.SetFloat(PrefsKeySpeed, value);
        }

        public static float TransitionDuration
        {
            get => EditorPrefs.GetFloat(PrefsKeyTransitionDuration, DefaultTransitionDuration);
            set => EditorPrefs.SetFloat(PrefsKeyTransitionDuration, value);
        }

        public static bool TransitionHasFixedDuration
        {
            get => EditorPrefs.GetBool(PrefsKeyTransitionHasFixedDuration, DefaultTransitionHasFixedDuration);
            set => EditorPrefs.SetBool(PrefsKeyTransitionHasFixedDuration, value);
        }

        public static bool TransitionHasExitTime
        {
            get => EditorPrefs.GetBool(PrefsKeyTransitionHasExitTime, DefaultTransitionHasExitTime);
            set => EditorPrefs.SetBool(PrefsKeyTransitionHasExitTime, value);
        }

        public static float TransitionExitTime
        {
            get => EditorPrefs.GetFloat(PrefsKeyTransitionExitTime, DefaultTransitionExitTime);
            set => EditorPrefs.SetFloat(PrefsKeyTransitionExitTime, value);
        }

        public static float TransitionOffset
        {
            get => EditorPrefs.GetFloat(PrefsKeyTransitionOffset, DefaultTransitionOffset);
            set => EditorPrefs.SetFloat(PrefsKeyTransitionOffset, value);
        }

        /// <summary>AnyStateからの遷移の Can Transition To Self のデフォルト（オフ推奨）</summary>
        public static bool TransitionCanTransitionToSelf
        {
            get => EditorPrefs.GetBool(PrefsKeyTransitionCanTransitionToSelf, DefaultTransitionCanTransitionToSelf);
            set => EditorPrefs.SetBool(PrefsKeyTransitionCanTransitionToSelf, value);
        }

        /// <summary>新規作成したレイヤーの Weight のデフォルト（1番目のレイヤーには適用されない）</summary>
        public static float LayerDefaultWeight
        {
            get => EditorPrefs.GetFloat(PrefsKeyLayerDefaultWeight, DefaultLayerDefaultWeight);
            set => EditorPrefs.SetFloat(PrefsKeyLayerDefaultWeight, Mathf.Clamp01(value));
        }

        /// <summary>新規ステートにデフォルトでアタッチする AnimationClip（null なら未設定）</summary>
        public static AnimationClip StateDefaultMotion
        {
            get
            {
                var guid = EditorPrefs.GetString(PrefsKeyStateDefaultMotionGUID, "");
                if (string.IsNullOrEmpty(guid)) return null;
                var path = AssetDatabase.GUIDToAssetPath(guid);
                return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
            }
            set => EditorPrefs.SetString(PrefsKeyStateDefaultMotionGUID,
                value == null ? "" : AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(value)));
        }

        /// <summary>同レイヤー内でステート名が重複した場合にナンバリングするか</summary>
        public static bool StateNameNumberingEnabled
        {
            get => EditorPrefs.GetBool(PrefsKeyStateNameNumberingEnabled, DefaultStateNameNumberingEnabled);
            set => EditorPrefs.SetBool(PrefsKeyStateNameNumberingEnabled, value);
        }

        /// <summary>ステート名と番号の間の区切り文字（例: " ", "_", "."）</summary>
        public static string StateNameNumberingSeparator
        {
            get => EditorPrefs.GetString(PrefsKeyStateNameNumberingSeparator, DefaultStateNameNumberingSeparator);
            set => EditorPrefs.SetString(PrefsKeyStateNameNumberingSeparator, value ?? DefaultStateNameNumberingSeparator);
        }

        /// <summary>新規遷移・条件追加時に使うパラメーター名（空なら自動付与しない／先頭パラメーターへフォールバック）。</summary>
        public static string DefaultConditionParameter
        {
            get => EditorPrefs.GetString(PrefsKeyDefaultConditionParameter, "");
            set => EditorPrefs.SetString(PrefsKeyDefaultConditionParameter, value ?? "");
        }

        public static AnimatorConditionMode DefaultConditionMode
        {
            get => (AnimatorConditionMode)EditorPrefs.GetInt(PrefsKeyDefaultConditionMode, (int)AnimatorConditionMode.If);
            set => EditorPrefs.SetInt(PrefsKeyDefaultConditionMode, (int)value);
        }

        public static float DefaultConditionThreshold
        {
            get => EditorPrefs.GetFloat(PrefsKeyDefaultConditionThreshold, 0f);
            set => EditorPrefs.SetFloat(PrefsKeyDefaultConditionThreshold, value);
        }

        /// <summary>
        /// 新規 BlendTree の初期パラメーター（空なら触らない）。
        /// 作成時の blendParameter、Direct 先頭要素、2D へ初めて切り替えたときの X/Y に使う。
        /// </summary>
        public static string DefaultBlendTreeParameter
        {
            get => EditorPrefs.GetString(PrefsKeyDefaultBlendTreeParameter, "");
            set => EditorPrefs.SetString(PrefsKeyDefaultBlendTreeParameter, value ?? "");
        }

        /// <summary>旧設定（Y 単独）。新規 UI では使わず、読み取り互換のため残す。</summary>
        public static string DefaultBlendTreeParameterY
        {
            get => EditorPrefs.GetString(PrefsKeyDefaultBlendTreeParameterY, "");
            set => EditorPrefs.SetString(PrefsKeyDefaultBlendTreeParameterY, value ?? "");
        }

        public static void SetProxyEmptyAsDefaultMotion()
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(ProxyEmptyAnimPath);
            if (clip != null)
                StateDefaultMotion = clip;
            else
                Debug.LogWarning($"[AnimatorDefaultSetting] proxy_empty.anim が見つかりません: {ProxyEmptyAnimPath}");
        }

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            ObjectChangeEvents.changesPublished += OnChangesPublished;
        }

        private static void OnChangesPublished(ref ObjectChangeEventStream stream)
        {
            var createdStateIds = new List<int>();
            var createdTransitionIds = new List<int>();
            var createdEntryTransitionIds = new List<int>();
            var createdStateMachineIds = new List<int>();
            var createdBlendTreeIds = new List<int>();
            var changedTransitionIds = new List<int>();

            for (int i = 0; i < stream.length; i++)
            {
                var kind = stream.GetEventType(i);
                if (kind == ObjectChangeKind.CreateAssetObject)
                {
                    stream.GetCreateAssetObjectEvent(i, out var args);
                    switch (EditorUtility.InstanceIDToObject(args.instanceId))
                    {
                        case AnimatorState _:
                            createdStateIds.Add(args.instanceId);
                            break;
                        case AnimatorStateTransition _:
                            createdTransitionIds.Add(args.instanceId);
                            break;
                        case AnimatorTransition _:
                            createdEntryTransitionIds.Add(args.instanceId);
                            break;
                        case AnimatorStateMachine _:
                            createdStateMachineIds.Add(args.instanceId);
                            break;
                        case BlendTree _:
                            createdBlendTreeIds.Add(args.instanceId);
                            break;
                    }
                }
                else if (kind == ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    stream.GetChangeAssetObjectPropertiesEvent(i, out var changeArgs);
                    if (EditorUtility.InstanceIDToObject(changeArgs.instanceId) is AnimatorStateTransition)
                        changedTransitionIds.Add(changeArgs.instanceId);
                }
            }

            // 同一ストリーム内の複数ステート／トランジション作成はコピペ・複製とみなし、
            // デフォルト上書きで Has Exit Time 等が消えないようにする。
            var isGraphPasteOrDuplicate =
                (createdStateIds.Count >= 1 && createdTransitionIds.Count >= 1)
                || createdStateIds.Count > 1
                || createdTransitionIds.Count > 1
                || createdBlendTreeIds.Count > 1;

            if (isGraphPasteOrDuplicate)
                _graphPasteGraceUntil = EditorApplication.timeSinceStartup + 0.75;

            var skipTransitionAutoDefaults = isGraphPasteOrDuplicate || InPasteGrace();

            // BlendTree / 遷移条件の既定パラメーターは Enabled に関わらず適用する
            DeferEach(createdBlendTreeIds, id =>
            {
                if (ScriptAppliedBlendTreeInstanceIds.Remove(id)) return;
                if (isGraphPasteOrDuplicate || InPasteGrace()) return;
                if (EditorUtility.InstanceIDToObject(id) is BlendTree tree)
                    ApplyDefaultsToBlendTree(tree);
            });

            DeferEach(createdEntryTransitionIds, id =>
            {
                if (skipTransitionAutoDefaults || InPasteGrace()) return;
                if (EditorUtility.InstanceIDToObject(id) is AnimatorTransition tr)
                    ApplyDefaultConditionIfEmpty(tr);
            });

            if (!Enabled)
            {
                // Enabled オフでも遷移条件の既定だけは付ける（Duration 等は Enabled のときだけ）
                DeferEach(createdTransitionIds, id =>
                {
                    if (ScriptAppliedTransitionInstanceIds.Remove(id)) return;
                    if (skipTransitionAutoDefaults || InPasteGrace()) return;
                    if (EditorUtility.InstanceIDToObject(id) is AnimatorStateTransition tr)
                        ApplyDefaultConditionIfEmpty(tr);
                });
                return;
            }

            DeferEach(createdStateIds, id =>
            {
                if (ScriptAppliedStateInstanceIds.Remove(id)) return;
                // グラフのコピペ／複製では既存設定を維持する
                if (isGraphPasteOrDuplicate) return;
                ApplyDefaultsToState(EditorUtility.InstanceIDToObject(id) as AnimatorState);
            });

            DeferEach(createdTransitionIds, id =>
            {
                if (ScriptAppliedTransitionInstanceIds.Remove(id)) return;
                if (skipTransitionAutoDefaults || InPasteGrace()) return;
                // Make Transition 等の単発作成のみ。Unity 初期値のばらつきに備え fresh 判定は緩める。
                ApplyDefaultsToTransition(EditorUtility.InstanceIDToObject(id) as AnimatorStateTransition, requireFreshUnityDefaults: false);
            });

            DeferEach(createdStateMachineIds, id =>
                ApplyDefaultsToNewLayer(EditorUtility.InstanceIDToObject(id) as AnimatorStateMachine));

            // コピペ直後のプロパティ反映ではデフォルト適用しない
            if (skipTransitionAutoDefaults)
                return;

            DeferEach(changedTransitionIds, id =>
            {
                if (ScriptAppliedTransitionInstanceIds.Remove(id)) return;
                if (InPasteGrace()) return;
                ApplyDefaultsToTransition(EditorUtility.InstanceIDToObject(id) as AnimatorStateTransition, requireFreshUnityDefaults: true);
            });
        }

        private static bool InPasteGrace() => EditorApplication.timeSinceStartup < _graphPasteGraceUntil;

        private static void DeferEach(List<int> instanceIds, Action<int> action)
        {
            foreach (var id in instanceIds)
                EditorApplication.delayCall += () => action(id);
        }

        /// <summary>
        /// <see cref="AnimatorBinding"/> 等、API でステートを作成した直後に呼び出す。
        /// Unity エディタの「新規直後」判定をスキップし、<see cref="Enabled"/> が true なら prefs を適用する。
        /// </summary>
        public static void ApplyDefaultsToStateFromScript(AnimatorState state)
        {
            SuppressNextEventAutoApply(ScriptAppliedStateInstanceIds, state);
            ApplyDefaultsToState(state, requireFreshUnityDefaults: false);
        }

        /// <summary><see cref="AnimatorBinding"/> 等、API で遷移を作成した直後に呼び出す。</summary>
        public static void ApplyDefaultsToTransitionFromScript(AnimatorStateTransition transition)
        {
            SuppressNextEventAutoApply(ScriptAppliedTransitionInstanceIds, transition);
            ApplyDefaultsToTransition(transition, requireFreshUnityDefaults: false);
        }

        /// <summary>スクリプトで BlendTree を作成した直後に呼び出す。</summary>
        public static void ApplyDefaultsToBlendTreeFromScript(BlendTree tree)
        {
            SuppressNextEventAutoApply(ScriptAppliedBlendTreeInstanceIds, tree);
            ApplyDefaultsToBlendTree(tree);
        }

        private static void SuppressNextEventAutoApply(HashSet<int> suppressedIds, UnityEngine.Object obj)
        {
            if (obj != null)
                suppressedIds.Add(obj.GetInstanceID());
        }

        private static void ApplyDefaultsToState(AnimatorState state, bool requireFreshUnityDefaults = true)
        {
            if (!Enabled || state == null) return;
            if (requireFreshUnityDefaults && !ShouldApplyDefaultsToState(state)) return;

            Undo.RecordObject(state, "Animator Default Setting");
            var defaultMotion = StateDefaultMotion;
            if (defaultMotion != null && state.motion == null)
            {
                state.motion = defaultMotion;
                state.name = defaultMotion.name;
            }

            if (StateNameNumberingEnabled)
            {
                var stateMachine = AnimatorAssetQueries.FindParentStateMachine(state);
                if (stateMachine != null)
                    state.name = GetUniqueStateName(stateMachine, state, state.name);
            }

            state.writeDefaultValues = WriteDefaults;
            state.mirror = Mirror;
            state.speed = Speed;
            EditorUtility.SetDirty(state);
        }

        /// <summary>
        /// スクリプトで作成・設定済みのステートは上書きしない。
        /// Unity の新規作成直後に近い値の場合のみデフォルト設定を適用する。
        /// </summary>
        private static bool ShouldApplyDefaultsToState(AnimatorState state)
        {
            // D&D で AnimationClip から State を作ると、作成直後から motion が設定済みになる。
            // ここで motion の有無を条件にすると「新規 State」でも適用がスキップされるため判定に使わない。
            return state.writeDefaultValues && !state.mirror && Mathf.Approximately(state.speed, 1f);
        }

        /// <summary>
        /// 同一ステートマシン内（SubState の子は除く）で重複しなければそのまま、重複時はナンバリング。
        /// 既存のナンバリング形式も検知する。対象ステート自身は重複カウントから除外する。
        /// </summary>
        private static string GetUniqueStateName(AnimatorStateMachine stateMachine, AnimatorState targetState, string desiredName)
        {
            if (string.IsNullOrEmpty(desiredName)) return desiredName;

            var names = new HashSet<string>();
            foreach (var s in stateMachine.states)
            {
                if (s.state != targetState)
                    names.Add(s.state.name);
            }

            if (!names.Contains(desiredName))
                return desiredName;

            var separator = string.IsNullOrEmpty(StateNameNumberingSeparator) ? DefaultStateNameNumberingSeparator : StateNameNumberingSeparator;

            var baseName = desiredName;
            var match = Regex.Match(desiredName, @"^(.+)" + Regex.Escape(separator) + @"(\d+)$");
            if (match.Success)
                baseName = match.Groups[1].Value;

            var usedNumbers = new HashSet<int>();
            foreach (var n in names)
            {
                if (n == baseName)
                    usedNumbers.Add(0);
                else if (n.StartsWith(baseName + separator) &&
                         int.TryParse(n.Substring(baseName.Length + separator.Length), out var num))
                    usedNumbers.Add(num);
            }

            var next = 1;
            while (usedNumbers.Contains(next)) next++;
            return baseName + separator + next;
        }

        private static void ApplyDefaultsToTransition(AnimatorStateTransition transition, bool requireFreshUnityDefaults = true)
        {
            if (transition == null) return;

            var applyTiming = Enabled
                && (!requireFreshUnityDefaults || ShouldApplyDefaultsToTransition(transition));
            if (applyTiming)
            {
                Undo.RecordObject(transition, "Animator Default Setting (Transition)");
                transition.duration = TransitionDuration;
                transition.hasFixedDuration = TransitionHasFixedDuration;
                transition.hasExitTime = TransitionHasExitTime;
                transition.exitTime = TransitionExitTime;
                transition.offset = TransitionOffset;
                if (AnimatorTransitionEditOperations.IsAnyStateTransition(transition))
                    transition.canTransitionToSelf = TransitionCanTransitionToSelf;
                EditorUtility.SetDirty(transition);
            }

            // 新規作成時のみ既定条件を付ける。
            // Change では付けない（条件を全削除した既存遷移が「新規っぽい」タイミング値のままだと再付与されるため）
            if (!requireFreshUnityDefaults)
                ApplyDefaultConditionIfEmpty(transition);
        }

        /// <summary>条件が空で、既定パラメーターが指定されていれば 1 件追加する。</summary>
        public static void ApplyDefaultConditionIfEmpty(AnimatorTransitionBase transition)
        {
            if (transition == null) return;
            if (transition.conditions != null && transition.conditions.Length > 0) return;
            if (string.IsNullOrEmpty(DefaultConditionParameter)) return;

            var controller = AnimatorTransitionEditOperations.GetController(transition);
            if (controller != null && !ControllerHasParameter(controller, DefaultConditionParameter))
                return;

            Undo.RecordObject(transition, "Animator Default Setting (Condition)");
            transition.AddCondition(DefaultConditionMode, DefaultConditionThreshold, DefaultConditionParameter);
            EditorUtility.SetDirty(transition);
        }

        /// <summary>新規 BlendTree に初期ブレンドパラメーター（1 つ目）を入れる。</summary>
        public static void ApplyDefaultsToBlendTree(BlendTree tree)
        {
            if (tree == null) return;
            if (string.IsNullOrEmpty(DefaultBlendTreeParameter))
                return;
            // 新規作成直後は空、または Unity 既定の "Blend"。手で付けた名前は触らない。
            if (!IsUnsetBlendParameter(tree.blendParameter))
                return;
            if (!IsDefaultBlendTreeParameterAvailable(tree))
                return;

            Undo.RecordObject(tree, "Animator Default Setting (BlendTree)");
            tree.blendParameter = DefaultBlendTreeParameter;
            EditorUtility.SetDirty(tree);
        }

        /// <summary>
        /// Blend Type を初めて 2D にしたとき、未設定の X/Y に既定パラメーターを入れる。
        /// Unity は新規時に "Blend" を入れることがあるので、それも未設定扱いする。
        /// </summary>
        public static void ApplyDefaultParamsOnBlendTypeChange(BlendTree tree, BlendTreeType oldType, BlendTreeType newType)
        {
            if (tree == null) return;
            if (string.IsNullOrEmpty(DefaultBlendTreeParameter)) return;
            if (!Is2DBlendType(newType) || Is2DBlendType(oldType)) return;
            if (!IsDefaultBlendTreeParameterAvailable(tree)) return;

            var changed = false;
            if (IsUnsetBlendParameter(tree.blendParameter))
            {
                tree.blendParameter = DefaultBlendTreeParameter;
                changed = true;
            }

            if (IsUnsetBlendParameter(tree.blendParameterY))
            {
                tree.blendParameterY = DefaultBlendTreeParameter;
                changed = true;
            }

            if (changed)
                EditorUtility.SetDirty(tree);
        }

        /// <summary>
        /// Direct の新規要素用パラメーター。2 個目以降は直前要素と同じ、先頭は既定（無ければ空）。
        /// </summary>
        public static string ResolveDirectBlendParameter(IReadOnlyList<ChildMotion> existing)
        {
            if (existing != null && existing.Count > 0)
            {
                var last = existing[existing.Count - 1].directBlendParameter;
                if (!string.IsNullOrEmpty(last))
                    return last;
            }

            return DefaultBlendTreeParameter ?? "";
        }

        public static bool Is2DBlendType(BlendTreeType type) =>
            type == BlendTreeType.SimpleDirectional2D
            || type == BlendTreeType.FreeformDirectional2D
            || type == BlendTreeType.FreeformCartesian2D;

        /// <summary>Unity が新規 BlendTree に付けるプレースホルダ（空 / "Blend"）か。</summary>
        private static bool IsUnsetBlendParameter(string name) =>
            string.IsNullOrEmpty(name) || name == "Blend";

        /// <summary>BlendTree がコントローラー外（未保存など）か、既定パラメーターがコントローラーに存在するか。</summary>
        private static bool IsDefaultBlendTreeParameterAvailable(BlendTree tree)
        {
            var controller = AnimatorAssetQueries.LoadController(tree);
            return controller == null || ControllerHasParameter(controller, DefaultBlendTreeParameter);
        }

        private static bool ControllerHasParameter(AnimatorController controller, string name)
        {
            if (controller?.parameters == null || string.IsNullOrEmpty(name))
                return false;
            foreach (var p in controller.parameters)
            {
                if (p != null && p.name == name)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 条件追加時の初期行。既定パラメーターがあればそれを優先し、無ければコントローラー先頭を使う。
        /// </summary>
        public static bool TryGetPreferredConditionSeed(
            IEnumerable<AnimatorController> controllers,
            out string parameter,
            out AnimatorConditionMode mode,
            out float threshold)
        {
            parameter = "";
            mode = AnimatorConditionMode.If;
            threshold = 0f;
            if (string.IsNullOrEmpty(DefaultConditionParameter) || controllers == null)
                return false;

            foreach (var c in controllers)
            {
                if (!ControllerHasParameter(c, DefaultConditionParameter))
                    continue;
                parameter = DefaultConditionParameter;
                mode = DefaultConditionMode;
                threshold = DefaultConditionThreshold;
                return true;
            }

            return false;
        }

        /// <summary>
        /// スクリプトで値を設定済みの遷移は上書きしない。
        /// Unity の新規作成直後に近い値の場合のみデフォルト設定を適用する。
        /// </summary>
        private static bool ShouldApplyDefaultsToTransition(AnimatorStateTransition transition)
        {
            if (transition == null) return false;
            // 条件付きはユーザー設定済み／コピペ済みとみなす
            if (transition.conditions != null && transition.conditions.Length > 0)
                return false;
            if (!transition.hasFixedDuration) return false;
            if (!Mathf.Approximately(transition.offset, 0f)) return false;

            // Unity の「新規トランジション」初期値はバージョン・作成経路（右クリック Make Transition 等）で異なる。
            // いずれかに一致するときだけ「まだユーザーが触っていない」とみなす。

            // 典型: Blend 0.25s, Exit Time 0.75, Has Exit Time
            if (Mathf.Approximately(transition.duration, 0.25f) &&
                transition.hasExitTime &&
                Mathf.Approximately(transition.exitTime, 0.75f))
                return true;

            // ブレンド無し・Exit Time オフ（Unity 6 系などで見られる）
            if (Mathf.Approximately(transition.duration, 0f) && !transition.hasExitTime)
                return true;

            // 短いクロスフェード例（環境により 0.1 / Exit Time 付き）
            return Mathf.Approximately(transition.duration, 0.1f) &&
                   transition.hasExitTime &&
                   Mathf.Approximately(transition.exitTime, 0.75f);
        }

        private static void ApplyDefaultsToNewLayer(AnimatorStateMachine stateMachine)
        {
            var controller = AnimatorAssetQueries.LoadController(stateMachine);
            if (controller == null) return;

            var layers = controller.layers;
            Undo.RecordObject(controller, "Animator Default Setting (Layer Weight)");

            // レイヤー0のWeightが0なら1に設定
            var firstLayerFixed = layers.Length > 0 && Mathf.Approximately(layers[0].defaultWeight, 0f);
            if (firstLayerFixed)
                layers[0].defaultWeight = 1f;

            for (int i = 0; i < layers.Length; i++)
            {
                if (layers[i].stateMachine != stateMachine) continue;
                if (i == 0)
                {
                    if (firstLayerFixed)
                    {
                        controller.layers = layers;
                        EditorUtility.SetDirty(controller);
                    }
                    return;
                }
                if (!Mathf.Approximately(layers[i].defaultWeight, 0f))
                    return;
                layers[i].defaultWeight = LayerDefaultWeight;
                controller.layers = layers;
                EditorUtility.SetDirty(controller);
                return;
            }
        }

        [MenuItem("SBAvatarEditor/Settings/Animator Default Setting", false, 9)]
        private static void OpenSettings()
        {
            SettingsService.OpenUserPreferences("Samirin Editor Tools/Animator Default Setting");
        }
    }

    internal sealed class AnimatorDefaultSettingProvider : SettingsProvider
    {
        public AnimatorDefaultSettingProvider(string path, SettingsScope scope)
            : base(path, scope) { }

        public override void OnGUI(string searchContext)
        {
            SamirinEditorStyleHelper.DrawWithBlueBackgroundForSettingsGui(() =>
            {
                AnimatorDefaultSetting.Enabled = EditorGUILayout.Toggle("有効", AnimatorDefaultSetting.Enabled);
                EditorGUILayout.Space(4);

                EditorGUI.BeginDisabledGroup(!AnimatorDefaultSetting.Enabled);
                AnimatorDefaultSetting.WriteDefaults = EditorGUILayout.Toggle("Write Defaults", AnimatorDefaultSetting.WriteDefaults);
                AnimatorDefaultSetting.Mirror = EditorGUILayout.Toggle("Mirror", AnimatorDefaultSetting.Mirror);
                AnimatorDefaultSetting.Speed = EditorGUILayout.FloatField("Speed", AnimatorDefaultSetting.Speed);
                AnimatorDefaultSetting.StateDefaultMotion = (AnimationClip)EditorGUILayout.ObjectField("Default Motion (Clip)", AnimatorDefaultSetting.StateDefaultMotion, typeof(AnimationClip), false);
                if (SamirinUi.IconButton(SamirinUi.Icons.Search, "proxy_empty を選択", 28f))
                    AnimatorDefaultSetting.SetProxyEmptyAsDefaultMotion();
                EditorGUI.EndDisabledGroup();

                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("遷移のデフォルト", EditorStyles.boldLabel);
                EditorGUI.BeginDisabledGroup(!AnimatorDefaultSetting.Enabled);
                AnimatorDefaultSetting.TransitionDuration = EditorGUILayout.FloatField("Duration", AnimatorDefaultSetting.TransitionDuration);
                AnimatorDefaultSetting.TransitionHasFixedDuration = EditorGUILayout.Toggle("Has Fixed Duration", AnimatorDefaultSetting.TransitionHasFixedDuration);
                AnimatorDefaultSetting.TransitionHasExitTime = EditorGUILayout.Toggle("Has Exit Time", AnimatorDefaultSetting.TransitionHasExitTime);
                AnimatorDefaultSetting.TransitionExitTime = EditorGUILayout.FloatField("Exit Time", AnimatorDefaultSetting.TransitionExitTime);
                AnimatorDefaultSetting.TransitionOffset = EditorGUILayout.FloatField("Offset", AnimatorDefaultSetting.TransitionOffset);
                EditorGUILayout.Space(2);
                AnimatorDefaultSetting.TransitionCanTransitionToSelf = EditorGUILayout.Toggle("Can Transition To Self (AnyState)", AnimatorDefaultSetting.TransitionCanTransitionToSelf);
                EditorGUI.EndDisabledGroup();

                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("遷移条件 / BlendTree の初期パラメーター", EditorStyles.boldLabel);
                SamirinUi.Message(
                    "Animator ウィンドウ下部バー左でも変更できます。パラメーターが空のときは自動付与しません。",
                    MessageType.Info);
                AnimatorDefaultSetting.DefaultConditionParameter = EditorGUILayout.TextField("条件パラメーター", AnimatorDefaultSetting.DefaultConditionParameter);
                AnimatorDefaultSetting.DefaultConditionMode = (AnimatorConditionMode)EditorGUILayout.EnumPopup("条件モード", AnimatorDefaultSetting.DefaultConditionMode);
                AnimatorDefaultSetting.DefaultConditionThreshold = EditorGUILayout.FloatField("条件しきい値", AnimatorDefaultSetting.DefaultConditionThreshold);
                AnimatorDefaultSetting.DefaultBlendTreeParameter = EditorGUILayout.TextField(
                    "BlendTree 初期パラメーター",
                    AnimatorDefaultSetting.DefaultBlendTreeParameter);

                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("レイヤーのデフォルト", EditorStyles.boldLabel);
                EditorGUI.BeginDisabledGroup(!AnimatorDefaultSetting.Enabled);
                AnimatorDefaultSetting.LayerDefaultWeight = EditorGUILayout.Slider("Weight", AnimatorDefaultSetting.LayerDefaultWeight, 0f, 1f);
                EditorGUI.EndDisabledGroup();

                EditorGUILayout.Space(8);
                SamirinUi.Message(
                    "新規ステート・遷移を作成した際に、上記の値が初期設定として適用されます。\n" +
                    "Write Defaults を false にすると、VRChat 等で推奨される設定になります。",
                    MessageType.Info);
            });
        }

        [SettingsProvider]
        public static SettingsProvider Create()
        {
            return new AnimatorDefaultSettingProvider(
                "Preferences/Samirin Editor Tools/Animator Default Setting",
                SettingsScope.User);
        }
    }
}
