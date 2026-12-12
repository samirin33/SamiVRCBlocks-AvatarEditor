#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Animation.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>BlendTree 登録順の 1 要素（Clip か入れ子グループのどちらか）。</summary>
    internal sealed class ClipGroupOrderedItem
    {
        public AnimationClip Clip;
        public ClipGroup Child;
    }

    /// <summary>レイヤー内のクリップグループ（サブステートマシン階層を保持）</summary>
    internal class ClipGroup
    {
        public string Name;
        public string FullPath;
        /// <summary>Animator 使用箇所検索用。サブステートマシン階層のみ（BlendTree 名は含めない）。</summary>
        public string AnimatorScopePath;
        public List<AnimationClip> Clips = new List<AnimationClip>();
        public List<ClipGroup> Children = new List<ClipGroup>();
        /// <summary>BlendTree 入れ子時の children 登録順。null なら Children の後に Clips（名前順）。</summary>
        public List<ClipGroupOrderedItem> OrderedItems;
        public int TotalClipCount => Clips.Count + Children.Sum(c => c.TotalClipCount);
    }

    /// <summary>
    /// Animationウィンドウで編集中のAnimatorを取得し、
    /// 編集可能なAnimationClip一覧を表示して編集対象を選択できるエディタ拡張。
    /// </summary>
    public partial class AnimationClipSelector : EditorWindow, ISerializationCallbackReceiver
    {
        [SerializeField] private List<string> _serializedFoldoutKeys = new List<string>();
        [SerializeField] private List<bool> _serializedFoldoutValues = new List<bool>();
        [SerializeField] private string _searchFilter = "";
        [SerializeField] private GameObject _lastActiveRoot;
        [SerializeField] private string _currentControllerPath;
        [SerializeField] private AnimationClip _lastSelectedClip;
        [SerializeField] private Vector2 _scrollPosition;

        private readonly AnimationClipSelectorUI _ui = new AnimationClipSelectorUI();
        private static AnimationClip _pendingClipSelection;
        private static bool _pathConflictCacheInvalidated;
        private static int _pathConflictCacheGeneration;

        private const string WindowTitle = "Animation Clip Selector";
        internal const string SettingsAssetPath = "Assets/SamiVRCBlocksAvatar/Editor/AnimationClipSelectorSettings.asset";
        internal const string ReplaceAnimationWindowDropdownKey =
            "Samirin33.AvatarEditor.AnimationClipSelector.ReplaceAnimationWindowDropdown";

        private AnimationClipSelectorSettings _settings;

        private AnimationClipSelectorSettings Settings
        {
            get
            {
                if (_settings == null)
                    _settings = LoadOrCreateSettings();
                return _settings;
            }
        }

        [MenuItem("SBAvatarEditor/Animation/Animation Clip Selector", false, 2)]
        public static void Open()
        {
            var window = GetWindow<AnimationClipSelector>(WindowTitle);
            window.minSize = new Vector2(280, 200);
        }

        public void OnBeforeSerialize()
        {
            SyncUiToSerializedFields();
            _ui.CopyFoldoutsToSerialized(_serializedFoldoutKeys, _serializedFoldoutValues);
        }

        public void OnAfterDeserialize() => SyncSerializedFieldsToUi();

        private void OnEnable()
        {
            _settings = LoadOrCreateSettings();
            _ui.BindSettings(_settings);
            _ui.ConfigureHost(AnimationClipSelectorUI.HostKind.DedicatedWindow);
            SyncSerializedFieldsToUi();
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
            _ui.RequestSearchFocus();

            if (_lastSelectedClip != null)
            {
                var clip = _lastSelectedClip;
                EditorApplication.delayCall += () => AnimationWindowHelper.SetAnimationWindowClip(clip);
            }
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            SyncUiToSerializedFields();
            if (!string.IsNullOrEmpty(_ui.CurrentControllerPath))
                AnimationClipSelectorStateManager.SaveFoldoutState(_ui.CurrentControllerPath, _ui.LayerFoldoutState);
            AnimationClipSelectorStateManager.FlushPendingSave();
            SaveSettingsAsset(_settings);
            _ui.InvalidateConflictCache();
        }

        private void SyncSerializedFieldsToUi()
        {
            _ui.SyncFoldoutsFromSerialized(_serializedFoldoutKeys, _serializedFoldoutValues);
            _ui.SearchFilter = _searchFilter;
            _ui.LastActiveRoot = _lastActiveRoot;
            _ui.CurrentControllerPath = _currentControllerPath;
            _ui.LastSelectedClip = _lastSelectedClip;
            _ui.ScrollPosition = _scrollPosition;
        }

        private void SyncUiToSerializedFields()
        {
            _searchFilter = _ui.SearchFilter;
            _lastActiveRoot = _ui.LastActiveRoot;
            _currentControllerPath = _ui.CurrentControllerPath;
            _lastSelectedClip = _ui.LastSelectedClip;
            _scrollPosition = _ui.ScrollPosition;
        }

        private static void OnUndoRedoPerformed()
        {
            InvalidatePathConflictCache();
            AnimationClipSelectorStateManager.RequestSave();
        }

        private void OnGUI()
        {
            _ui.BindSettings(Settings);
            _ui.ConfigureHost(AnimationClipSelectorUI.HostKind.DedicatedWindow);
            _ui.Draw(new Rect(0, 0, position.width, position.height), drawBlueBackground: true);
            SyncUiToSerializedFields();
        }

        private void OnInspectorUpdate()
        {
            _ui.TickPendingSliderSave(() => SaveSettingsAsset(_settings));
            Repaint();
        }

        /// <summary>Animation ウィンドウの Clip ドロップダウンを Selector UI で置き換えるか。</summary>
        internal static bool ReplaceAnimationWindowDropdown
        {
            get => ProjectScopedEditorSettings.GetBool(ReplaceAnimationWindowDropdownKey, true);
            set => ProjectScopedEditorSettings.SetBool(ReplaceAnimationWindowDropdownKey, value);
        }

        #region 設定アセット

        internal static AnimationClipSelectorSettings LoadOrCreateSettings() => LoadOrCreateSettings(applySelectorDefaults: true);

        internal static AnimationClipSelectorSettings LoadOrCreateSettings(bool applySelectorDefaults)
        {
            var settings = AssetDatabase.LoadAssetAtPath<AnimationClipSelectorSettings>(SettingsAssetPath);
            if (settings != null) return settings;

            if (!AssetDatabase.IsValidFolder("Assets/SamiVRCBlocksAvatar"))
                AssetDatabase.CreateFolder("Assets", "SamiVRCBlocksAvatar");
            if (!AssetDatabase.IsValidFolder("Assets/SamiVRCBlocksAvatar/Editor"))
                AssetDatabase.CreateFolder("Assets/SamiVRCBlocksAvatar", "Editor");

            settings = CreateInstance<AnimationClipSelectorSettings>();
            if (applySelectorDefaults)
            {
                settings.ItemSpacing = 0f;
                settings.ShowBlendTreeNested = false;
            }
            AssetDatabase.CreateAsset(settings, SettingsAssetPath);
            AssetDatabase.SaveAssets();
            return settings;
        }

        internal static void SaveSettingsAsset(AnimationClipSelectorSettings settings)
        {
            if (settings == null) return;
            EditorUtility.SetDirty(settings);
            AssetDatabase.SaveAssets();
        }

        #endregion

        #region 競合キャッシュ・表示更新

        internal static AnimationClip ConsumePendingClipSelection()
        {
            var clip = _pendingClipSelection;
            _pendingClipSelection = null;
            return clip;
        }

        internal static bool ConsumePathConflictInvalidationFlag()
        {
            if (!_pathConflictCacheInvalidated)
                return false;
            _pathConflictCacheInvalidated = false;
            return true;
        }

        internal static void ClearPathConflictInvalidationFlag() => _pathConflictCacheInvalidated = false;

        /// <summary>競合キャッシュ無効化の世代。Consume せずに更新検知したい側が参照する。</summary>
        internal static int PathConflictCacheGeneration => _pathConflictCacheGeneration;

        internal static void RequestRepaintAllHosts()
        {
            ForEachOpenWindow<AnimationClipSelector>(w => w.Repaint());
            AnimationClipSelectorPopup.RepaintIfOpen();
        }

        /// <summary>キャッシュを無効化し、次回描画時に再計算させる。コンフリクト解消ボタン押下時などに呼ぶ。</summary>
        internal static void InvalidatePathConflictCache()
        {
            _pathConflictCacheInvalidated = true;
            _pathConflictCacheGeneration++;
            RequestRepaintAllHosts();
        }

        /// <summary>
        /// 指定ルートの Controller について、パス＋属性の競合警告を出さないようにする。
        /// 同じ Controller 上のほかの Clip でも、そのパス＋属性は警告対象外になる。
        /// </summary>
        internal static bool IgnoreConflict(GameObject root, string path, string propertyName, string typeName)
        {
            var animator = GetAnimatorFromRoot(root);
            var controllerPath = GetControllerPath(animator != null ? animator.runtimeAnimatorController : null);
            if (string.IsNullOrEmpty(controllerPath)) return false;

            var settings = LoadOrCreateSettings();
            if (settings == null || settings.IsIgnoredConflict(controllerPath, path, propertyName, typeName))
                return false;

            Undo.RecordObject(settings, "このコンフリクトを無視");
            if (!settings.IgnoreConflict(controllerPath, path, propertyName, typeName))
                return false;

            AnimationClipSelectorStateManager.SetSettingsInstance(settings);
            AnimationClipSelectorStateManager.RequestSave();
            InvalidatePathConflictCache();
            return true;
        }

        /// <summary>開いている競合詳細ウィンドウの一覧を、現在の無視設定で作り直す。</summary>
        internal static void RefreshOpenConflictDetailsWindows() =>
            ForEachOpenWindow<ClipConflictDetailsWindow>(w => w.RebuildConflictEntries());

        /// <summary>開いている Missing 詳細ウィンドウの一覧を、現在のバインドパスで作り直す。</summary>
        internal static void RefreshOpenMissingBindingWindows() =>
            ForEachOpenWindow<ClipMissingBindingDetailsWindow>(w => w.RebuildMissingPaths());

        /// <summary>Selector の表示を更新する。Missing バインディング操作後などに呼ぶ。</summary>
        internal static void InvalidateAndRepaint()
        {
            InvalidatePathConflictCache();
            RefreshOpenConflictDetailsWindows();
            RefreshOpenMissingBindingWindows();
        }

        private static void ForEachOpenWindow<T>(Action<T> action) where T : EditorWindow
        {
            foreach (var window in Resources.FindObjectsOfTypeAll<T>())
            {
                if (window != null)
                    action(window);
            }
        }

        #endregion
    }
}
#endif
