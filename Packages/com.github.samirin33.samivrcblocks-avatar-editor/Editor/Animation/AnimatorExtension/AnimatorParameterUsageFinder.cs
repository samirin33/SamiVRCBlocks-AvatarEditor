using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// AnimatorController 内でのパラメーター参照を列挙・改名する。
    /// 遷移条件・ステートのパラメーター駆動・BlendTree に加え、VRC Parameter Driver の name / source も対象にする。
    /// </summary>
    internal static class AnimatorParameterUsageFinder
    {
        internal sealed class Usage
        {
            public int LayerIndex;
            public string LayerName;
            public List<AnimatorStateMachine> Hierarchy;
            public AnimatorState State;
            public Vector2 Position;
            public Object SelectObject;
            public string Kind;
            public string Detail;
        }

        /// <summary>レイヤー巡回中の現在位置（レイヤーとステートマシン階層）を保持し、そこへの <see cref="Usage"/> を追加する。</summary>
        internal sealed class UsageCollector
        {
            public readonly AnimatorControllerLayer Layer;
            /// <summary>同期レイヤーなら true。巡回するステートマシンは同期元のもの。</summary>
            public readonly bool IsSynced;
            public readonly List<AnimatorStateMachine> Path = new List<AnimatorStateMachine>();
            private readonly List<Usage> _result;
            private readonly int _layerIndex;

            public UsageCollector(List<Usage> result, AnimatorControllerLayer layer, int layerIndex, bool isSynced)
            {
                _result = result;
                Layer = layer;
                _layerIndex = layerIndex;
                IsSynced = isSynced;
            }

            public void Add(AnimatorState state, Vector2 position, Object select, string kind, string detail) =>
                _result.Add(new Usage
                {
                    LayerIndex = _layerIndex,
                    LayerName = Layer.name,
                    Hierarchy = new List<AnimatorStateMachine>(Path),
                    State = state,
                    Position = position,
                    SelectObject = select,
                    Kind = kind,
                    Detail = detail
                });
        }

        /// <summary>同期レイヤーは同期元のステートマシンを返す（遷移・ステート設定は同期元と共有）。</summary>
        private static AnimatorStateMachine GetStateMachine(AnimatorControllerLayer[] layers, int index, out bool isSynced)
        {
            var layer = layers[index];
            isSynced = layer.syncedLayerIndex >= 0 && layer.syncedLayerIndex < layers.Length;
            return isSynced ? layers[layer.syncedLayerIndex].stateMachine : layer.stateMachine;
        }

        /// <summary>全レイヤーのステートマシンをサブステートマシンまで巡回し、各ステートマシンで visit を呼ぶ。</summary>
        internal static void WalkLayers(AnimatorController controller, List<Usage> result, Action<UsageCollector, AnimatorStateMachine> visit)
        {
            var layers = controller.layers;
            for (var li = 0; li < layers.Length; li++)
            {
                var sm = GetStateMachine(layers, li, out var isSynced);
                if (sm != null)
                    Walk(sm, new UsageCollector(result, layers[li], li, isSynced), visit);
            }
        }

        private static void Walk(AnimatorStateMachine sm, UsageCollector collector, Action<UsageCollector, AnimatorStateMachine> visit)
        {
            collector.Path.Add(sm);
            visit(collector, sm);
            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine != null)
                    Walk(child.stateMachine, collector, visit);
            }

            collector.Path.RemoveAt(collector.Path.Count - 1);
        }

        public static HashSet<string> CollectUsedNames(AnimatorController controller)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (controller == null)
                return set;
            var layers = controller.layers;
            for (var li = 0; li < layers.Length; li++)
            {
                var sm = GetStateMachine(layers, li, out var isSynced);
                if (!isSynced)
                {
                    CollectUsedNamesInStateMachine(sm, set);
                }
                else if (sm != null)
                {
                    // 同期レイヤーは遷移・ステート設定は共有。Override の Motion / Behaviour だけ追加で見る
                    foreach (var state in AnimatorControllerWalker.EnumerateStates(sm))
                    {
                        AddBlendTreeParams(layers[li].GetOverrideMotion(state), set);
                        AddParameterDriverParams(layers[li].GetOverrideBehaviours(state), set);
                    }
                }
            }

            return set;
        }

        /// <summary>
        /// 指定名を name / source に持つ VRC Parameter Driver を Undo 用に収集する。
        /// Unity の CollectObjectsUsingParameter は Driver を含まないため、改名時に別途渡す。
        /// </summary>
        public static void CollectParameterDriverObjects(
            AnimatorController controller, IEnumerable<string> names, List<Object> into)
        {
            if (controller == null || names == null || into == null)
                return;
            var targets = names as HashSet<string> ?? new HashSet<string>(names.Where(n => !string.IsNullOrEmpty(n)), StringComparer.Ordinal);
            if (targets.Count == 0)
                return;

            var seen = new HashSet<Object>();
            foreach (var existing in into)
            {
                if (existing != null)
                    seen.Add(existing);
            }

            void Consider(StateMachineBehaviour[] behaviours)
            {
                foreach (var (behaviour, _, name, source) in EnumerateParameterDriverEntries(behaviours))
                {
                    if ((name != null && targets.Contains(name)) || (source != null && targets.Contains(source)))
                    {
                        if (seen.Add(behaviour))
                            into.Add(behaviour);
                    }
                }
            }

            WalkParameterDriverBehaviours(controller, Consider);
        }

        /// <summary>
        /// コントローラー内の VRC Parameter Driver（書き込み先 name / コピー元 source）を改名する。
        /// Undo は呼び出し側で Behaviour ごと記録済みであること（ここでは WithoutUndo）。
        /// </summary>
        public static void RenameInParameterDrivers(AnimatorController controller, string oldName, string newName)
        {
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || oldName == newName)
                return;
            RenameInParameterDrivers(controller, new Dictionary<string, string>(1, StringComparer.Ordinal) { { oldName, newName } });
        }

        public static void RenameInParameterDrivers(AnimatorController controller, IReadOnlyDictionary<string, string> renames)
        {
            if (controller == null || renames == null || renames.Count == 0)
                return;

            WalkParameterDriverBehaviours(controller, behaviours => RenameInBehaviours(behaviours, renames));
        }

        private static void WalkParameterDriverBehaviours(
            AnimatorController controller, Action<StateMachineBehaviour[]> visit)
        {
            var layers = controller.layers;
            for (var li = 0; li < layers.Length; li++)
            {
                var sm = GetStateMachine(layers, li, out var isSynced);
                if (sm == null)
                    continue;
                if (!isSynced)
                    WalkParameterDriverBehavioursInStateMachine(sm, visit);
                else
                {
                    foreach (var state in AnimatorControllerWalker.EnumerateStates(sm))
                        visit(layers[li].GetOverrideBehaviours(state));
                }
            }
        }

        private static void WalkParameterDriverBehavioursInStateMachine(
            AnimatorStateMachine sm, Action<StateMachineBehaviour[]> visit)
        {
            if (sm == null)
                return;
            visit(sm.behaviours);
            foreach (var cs in sm.states)
            {
                if (cs.state != null)
                    visit(cs.state.behaviours);
            }

            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine != null)
                    WalkParameterDriverBehavioursInStateMachine(child.stateMachine, visit);
            }
        }

        private static void RenameInBehaviours(StateMachineBehaviour[] behaviours, IReadOnlyDictionary<string, string> renames)
        {
            if (behaviours == null)
                return;
            foreach (var behaviour in behaviours)
            {
                if (behaviour == null || behaviour.GetType().Name.IndexOf("ParameterDriver", StringComparison.Ordinal) < 0)
                    continue;

                var so = new SerializedObject(behaviour);
                var list = so.FindProperty("parameters");
                if (list == null || !list.isArray)
                    continue;

                var changed = false;
                for (var i = 0; i < list.arraySize; i++)
                {
                    var entry = list.GetArrayElementAtIndex(i);
                    changed |= TryRenameStringProp(entry.FindPropertyRelative("name"), renames);
                    changed |= TryRenameStringProp(entry.FindPropertyRelative("source"), renames);
                }

                if (!changed)
                    continue;
                // RecordUndoForParameters 側で RegisterCompleteObjectUndo 済み
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(behaviour);
            }
        }

        private static bool TryRenameStringProp(SerializedProperty prop, IReadOnlyDictionary<string, string> renames)
        {
            if (prop == null || prop.propertyType != SerializedPropertyType.String)
                return false;
            var value = prop.stringValue;
            if (string.IsNullOrEmpty(value) || !renames.TryGetValue(value, out var renamed) || renamed == value)
                return false;
            prop.stringValue = renamed;
            return true;
        }

        public static List<Usage> FindUsages(AnimatorController controller, string parameterName)
        {
            var result = new List<Usage>();
            if (controller == null || string.IsNullOrEmpty(parameterName))
                return result;
            WalkLayers(controller, result, (collector, sm) =>
            {
                if (collector.IsSynced)
                    CollectSyncedOverrideUsages(collector, sm, parameterName);
                else
                    CollectInStateMachine(collector, sm, parameterName);
            });
            return result;
        }

        private static void CollectUsedNamesInStateMachine(AnimatorStateMachine sm, HashSet<string> into)
        {
            if (sm == null)
                return;
            AddParameterDriverParams(sm.behaviours, into);
            foreach (var t in sm.anyStateTransitions)
                AddConditionParams(t, into);
            foreach (var t in sm.entryTransitions)
                AddConditionParams(t, into);
            foreach (var cs in sm.states)
            {
                if (cs.state == null)
                    continue;
                foreach (var t in cs.state.transitions)
                    AddConditionParams(t, into);
                AddStateParams(cs.state, into);
                AddBlendTreeParams(cs.state.motion, into);
                AddParameterDriverParams(cs.state.behaviours, into);
            }

            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine == null)
                    continue;
                foreach (var t in sm.GetStateMachineTransitions(child.stateMachine))
                    AddConditionParams(t, into);
                CollectUsedNamesInStateMachine(child.stateMachine, into);
            }
        }

        private static void AddIfNotEmpty(string name, HashSet<string> into)
        {
            if (!string.IsNullOrEmpty(name))
                into.Add(name);
        }

        private static void AddParameterDriverParams(StateMachineBehaviour[] behaviours, HashSet<string> into)
        {
            foreach (var (_, _, name, source) in EnumerateParameterDriverEntries(behaviours))
            {
                AddIfNotEmpty(name, into);
                AddIfNotEmpty(source, into);
            }
        }

        private static void AddConditionParams(AnimatorTransitionBase transition, HashSet<string> into)
        {
            if (transition == null)
                return;
            foreach (var c in transition.conditions)
                AddIfNotEmpty(c.parameter, into);
        }

        private static void AddStateParams(AnimatorState state, HashSet<string> into)
        {
            if (state.speedParameterActive)
                AddIfNotEmpty(state.speedParameter, into);
            if (state.timeParameterActive)
                AddIfNotEmpty(state.timeParameter, into);
            if (state.cycleOffsetParameterActive)
                AddIfNotEmpty(state.cycleOffsetParameter, into);
            if (state.mirrorParameterActive)
                AddIfNotEmpty(state.mirrorParameter, into);
        }

        private static void AddBlendTreeParams(Motion motion, HashSet<string> into)
        {
            foreach (var tree in AnimatorControllerWalker.EnumerateBlendTrees(motion))
            {
                AddIfNotEmpty(tree.blendParameter, into);
                AddIfNotEmpty(tree.blendParameterY, into);
                foreach (var child in tree.children)
                    AddIfNotEmpty(child.directBlendParameter, into);
            }
        }

        /// <summary>
        /// VRC Avatar Parameter Driver の各エントリの name（書き込み先）と source（コピー元）。文字列でなければ null。
        /// SDK 型名に依存しすぎないよう、型名に ParameterDriver を含む Behaviour を対象にする。
        /// </summary>
        private static IEnumerable<(StateMachineBehaviour behaviour, int index, string name, string source)> EnumerateParameterDriverEntries(StateMachineBehaviour[] behaviours)
        {
            if (behaviours == null)
                yield break;
            foreach (var behaviour in behaviours)
            {
                if (behaviour == null || behaviour.GetType().Name.IndexOf("ParameterDriver", StringComparison.Ordinal) < 0)
                    continue;

                var so = new SerializedObject(behaviour);
                var list = so.FindProperty("parameters");
                if (list == null || !list.isArray)
                    continue;

                for (var i = 0; i < list.arraySize; i++)
                {
                    var entry = list.GetArrayElementAtIndex(i);
                    yield return (behaviour, i, StringValue(entry.FindPropertyRelative("name")), StringValue(entry.FindPropertyRelative("source")));
                }
            }
        }

        private static string StringValue(SerializedProperty prop) =>
            prop != null && prop.propertyType == SerializedPropertyType.String ? prop.stringValue : null;

        private static void CollectInStateMachine(UsageCollector collector, AnimatorStateMachine sm, string parameterName)
        {
            void AddTransition(AnimatorTransitionBase transition, string sourceLabel, AnimatorState sourceState, Vector2 position)
            {
                if (transition == null)
                    return;
                var hit = transition.conditions.Count(c => c.parameter == parameterName);
                if (hit > 0)
                    collector.Add(sourceState, position, transition, "遷移条件", $"{sourceLabel}（条件 {hit} 件）");
            }

            foreach (var t in sm.anyStateTransitions)
                AddTransition(t, "Any State → " + Dest(t), null, FindAnyStatePosition(sm));
            foreach (var t in sm.entryTransitions)
                AddTransition(t, "Entry → " + Dest(t), null, FindEntryPosition(sm));

            foreach (var cs in sm.states)
            {
                var state = cs.state;
                if (state == null)
                    continue;
                foreach (var t in state.transitions)
                    AddTransition(t, $"{state.name} → {Dest(t)}", state, cs.position);

                void AddStateUsage(bool active, string param, string kind)
                {
                    if (active && param == parameterName)
                        collector.Add(state, cs.position, state, kind, state.name);
                }

                AddStateUsage(state.speedParameterActive, state.speedParameter, "Speed");
                AddStateUsage(state.timeParameterActive, state.timeParameter, "Motion Time");
                AddStateUsage(state.cycleOffsetParameterActive, state.cycleOffsetParameter, "Cycle Offset");
                AddStateUsage(state.mirrorParameterActive, state.mirrorParameter, "Mirror");

                CollectBlendTreeUsages(collector, state.motion, "", state, cs.position, parameterName);
                CollectParameterDriverUsages(collector, state.behaviours, state, cs.position, parameterName);
            }

            CollectParameterDriverUsages(collector, sm.behaviours, null, FindEntryPosition(sm), parameterName);

            foreach (var child in sm.stateMachines)
            {
                if (child.stateMachine == null)
                    continue;
                foreach (var t in sm.GetStateMachineTransitions(child.stateMachine))
                    AddTransition(t, $"{child.stateMachine.name} → {Dest(t)}", null, child.position);
            }
        }

        /// <summary>同期レイヤーで上書きされた Motion / Behaviour だけを見る。</summary>
        private static void CollectSyncedOverrideUsages(UsageCollector collector, AnimatorStateMachine sm, string parameterName)
        {
            foreach (var cs in sm.states)
            {
                if (cs.state == null)
                    continue;
                CollectBlendTreeUsages(collector, collector.Layer.GetOverrideMotion(cs.state), "", cs.state, cs.position, parameterName);
                CollectParameterDriverUsages(collector, collector.Layer.GetOverrideBehaviours(cs.state), cs.state, cs.position, parameterName);
            }
        }

        private static void CollectParameterDriverUsages(
            UsageCollector collector, StateMachineBehaviour[] behaviours, AnimatorState state, Vector2 position, string parameterName)
        {
            foreach (var (behaviour, index, name, source) in EnumerateParameterDriverEntries(behaviours))
            {
                var asName = name == parameterName;
                var asSource = source == parameterName;
                if (!asName && !asSource)
                    continue;
                var role = asName && asSource ? "Name / Source" : asSource ? "Source" : "Name";
                var path = collector.Path;
                var owner = state != null ? state.name : path.Count > 0 ? path[path.Count - 1].name : "?";
                collector.Add(state, position, behaviour, "ParameterDriver", $"{owner} [{index}]（{role}）");
            }
        }

        private static void CollectBlendTreeUsages(
            UsageCollector collector, Motion motion, string prefix, AnimatorState state, Vector2 position, string parameterName)
        {
            if (motion is not BlendTree tree)
                return;
            if (tree.blendParameter == parameterName)
                collector.Add(state, position, tree, "BlendTree", $"{prefix}{tree.name}（Parameter）");
            if (tree.blendParameterY == parameterName)
                collector.Add(state, position, tree, "BlendTree", $"{prefix}{tree.name}（Parameter Y）");
            var children = tree.children;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i].directBlendParameter == parameterName)
                    collector.Add(state, position, tree, "BlendTree", $"{prefix}{tree.name} [{i}]（Direct）");
                CollectBlendTreeUsages(collector, children[i].motion, $"{prefix}{tree.name} [{i}] / ", state, position, parameterName);
            }
        }

        /// <summary>遷移先の表示名。</summary>
        internal static string Dest(AnimatorTransitionBase t) =>
            t.isExit ? "Exit" : t.destinationState != null ? t.destinationState.name : t.destinationStateMachine != null ? t.destinationStateMachine.name : "?";

        // Any State / Entry ノード位置は公開されていないため、ステート群の左上付近をフォーカスする
        private static Vector2 FindAnyStatePosition(AnimatorStateMachine sm) => OffsetFromFirstState(sm, new Vector2(-80f, -40f));

        private static Vector2 FindEntryPosition(AnimatorStateMachine sm) => OffsetFromFirstState(sm, new Vector2(-80f, 40f));

        private static Vector2 OffsetFromFirstState(AnimatorStateMachine sm, Vector2 offset)
        {
            var states = sm.states;
            return states.Length > 0 ? (Vector2)states[0].position + offset : Vector2.zero;
        }
    }
}
