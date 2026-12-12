using System.Collections.Generic;
using System.Linq;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using AnimatorController = UnityEditor.Animations.AnimatorController;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    internal sealed partial class AnimatorStateControllerView
    {
        /// <summary>ステート名編集で複数行（実際の改行 <c>\n</c>）入力を許可するか。</summary>
        private bool _stateNameMultilineEditEnabled;

        /// <summary>
        /// 最後にステート名の改行トグル同期を行ったステート。
        /// 選択が変わったときだけ <see cref="_stateNameMultilineEditEnabled"/> を名前に合わせる。
        /// </summary>
        private AnimatorState _stateNameMultilineLastSyncedState;

        private void DrawSelectedStateEditor()
        {
            if (Selection.activeObject is not AnimatorState state)
                return;

            var controller = ResolveOwningController(state);
            if (controller == null)
                return;

            if (!ReferenceEquals(state, _stateNameMultilineLastSyncedState))
            {
                _stateNameMultilineLastSyncedState = state;
                if (!string.IsNullOrEmpty(state.name) && state.name.IndexOfAny(new[] { '\r', '\n' }) >= 0)
                    _stateNameMultilineEditEnabled = true;
            }

            AnimatorUi.BeginSection();

            string newName;
            var linked = AnimatorStateNameLink.IsLinked(state);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PrefixLabel("ステート名");
                newName = _stateNameMultilineEditEnabled
                    ? EditorGUILayout.TextArea(state.name,
                        GUILayout.MinHeight(EditorGUIUtility.singleLineHeight * 3f), GUILayout.ExpandWidth(true))
                    : EditorGUILayout.DelayedTextField(state.name, GUILayout.ExpandWidth(true));

                var nextLinked = AnimatorUi.IconToggle(linked, SamirinUi.Icons.Linked, SamirinUi.Icons.Unlinked,
                    "ステート名を Motion 名とリンク（オンの間は Motion を差し替えると名前も変わります）");
                if (nextLinked != linked)
                {
                    AnimatorStateNameLink.SetLinked(state, nextLinked);
                    linked = nextLinked;
                    // リンク ON 時は Motion 名へリネーム済み。テキスト欄の旧名で上書き・リンク解除しない
                    newName = state.name;
                    AnimatorGraphAccess.RebuildGraph();
                }

                _stateNameMultilineEditEnabled = AnimatorUi.IconToggle(
                    _stateNameMultilineEditEnabled, "d_TextAsset Icon", "d_TextAsset Icon",
                    "有効にすると複数行入力できます。改行はステート名に実際の改行文字（\\n）として保存されます。");
            }

            if (newName != state.name)
            {
                // 手で名前を変えたらリンクを外す（Motion 名へ戻されないように）
                if (linked && state.motion != null && newName != state.motion.name)
                    AnimatorPersonalSettings.SetStateLinked(state, false);
                newName = AnimatorStateNameLink.MakeUniqueInLayer(state, newName);
            }

            var selectedStates = Selection.objects.OfType<AnimatorState>().ToList();
            var motionLabel = selectedStates.Count > 1 ? $"Motion（選択中の {selectedStates.Count} 件）" : "AnimationClip / Motion";
            EditorGUI.showMixedValue = selectedStates.Count > 1 && selectedStates.Any(s => s.motion != state.motion);
            EditorGUI.BeginChangeCheck();
            var pickedMotion = (Motion)EditorGUILayout.ObjectField(motionLabel, state.motion, typeof(Motion), false);
            var motionPicked = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = false;
            if (motionPicked)
            {
                // 複数選択中は選択しているすべてのステートに同じ Motion を設定する
                foreach (var s in selectedStates.Count > 0 ? selectedStates : new List<AnimatorState> { state })
                    AnimatorStateNameLink.AssignMotion(s, pickedMotion);
                EditorUtility.SetDirty(controller);
                AnimatorGraphAccess.RebuildGraph();
                InternalEditorUtility.RepaintAllViews();
                newName = state.name;
            }

            var useMotionTime = state.timeParameterActive;
            var newSpeed = state.speed;
            var newSpeedMultiplierEnabled = state.speedParameterActive;
            var newSpeedMultiplierParameter = state.speedParameter;
            var newMotionTimeParameter = state.timeParameter;

            if (!useMotionTime)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    newSpeed = EditorGUILayout.FloatField("Speed", state.speed);
                    newSpeedMultiplierEnabled = EditorGUILayout.ToggleLeft("Multiplier", state.speedParameterActive, GUILayout.Width(90f));
                    if (state.motion is AnimationClip clipForLoop)
                        DrawClipLoopTimeToggle(clipForLoop);
                }

                if (newSpeedMultiplierEnabled)
                    newSpeedMultiplierParameter = DrawTextOrSelectField("Multiplier", state.speedParameter, GetFloatParameterNames(controller));
            }

            useMotionTime = EditorGUILayout.ToggleLeft("MotionTime を使用", useMotionTime);
            if (useMotionTime)
                newMotionTimeParameter = DrawTextOrSelectField("MotionTime", state.timeParameter, GetFloatParameterNames(controller));

            var newWriteDefaults = EditorGUILayout.Toggle("Write Default", state.writeDefaultValues);

            var changed = newName != state.name
                          || useMotionTime != state.timeParameterActive
                          || newWriteDefaults != state.writeDefaultValues
                          || (useMotionTime
                              ? newMotionTimeParameter != state.timeParameter
                              : !Mathf.Approximately(newSpeed, state.speed)
                                || newSpeedMultiplierEnabled != state.speedParameterActive
                                || (newSpeedMultiplierEnabled && newSpeedMultiplierParameter != state.speedParameter));

            if (changed)
            {
                Undo.RecordObject(state, "Edit Animator State");
                state.name = newName;
                state.timeParameterActive = useMotionTime;
                if (useMotionTime)
                {
                    state.timeParameter = newMotionTimeParameter;
                    state.speedParameterActive = false;
                }
                else
                {
                    state.speed = newSpeed;
                    state.speedParameterActive = newSpeedMultiplierEnabled;
                    state.speedParameter = newSpeedMultiplierEnabled ? newSpeedMultiplierParameter : string.Empty;
                }

                state.writeDefaultValues = newWriteDefaults;
                EditorUtility.SetDirty(state);
                EditorUtility.SetDirty(controller);
                InternalEditorUtility.RepaintAllViews();
            }

            EndSectionWithSpace();
        }

        private static void DrawClipLoopTimeToggle(AnimationClip clip)
        {
            var animSettings = AnimationUtility.GetAnimationClipSettings(clip);
            var newLoopTime = EditorGUILayout.ToggleLeft(
                new GUIContent("ループ", "アニメーションの Loop Time インポート設定です。"), animSettings.loopTime);
            if (newLoopTime == animSettings.loopTime)
                return;
            Undo.RecordObject(clip, "Set Animation Clip Loop");
            animSettings.loopTime = newLoopTime;
            AnimationUtility.SetAnimationClipSettings(clip, animSettings);
            EditorUtility.SetDirty(clip);
        }

        /// <summary>
        /// ネストしたサブステートマシン（サブステート）選択時に名前を編集する。
        /// レイヤー直下のルート <see cref="AnimatorStateMachine"/> はここでは扱わない。
        /// </summary>
        private void DrawSelectedSubStateMachineNameEditor()
        {
            if (Selection.activeObject is not AnimatorStateMachine stateMachine)
                return;

            var controller = ResolveOwningController(stateMachine);
            if (controller == null || !IsNestedStateMachine(stateMachine, controller))
                return;

            AnimatorUi.BeginSection();
            var newName = EditorGUILayout.DelayedTextField("サブステート名", stateMachine.name);
            if (newName != stateMachine.name)
            {
                Undo.RecordObject(stateMachine, "Rename SubStateMachine");
                stateMachine.name = newName;
                EditorUtility.SetDirty(stateMachine);
                EditorUtility.SetDirty(controller);
                InternalEditorUtility.RepaintAllViews();
            }

            EndSectionWithSpace();
        }

        private static bool IsNestedStateMachine(AnimatorStateMachine sm, AnimatorController controller)
        {
            if (sm == null || controller == null)
                return false;
            return controller.layers.All(layer => !ReferenceEquals(layer.stateMachine, sm));
        }
    }
}
