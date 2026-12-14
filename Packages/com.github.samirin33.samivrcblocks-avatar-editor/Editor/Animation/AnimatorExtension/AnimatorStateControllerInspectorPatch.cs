using System;
using System.Linq;
using HarmonyLib;
using Samirin33.AvatarEditor.Patching.Editor;
using Samirin33.Editor;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator 編集中の Inspector（ステート / トランジション / サブステートマシン / BlendTree）を
    /// <see cref="AnimatorStateControllerView"/> で上書きする。右上のボタンで Unity 標準表示へ切り替えられる。
    /// </summary>
    [InitializeOnLoad]
    internal static class AnimatorStateControllerInspectorPatch
    {
        private static AnimatorStateControllerView _view;
        private static UnityEditor.Editor _lastEditor;

        private static GUIContent _extendedContent;
        private static GUIContent _legacyContent;

        static AnimatorStateControllerInspectorPatch()
        {
            SamiVRCBlocksHarmony.Register(Apply);
            Selection.selectionChanged += OnSelectionChanged;
            Undo.undoRedoPerformed += OnSelectionChanged;
            AssemblyReloadEvents.beforeAssemblyReload += DisposeView;
        }

        private static void Apply(HarmonyLib.Harmony harmony)
        {
            var inspectorPrefix = new HarmonyMethod(AccessTools.Method(typeof(AnimatorStateControllerInspectorPatch), nameof(OnInspectorGUIPrefix)));
            var previewPrefix = new HarmonyMethod(AccessTools.Method(typeof(AnimatorStateControllerInspectorPatch), nameof(HasPreviewGUIPrefix)));

            PatchEditor(harmony, "UnityEditor.Graphs.AnimationStateMachine.StateEditor", inspectorPrefix, previewPrefix);
            PatchEditor(harmony, "UnityEditor.Graphs.AnimationStateMachine.AnimatorTransitionInspectorBase", inspectorPrefix, null);
            PatchEditor(harmony, "UnityEditor.Graphs.AnimationStateMachine.AnimatorStateTransitionInspector", null, previewPrefix);
            PatchEditor(harmony, "UnityEditor.Graphs.AnimationStateMachine.StateMachineInspector", inspectorPrefix, previewPrefix);
            PatchEditor(harmony, "UnityEditor.BlendTreeInspector", inspectorPrefix, previewPrefix);
        }

        private static void PatchEditor(HarmonyLib.Harmony harmony, string typeName, HarmonyMethod inspectorPrefix, HarmonyMethod previewPrefix)
        {
            try
            {
                var type = AccessTools.TypeByName(typeName);
                if (type == null)
                {
                    Debug.LogWarning($"[SamiVRCBlocks] AnimatorStateController: {typeName} が見つかりません");
                    return;
                }

                void PatchIfDeclared(string methodName, HarmonyMethod prefix)
                {
                    if (prefix != null && AccessTools.DeclaredMethod(type, methodName, Type.EmptyTypes) is { } m)
                        harmony.Patch(m, prefix: prefix);
                }

                PatchIfDeclared("OnInspectorGUI", inspectorPrefix);
                PatchIfDeclared("HasPreviewGUI", previewPrefix);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] AnimatorStateController Inspector patch に失敗しました ({typeName}: {ex.GetType().Name}: {ex.Message})");
            }
        }

        private static bool OnInspectorGUIPrefix(UnityEditor.Editor __instance)
        {
            if (!CanOverride(__instance))
                return true;

            DrawModeSwitchRow();
            if (!AnimatorExtensionSettings.InspectorOverride)
                return true;

            _lastEditor = __instance;
            var view = EnsureView();
            try
            {
                SamirinEditorStyleHelper.DrawWithBlueBackgroundForInspectorOrSettings(view.DrawContent);
            }
            catch (ExitGUIException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }

            return false;
        }

        private static bool HasPreviewGUIPrefix(UnityEditor.Editor __instance, ref bool __result)
        {
            if (!AnimatorExtensionSettings.InspectorOverride || !CanOverride(__instance))
                return true;
            __result = false;
            return false;
        }

        private static void DrawModeSwitchRow()
        {
            _extendedContent ??= AnimatorUi.ExtendedModeIcon("拡張表示（AnimatorStateController で編集）");
            _legacyContent ??= AnimatorUi.LegacyModeIcon("従来表示（Unity 標準の Inspector）");

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                var extended = AnimatorExtensionSettings.InspectorOverride;
                var extendedOn = GUILayout.Toggle(extended, _extendedContent, EditorStyles.miniButtonLeft, GUILayout.Width(28f), GUILayout.Height(18f));
                var legacyOn = GUILayout.Toggle(!extended, _legacyContent, EditorStyles.miniButtonRight, GUILayout.Width(28f), GUILayout.Height(18f));
                var next = extended ? !legacyOn : extendedOn;
                if (next != extended)
                {
                    AnimatorExtensionSettings.InspectorOverride = next;
                    if (next)
                        EnsureView().HandleSelectionChange();
                    else
                        EditorApplication.delayCall += () => ActiveEditorTracker.sharedTracker.ForceRebuild();
                    GUIUtility.ExitGUI();
                }
            }
        }

        /// <summary>
        /// Inspector がロックされて別対象を表示している場合や、Animator Controller 外の BlendTree / ルートのステートマシンは上書きしない。
        /// </summary>
        private static bool CanOverride(UnityEditor.Editor editor)
        {
            if (editor == null || editor.target == null)
                return false;

            foreach (var t in editor.targets)
            {
                if (!IsSelectedForInspector(t))
                    return false;
            }

            switch (editor.target)
            {
                case AnimatorState:
                    return true;
                case AnimatorTransitionBase t:
                    return t.GetType().Name != "AnimatorDefaultTransition";
                case AnimatorStateMachine sm:
                    return IsNestedStateMachine(sm);
                case BlendTree bt:
                {
                    var path = AssetDatabase.GetAssetPath(bt);
                    if (string.IsNullOrEmpty(path))
                        return Application.isPlaying && AnimatorStateControllerView.ResolveOwningController(bt) != null;
                    var main = AssetDatabase.GetMainAssetTypeAtPath(path);
                    return main == typeof(AnimatorController) || main == typeof(BlendTree);
                }
                default:
                    return false;
            }
        }

        /// <summary>
        /// Inspector の対象が現在の Selection に含まれるか。
        /// Play モード中は <see cref="Selection.objects"/> だけだとトランジションが漏れることがあるため、instanceID も見る。
        /// </summary>
        private static bool IsSelectedForInspector(Object t)
        {
            if (t == null)
                return false;
            return Array.IndexOf(Selection.objects, t) >= 0 || Array.IndexOf(Selection.instanceIDs, t.GetInstanceID()) >= 0;
        }

        private static bool IsNestedStateMachine(AnimatorStateMachine sm)
        {
            var controller = AnimatorStateControllerView.ResolveOwningController(sm);
            return controller != null && controller.layers.All(l => l.stateMachine != sm);
        }

        private static AnimatorStateControllerView EnsureView()
        {
            if (_view == null)
            {
                _view = new AnimatorStateControllerView { RepaintRequested = RepaintInspector };
                _view.Enable();
            }

            return _view;
        }

        private static void RepaintInspector()
        {
            if (_lastEditor != null)
                _lastEditor.Repaint();
        }

        private static void OnSelectionChanged()
        {
            if (_view == null || !AnimatorExtensionSettings.InspectorOverride)
                return;
            _view.HandleSelectionChange();
        }

        /// <summary>
        /// 選択はそのままで対象の中身（遷移の順序・条件など）が外部から変わったとき。
        /// Unity 標準の遷移一覧はエディタ生成時にリストを保持するため、エディタを作り直さないと反映されない。
        /// </summary>
        internal static void NotifyExternalChange()
        {
            if (_view != null && AnimatorExtensionSettings.InspectorOverride)
                _view.HandleSelectionChange();
            // パラメーター改名後もキャッシュされた VRC Behaviour Editor の候補を即時取り直す
            VRCParameterDriverPickerPatch.RefreshOpenEditors();
            VRCAnimatorPlayAudioPickerPatch.RefreshOpenEditors();
            RepaintInspector();
            EditorApplication.delayCall += () =>
            {
                VRCParameterDriverPickerPatch.RefreshOpenEditors();
                VRCAnimatorPlayAudioPickerPatch.RefreshOpenEditors();
                ActiveEditorTracker.sharedTracker.ForceRebuild();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            };
        }

        private static void DisposeView()
        {
            _view?.Dispose();
            _view = null;
        }
    }
}
