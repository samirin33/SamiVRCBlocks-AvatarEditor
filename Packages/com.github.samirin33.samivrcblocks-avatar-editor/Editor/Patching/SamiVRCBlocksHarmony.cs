#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Patching.Editor
{
    /// <summary>
    /// パッケージ共通の Harmony ホスト。機能ごとのパッチは <see cref="Register"/> で登録する。
    /// Domain Reload 直後は EditorStyles / GUI skin が未準備のため、準備完了まで適用を遅延する。
    /// （早すぎる Patch は AnimationWindowStyles の cctor を壊し、エディタ表示が永続的に壊れる）
    /// </summary>
    [InitializeOnLoad]
    internal static class SamiVRCBlocksHarmony
    {
        public const string Id = "com.github.samirin33.samivrcblocks-avatar-editor";

        private const int InstallRetryLimit = 32;

        private static readonly List<Action<HarmonyLib.Harmony>> PatchInstallers = new List<Action<HarmonyLib.Harmony>>();

        private static HarmonyLib.Harmony _harmony;
        private static int _retries;
        private static bool _installed;
        private static bool _bootstrapped;
        private static bool _waitingForGui;
        private static FieldInfo _editorStylesCurrentField;

        static SamiVRCBlocksHarmony()
        {
            EditorApplication.delayCall += EnsureInstalled;
        }

        /// <summary>
        /// パッチ適用処理を登録する。既に Install 済みなら（安全なら）即時再適用する。
        /// </summary>
        public static void Register(Action<HarmonyLib.Harmony> installPatches)
        {
            if (installPatches == null)
                return;

            if (!PatchInstallers.Contains(installPatches))
                PatchInstallers.Add(installPatches);

            if (_installed && _harmony != null)
            {
                // 二重 Patch 防止のため載せ直し。GUI 未準備なら完了後に EnsureInstalled する
                _installed = false;
                _retries = 0;
                if (!CanSafelyPatchEditorGui())
                {
                    ScheduleWaitForGui();
                    return;
                }

                EnsureInstalled();
            }
            else
            {
                EditorApplication.delayCall += EnsureInstalled;
            }
        }

        /// <summary>全パッチを外してから再適用する。</summary>
        public static void Reinstall()
        {
            _installed = false;
            _retries = 0;
            EnsureInstalled();
        }

        private static void EnsureInstalled()
        {
            if (_installed)
                return;

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                EditorApplication.delayCall += EnsureInstalled;
                return;
            }

            if (!CanSafelyPatchEditorGui())
            {
                ScheduleWaitForGui();
                return;
            }

            try
            {
                Install();
                _installed = true;
                _retries = 0;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[SamiVRCBlocks] Harmony install 失敗 ({ex.GetType().Name}: {ex.Message})");
                if (++_retries <= InstallRetryLimit)
                    EditorApplication.delayCall += EnsureInstalled;
            }
        }

        private static void ScheduleWaitForGui()
        {
            if (_waitingForGui)
                return;
            _waitingForGui = true;
            // update だけでは skin が立たないことがあるので、実際の IMGUI コールバックでも待つ
            EditorApplication.update += WaitForGuiThenInstall;
            EditorApplication.hierarchyWindowItemOnGUI += HierarchyGuiInstallOnce;
            SceneView.duringSceneGui -= SceneGuiInstallOnce;
            SceneView.duringSceneGui += SceneGuiInstallOnce;
        }

        private static void HierarchyGuiInstallOnce(int instanceId, Rect selectionRect)
        {
            _ = instanceId;
            _ = selectionRect;
            TryFinishWaitFromGui();
        }

        private static void SceneGuiInstallOnce(SceneView sceneView)
        {
            _ = sceneView;
            TryFinishWaitFromGui();
        }

        private static void WaitForGuiThenInstall()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;

            if (!CanSafelyPatchEditorGui())
                return;

            TryFinishWaitFromGui();
        }

        private static void TryFinishWaitFromGui()
        {
            if (_installed || !_waitingForGui)
                return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
                return;
            if (!CanSafelyPatchEditorGui())
                return;

            EditorApplication.update -= WaitForGuiThenInstall;
            EditorApplication.hierarchyWindowItemOnGUI -= HierarchyGuiInstallOnce;
            SceneView.duringSceneGui -= SceneGuiInstallOnce;
            _waitingForGui = false;
            EnsureInstalled();
        }

        /// <summary>
        /// EditorStyles の内部 current が立つまで Patch しない。
        /// delayCall 時点で AnimEditor 等を JIT すると AnimationWindowStyles cctor が NRE する。
        /// </summary>
        private static bool CanSafelyPatchEditorGui()
        {
            try
            {
                if (_editorStylesCurrentField == null)
                {
                    _editorStylesCurrentField = typeof(EditorStyles).GetField(
                        "s_Current",
                        BindingFlags.Static | BindingFlags.NonPublic);
                }

                if (_editorStylesCurrentField != null && _editorStylesCurrentField.GetValue(null) == null)
                    return false;

                // 実アクセスでも確認（skin 未準備ならここで失敗する）
                return EditorStyles.label != null
                       && EditorStyles.toolbarButton != null
                       && EditorStyles.toolbarDropDown != null;
            }
            catch
            {
                return false;
            }
        }

        private static void Install()
        {
            if (!_bootstrapped)
            {
                AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
                AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
                _bootstrapped = true;
            }

            _harmony?.UnpatchAll(Id);
            _harmony = new HarmonyLib.Harmony(Id);

            for (var i = 0; i < PatchInstallers.Count; i++)
            {
                try
                {
                    PatchInstallers[i]?.Invoke(_harmony);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning(
                        $"[SamiVRCBlocks] Harmony パッチ適用失敗 ({PatchInstallers[i]?.Method?.DeclaringType?.Name}: {ex.GetType().Name}: {ex.Message})");
                }
            }
        }

        private static void OnBeforeReload()
        {
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            EditorApplication.update -= WaitForGuiThenInstall;
            EditorApplication.hierarchyWindowItemOnGUI -= HierarchyGuiInstallOnce;
            SceneView.duringSceneGui -= SceneGuiInstallOnce;
            _bootstrapped = false;
            _waitingForGui = false;
            try
            {
                _harmony?.UnpatchAll(Id);
            }
            catch
            {
                // リロード直前の解除失敗で止めない
            }

            _harmony = null;
            _installed = false;
            _retries = 0;
        }
    }
}
#endif
