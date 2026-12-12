using System;
using System.Collections.Generic;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditorInternal;
using UnityEngine;
using AnimatorController = UnityEditor.Animations.AnimatorController;
using AnimatorControllerParameterType = UnityEngine.AnimatorControllerParameterType;
using BlendTree = UnityEditor.Animations.BlendTree;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>BlendTree エディタ（インスペクタ表示・コピー/ペースト・内包⇔アセット変換）。</summary>
    internal sealed partial class AnimatorStateControllerView
    {
        private static BlendTree _btEditorPinnedTarget;
        private static readonly Dictionary<int, ReorderableList> _btChildLists = new Dictionary<int, ReorderableList>();
        private static readonly Dictionary<int, List<ChildMotion>> _btChildBuffers = new Dictionary<int, List<ChildMotion>>();

        private const string NormalizedBlendValuesProperty = "m_NormalizedBlendValues";

        private static readonly string[] _btTypeLabels =
        {
            "Simple 1D", "Simple Directional 2D", "Freeform Directional 2D", "Freeform Cartesian 2D", "Direct"
        };

        private static readonly BlendTreeType[] _btTypeValues =
        {
            BlendTreeType.Simple1D,
            BlendTreeType.SimpleDirectional2D,
            BlendTreeType.FreeformDirectional2D,
            BlendTreeType.FreeformCartesian2D,
            BlendTreeType.Direct
        };

        private void DrawSelectedBlendTreeEditor()
        {
            var bt = BtEditor_GetCurrentTargetBlendTree();
            if (bt == null)
                return;

            var assetPath = AssetDatabase.GetAssetPath(bt);
            if (string.IsNullOrEmpty(assetPath))
                return;

            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(assetPath);

            AnimatorUi.BeginSection();
            BtEditor_DrawHeader(bt, controller, assetPath);
            BtEditor_DrawClipboardInfo();

            // アセット化された BlendTree はコントローラを持たないため、パラメーター候補は編集中のコントローラから取る
            if (controller == null)
                controller = AnimatorGraphAccess.EditingController;

            EditorGUILayout.Space(4f);

            var floatParams = BtEditor_CollectParameterNames(controller, AnimatorControllerParameterType.Float);
            var allParams = BtEditor_IsLikelyBlendShapeContext(bt) ? floatParams : BtEditor_CollectParameterNames(controller);

            EditorGUI.BeginChangeCheck();

            var newName = EditorGUILayout.TextField("名前", bt.name);

            var curTypeIdx = Mathf.Max(0, Array.IndexOf(_btTypeValues, bt.blendType));
            var newType = _btTypeValues[EditorGUILayout.Popup("Blend Type", curTypeIdx, _btTypeLabels)];

            var newParam = bt.blendParameter ?? "";
            var newParamY = bt.blendParameterY ?? "";
            if (newType == BlendTreeType.Simple1D)
            {
                newParam = DrawTextOrSelectField("Parameter", bt.blendParameter, floatParams);
            }
            else if (newType != BlendTreeType.Direct)
            {
                newParam = DrawTextOrSelectField("Parameter X", bt.blendParameter, floatParams);
                newParamY = DrawTextOrSelectField("Parameter Y", bt.blendParameterY, floatParams);
            }

            var newMin = bt.minThreshold;
            var newMax = bt.maxThreshold;
            var newAutoThresh = bt.useAutomaticThresholds;
            if (newType == BlendTreeType.Simple1D)
            {
                newAutoThresh = EditorGUILayout.Toggle("Compute Thresholds", bt.useAutomaticThresholds);
                if (!newAutoThresh)
                {
                    newMin = EditorGUILayout.FloatField("Min Threshold", bt.minThreshold);
                    newMax = EditorGUILayout.FloatField("Max Threshold", bt.maxThreshold);
                }
            }

            var hasNormalizedBlendProp = BtEditor_TryGetNormalizedBlendValues(bt, out var currentNorm);
            var newNorm = currentNorm;
            if (newType != BlendTreeType.Direct)
            {
                if (hasNormalizedBlendProp)
                    newNorm = EditorGUILayout.Toggle("Normalize Blend Values", currentNorm);
                else
                    EditorGUILayout.LabelField("Normalize Blend Values", "(このUnityバージョンでは未対応)");
            }

            if (EditorGUI.EndChangeCheck())
            {
                var oldType = bt.blendType;
                Undo.RecordObject(bt, "Edit BlendTree");
                bt.name = newName;
                bt.blendType = newType;
                bt.blendParameter = newParam;
                bt.blendParameterY = newParamY;
                Samirin33.AvatarEditor.Animation.Editor.AnimatorDefaultSetting.ApplyDefaultParamsOnBlendTypeChange(bt, oldType, newType);
                bt.blendParameter ??= "";
                bt.blendParameterY ??= "";
                bt.minThreshold = newMin;
                bt.maxThreshold = newMax;
                bt.useAutomaticThresholds = newAutoThresh;
                if (hasNormalizedBlendProp && newNorm != currentNorm)
                    BtEditor_SetNormalizedBlendValues(bt, newNorm);
                BtEditor_MarkEdited(bt, controller);
            }

            EditorGUILayout.Space(6f);
            BtEditor_DrawChildren(bt, controller, assetPath, newType, allParams);

            EndSectionWithSpace();
        }

        /// <summary>見出し行（コピー/ペースト・内包⇔アセット変換）。</summary>
        private static void BtEditor_DrawHeader(BlendTree bt, AnimatorController controller, string assetPath)
        {
            var isEmbedded = controller != null;
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(new GUIContent("BlendTree", isEmbedded ? null : AssetDatabase.GetCachedIcon(assetPath)), EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (AnimatorUi.IconButton(SamirinUi.Icons.Copy, "複製コピー（独立した複製として貼り付け）"))
                    BtEditor_CopyBlendTree(bt, BtCopyMode.Clone);
                if (AnimatorUi.IconButton(SamirinUi.Icons.LinkCopy, "リンクコピー（同じ BlendTree を参照として貼り付け）"))
                    BtEditor_CopyBlendTree(bt, BtCopyMode.Link);
                using (new EditorGUI.DisabledScope(!_btClipboard.HasData))
                {
                    if (AnimatorUi.IconButton(SamirinUi.Icons.Paste, "ペースト"))
                        BtEditor_PasteUnified(bt, controller, assetPath);
                }

                GUILayout.Space(8f);
                if (isEmbedded)
                {
                    if (AnimatorUi.IconButton(SamirinUi.Icons.Save, "アセットファイルに抽出"))
                        BtEditor_ExtractToAsset(bt, controller);
                    return;
                }

                if (BtEditor_IsEmbeddedSubAsset(bt))
                {
                    var hasParentInAsset = BtEditor_TryFindAssetParentBlendTreeInSameAsset(bt, out var parentInAsset);
                    using (new EditorGUI.DisabledScope(!hasParentInAsset))
                    {
                        if (AnimatorUi.IconButton(SamirinUi.Icons.Save, "自身をアセット化"))
                            BtEditor_ExtractEmbeddedToExternalAsset(bt, parentInAsset);
                    }
                    return;
                }

                if (BtEditor_IsMainBlendTreeAsset(bt))
                {
                    using (new EditorGUI.DisabledScope(!BtEditor_TryFindAnyAssetParentBlendTreeCached(bt, out _)))
                    {
                        if (AnimatorUi.IconButton(SamirinUi.Icons.BlendTree, "親の BlendTree アセットに内包"))
                            BtEditor_EmbedIntoParentBlendTreeAsset(bt);
                    }
                }

                using (new EditorGUI.DisabledScope(AnimatorGraphAccess.EditingController == null))
                {
                    if (AnimatorUi.IconButton(SamirinUi.Icons.AnimatorController, "Animator ウィンドウで編集中のコントローラに内包"))
                        BtEditor_EmbedIntoController(bt);
                }
            }
        }

        private static BlendTree BtEditor_GetCurrentTargetBlendTree()
        {
            var active = Selection.activeObject;
            if (active is BlendTree selectedBt)
            {
                _btEditorPinnedTarget = selectedBt;
                return selectedBt;
            }

            if (active is AnimatorState or AnimatorStateMachine or AnimatorTransitionBase or AnimatorController)
                _btEditorPinnedTarget = null;

            return _btEditorPinnedTarget;
        }

        /// <summary>BlendTree の変更をコントローラごと保存対象にし、Animator ウィンドウ等を再描画する。</summary>
        private static void BtEditor_MarkEdited(BlendTree bt, AnimatorController controller)
        {
            EditorUtility.SetDirty(bt);
            if (controller != null) EditorUtility.SetDirty(controller);
            InternalEditorUtility.RepaintAllViews();
        }

        private static bool BtEditor_AreChildrenEqual(IReadOnlyList<ChildMotion> a, IReadOnlyList<ChildMotion> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Count != b.Count) return false;

            for (var i = 0; i < a.Count; i++)
            {
                var x = a[i];
                var y = b[i];
                if (!ReferenceEquals(x.motion, y.motion)) return false;
                if (!Mathf.Approximately(x.threshold, y.threshold)) return false;
                if (!Mathf.Approximately(x.position.x, y.position.x)) return false;
                if (!Mathf.Approximately(x.position.y, y.position.y)) return false;
                if (!Mathf.Approximately(x.timeScale, y.timeScale)) return false;
                if (!Mathf.Approximately(x.cycleOffset, y.cycleOffset)) return false;
                if (!string.Equals(x.directBlendParameter, y.directBlendParameter, StringComparison.Ordinal)) return false;
                if (x.mirror != y.mirror) return false;
            }

            return true;
        }

        private static bool BtEditor_TryGetNormalizedBlendValues(BlendTree bt, out bool value)
        {
            value = false;
            if (bt == null)
                return false;
            using var so = new SerializedObject(bt);
            var p = so.FindProperty(NormalizedBlendValuesProperty);
            if (p == null || p.propertyType != SerializedPropertyType.Boolean)
                return false;
            value = p.boolValue;
            return true;
        }

        private static void BtEditor_SetNormalizedBlendValues(BlendTree bt, bool on)
        {
            if (bt == null)
                return;
            using var so = new SerializedObject(bt);
            var p = so.FindProperty(NormalizedBlendValuesProperty);
            if (p == null || p.propertyType != SerializedPropertyType.Boolean)
                return;
            p.boolValue = on;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>指定コントローラー・編集中のコントローラー・選択中アセットのコントローラーからパラメーター名を集める。</summary>
        private static List<string> BtEditor_CollectParameterNames(
            AnimatorController preferredController,
            params AnimatorControllerParameterType[] allowedTypes)
        {
            var typeFilter = allowedTypes != null && allowedTypes.Length > 0
                ? new HashSet<AnimatorControllerParameterType>(allowedTypes)
                : null;

            var controllers = new List<AnimatorController> { preferredController, AnimatorGraphAccess.EditingController };
            var fromSelection = new HashSet<AnimatorController>();
            foreach (var o in EnumerateSelectionObjects())
            {
                var c = o as AnimatorController ?? BtEditor_LoadControllerAtAssetPath(o);
                if (c != null)
                    fromSelection.Add(c);
            }

            controllers.AddRange(fromSelection);
            return CollectSortedParameterNames(controllers, typeFilter);
        }

        private static AnimatorController BtEditor_LoadControllerAtAssetPath(UnityEngine.Object o)
        {
            var path = AssetDatabase.GetAssetPath(o);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<AnimatorController>(path);
        }

        private static bool BtEditor_IsLikelyBlendShapeContext(BlendTree bt)
        {
            if (bt == null)
                return false;

            foreach (var c in bt.children)
            {
                if (c.motion is AnimationClip clip)
                {
                    foreach (var binding in AnimationUtility.GetCurveBindings(clip))
                    {
                        if (!string.IsNullOrEmpty(binding.propertyName) &&
                            binding.propertyName.StartsWith("blendShape.", StringComparison.Ordinal))
                            return true;
                    }
                }
                else if (c.motion is BlendTree subBt && BtEditor_IsLikelyBlendShapeContext(subBt))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
