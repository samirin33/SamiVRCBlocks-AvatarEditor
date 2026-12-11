using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Samirin33.Editor;
using Samirin33.AvatarEditor.Tools.Editor;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public class AnimatorControllerClipReplaceEditor : EditorWindow
    {
        private const string UndoName = "Animator Controller Clip Replace";

        private enum TargetSource
        {
            Animator,
            AnimatorController
        }

        private TargetSource _targetSource = TargetSource.AnimatorController;
        private Animator _animator;
        private AnimatorController _animatorController;
        private AnimationClip _sourceClip;
        private AnimationClip _replacementClip;
        private int _previewMatchCount = -1;

        [MenuItem("SBAvatarEditor/Animation/Animator Controller Clip Replace", false, 5)]
        public static void Open()
        {
            var window = GetWindow<AnimatorControllerClipReplaceEditor>("Controller Clip Replace");
            window.minSize = new Vector2(360, 280);
        }

        private void OnGUI()
        {
            SamirinEditorStyleHelper.DrawWithBlueBackground(() =>
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.LabelField("対象の指定", EditorStyles.boldLabel);
                _targetSource = (TargetSource)EditorGUILayout.EnumPopup("指定方法", _targetSource);

                if (_targetSource == TargetSource.Animator)
                {
                    _animator = (Animator)EditorGUILayout.ObjectField("Animator", _animator, typeof(Animator), true);
                    _animatorController = null;
                }
                else
                {
                    _animatorController = (AnimatorController)EditorGUILayout.ObjectField("Animator Controller", _animatorController, typeof(AnimatorController), false);
                    _animator = null;
                }

                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField("置換設定", EditorStyles.boldLabel);
                _sourceClip = (AnimationClip)EditorGUILayout.ObjectField("置換元のClip", _sourceClip, typeof(AnimationClip), false);
                _replacementClip = (AnimationClip)EditorGUILayout.ObjectField("置換後のClip", _replacementClip, typeof(AnimationClip), false);
                SamirinUi.Message("置換元のClipと一致している参照のみが置換されます。", MessageType.Info);

                EditorGUILayout.Space(8);

                var controller = GetTargetController();
                if (controller != null)
                    DrawPreview(controller);
                else
                    _previewMatchCount = -1;

                EditorGUILayout.Space(8);
                DrawExecute(controller);
            }, new Rect(0, 0, position.width, position.height));
        }

        private AnimatorController GetTargetController()
        {
            if (_targetSource == TargetSource.AnimatorController)
                return _animatorController;

            var runtime = _animator != null ? _animator.runtimeAnimatorController : null;
            if (runtime is AnimatorOverrideController overrideCtrl)
                return overrideCtrl.runtimeAnimatorController as AnimatorController;
            return runtime as AnimatorController;
        }

        private void DrawPreview(AnimatorController controller)
        {
            EditorGUILayout.LabelField("置換対象", EditorStyles.boldLabel);
            if (_sourceClip == null)
            {
                SamirinUi.Message("置換元のClipを指定すると、一致する参照の数を表示できます。", MessageType.None);
            }
            else if (SamirinUi.IconButton(SamirinUi.Icons.Search, "一致する参照数を確認", 28f))
            {
                _previewMatchCount = CountMatchingReferences(controller, _sourceClip);
            }

            if (_sourceClip != null && _previewMatchCount >= 0)
            {
                SamirinUi.Message(
                    _previewMatchCount > 0
                        ? $"「{_sourceClip.name}」に一致する参照が {_previewMatchCount} 件あります。"
                        : "置換元のClipに一致する参照は見つかりませんでした。",
                    MessageType.Info);
            }
        }

        private void DrawExecute(AnimatorController controller)
        {
            var hasController = controller != null;
            var hasSource = _sourceClip != null;
            var hasReplacement = _replacementClip != null;

            EditorGUI.BeginDisabledGroup(!hasController || !hasSource || !hasReplacement);
            if (SamirinUi.IconLabelButton(SamirinUi.Icons.Apply, "一致するClipを置換", "一致するClipを置換", GUILayout.Height(32)))
                ExecuteReplace(controller);
            EditorGUI.EndDisabledGroup();

            if (!hasController)
                SamirinUi.Message("Animator または Animator Controller を指定してください。", MessageType.Info);
            else if (!hasSource)
                SamirinUi.Message("置換元の Animation Clip を指定してください。", MessageType.Info);
            else if (!hasReplacement)
                SamirinUi.Message("置換後の Animation Clip を指定してください。", MessageType.Info);
        }

        private void ExecuteReplace(AnimatorController controller)
        {
            if (controller == null || _sourceClip == null || _replacementClip == null) return;

            Undo.RecordObject(controller, UndoName);
            var replacedCount = ReplaceClips(controller, _sourceClip, _replacementClip);

            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssets();

            _previewMatchCount = -1;
            Debug.Log($"[AnimatorControllerClipReplace] {replacedCount} 件のClipを置換しました。");
        }

        private static int CountMatchingReferences(AnimatorController controller, AnimationClip sourceClip)
        {
            var count = 0;
            foreach (var (state, _) in AnimatorControllerWalker.EnumerateStates(controller))
            {
                if (state.motion == sourceClip)
                {
                    count++;
                    continue;
                }

                foreach (var tree in AnimatorControllerWalker.EnumerateBlendTrees(state.motion))
                {
                    foreach (var child in tree.children)
                    {
                        if (child.motion == sourceClip)
                            count++;
                    }
                }
            }

            return count;
        }

        private static int ReplaceClips(AnimatorController controller, AnimationClip sourceClip, AnimationClip replacementClip)
        {
            var count = 0;
            foreach (var (state, _) in AnimatorControllerWalker.EnumerateStates(controller))
            {
                if (state.motion == sourceClip)
                {
                    Undo.RecordObject(state, UndoName);
                    state.motion = replacementClip;
                    count++;
                    continue;
                }

                foreach (var tree in AnimatorControllerWalker.EnumerateBlendTrees(state.motion))
                    count += ReplaceDirectChildClips(tree, sourceClip, replacementClip);
            }

            return count;
        }

        /// <summary>BlendTree 直下の子のうち、置換元 Clip を参照しているものを置き換える（孫以下は呼び出し側で列挙する）。</summary>
        private static int ReplaceDirectChildClips(BlendTree blendTree, AnimationClip sourceClip, AnimationClip replacementClip)
        {
            var indicesToReplace = new List<int>();
            var children = blendTree.children;
            for (var i = 0; i < children.Length; i++)
            {
                if (children[i].motion == sourceClip)
                    indicesToReplace.Add(i);
            }

            if (indicesToReplace.Count == 0)
                return 0;

            Undo.RecordObject(blendTree, UndoName);
            var so = new SerializedObject(blendTree);
            var childrenProp = so.FindProperty("m_Childs") ?? so.FindProperty("m_ChildMotions");
            if (childrenProp != null)
            {
                foreach (var idx in indicesToReplace)
                {
                    if (idx >= childrenProp.arraySize) continue;
                    var childProp = childrenProp.GetArrayElementAtIndex(idx);
                    var motionProp = childProp.FindPropertyRelative("m_Motion") ?? childProp.FindPropertyRelative("motion");
                    if (motionProp != null)
                        motionProp.objectReferenceValue = replacementClip;
                }
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            return indicesToReplace.Count;
        }
    }
}
