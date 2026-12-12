#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Samirin33.Editor;
using Samirin33.AvatarEditor.Animation.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>
    /// Animation Clip Selector の一覧 UI。専用ウィンドウと Animation ウィンドウの Clip ドロップダウン置換で共有する。
    /// </summary>
    internal sealed class AnimationClipSelectorUI
    {
        internal enum HostKind
        {
            DedicatedWindow,
            AnimationWindowDropdown,
        }

        private const string SearchControlName = "AnimationClipSelector.Search";

        private string _searchFilter = "";
        private readonly Dictionary<string, bool> _layerFoldoutState = new Dictionary<string, bool>();
        private Dictionary<int, ConflictEntry[]> _pathConflictCache = new Dictionary<int, ConflictEntry[]>();
        private string _pathConflictCacheControllerPath;
        private bool _pathConflictCachePending;
        private bool _pendingSliderSave;
        private bool _focusSearchRequested;
        private AnimationClipSelectorSettings _settings;

        private Action<AnimationClip> _onClipChosen;
        private Action _onRequestClose;
        private HostKind _hostKind;
        private bool _canCreateClip;
        private Action _onCreateNewClip;

        public Vector2 ScrollPosition { get; set; }

        public string SearchFilter
        {
            get => _searchFilter;
            set => _searchFilter = value ?? "";
        }

        public Dictionary<string, bool> LayerFoldoutState => _layerFoldoutState;

        public GameObject LastActiveRoot { get; set; }

        public string CurrentControllerPath { get; set; }

        public AnimationClip LastSelectedClip { get; set; }

        public void BindSettings(AnimationClipSelectorSettings settings)
        {
            _settings = settings;
            AnimationClipSelectorStateManager.SetSettingsInstance(settings);
        }

        public void ConfigureHost(
            HostKind hostKind,
            Action<AnimationClip> onClipChosen = null,
            Action onRequestClose = null,
            bool canCreateClip = false,
            Action onCreateNewClip = null)
        {
            _hostKind = hostKind;
            _onClipChosen = onClipChosen;
            _onRequestClose = onRequestClose;
            _canCreateClip = canCreateClip;
            _onCreateNewClip = onCreateNewClip;
        }

        public void SyncFoldoutsFromSerialized(IList<string> keys, IList<bool> values)
        {
            _layerFoldoutState.Clear();
            if (keys == null || values == null)
                return;

            for (int i = 0; i < keys.Count && i < values.Count; i++)
                _layerFoldoutState[keys[i]] = values[i];
        }

        public void CopyFoldoutsToSerialized(List<string> keys, List<bool> values)
        {
            keys.Clear();
            values.Clear();
            foreach (var kvp in _layerFoldoutState)
            {
                keys.Add(kvp.Key);
                values.Add(kvp.Value);
            }
        }

        public void InvalidateConflictCache()
        {
            _pathConflictCache.Clear();
            _pathConflictCachePending = false;
        }

        /// <summary>次回描画で検索欄へキーボードフォーカスを移す。</summary>
        public void RequestSearchFocus() => _focusSearchRequested = true;

        /// <summary>一覧本体を描画する。専用ウィンドウ・ポップアップ双方から呼ぶ。</summary>
        public void Draw(Rect hostRect, bool drawBlueBackground)
        {
            if (_settings == null)
                _settings = AnimationClipSelector.LoadOrCreateSettings();

            if (drawBlueBackground)
                SamirinEditorStyleHelper.DrawWithBlueBackground(DrawBody, new Rect(0, 0, hostRect.width, hostRect.height));
            else
                DrawBody();
        }

        private void DrawBody()
        {
            bool isAnimationWindowOpen = AnimationWindowHelper.TryGetAnimationWindowState(out var activeRoot, out var activeClip);
            if (!isAnimationWindowOpen && activeRoot == null)
                activeRoot = Selection.activeGameObject;
            if (activeRoot == null && LastActiveRoot != null)
                activeRoot = LastActiveRoot;

            if (activeRoot == null)
            {
                if (_hostKind == HostKind.DedicatedWindow)
                {
                    EditorGUILayout.Space(4);
                    EditorGUILayout.LabelField("Animation Clip Selector", EditorStyles.boldLabel);
                    EditorGUILayout.Space(4);
                }
                SamirinUi.Message(
                    "編集中のオブジェクトがありません。\nヒエラルキーでAnimatorを持つオブジェクトを選択してください。",
                    MessageType.Warning);
                LastActiveRoot = null;
                return;
            }

            var animator = AnimationClipSelector.GetAnimatorFromRoot(activeRoot);
            if (animator == null || animator.runtimeAnimatorController == null)
            {
                if (activeRoot == LastActiveRoot)
                    LastActiveRoot = null;
                SamirinUi.Message(
                    "AnimatorまたはAnimator Controllerが見つかりません。\nAnimatorコンポーネントとControllerが設定されたオブジェクトを選択してください。",
                    MessageType.Warning);
                return;
            }

            activeRoot = animator.gameObject;
            LastActiveRoot = activeRoot;

            var controller = animator.runtimeAnimatorController;
            var clips = AnimationClipSelector.GetAllAnimationClips(controller);
            if (clips.Count == 0)
            {
                SamirinUi.Message("Animator ControllerにAnimationClipが含まれていません。", MessageType.Info);
                return;
            }

            var controllerPath = AnimationClipSelector.GetControllerPath(controller);
            var clipsByLayer = AnimationClipSelector.GetClipsByGroupedLayer(controller, _settings.ShowBlendTreeNested);

            if (controllerPath != CurrentControllerPath)
            {
                if (!string.IsNullOrEmpty(CurrentControllerPath))
                {
                    AnimationClipSelectorStateManager.SaveFoldoutState(CurrentControllerPath, _layerFoldoutState);
                    AnimationClipSelectorStateManager.RequestSave();
                }

                _layerFoldoutState.Clear();
                AnimationClipSelectorStateManager.RestoreFoldoutState(controllerPath, _layerFoldoutState);
                CurrentControllerPath = controllerPath;
            }

            EditorGUILayout.LabelField($"AnimationClip一覧 ({clips.Count}件)", EditorStyles.boldLabel);
            var isShowingCached = !isAnimationWindowOpen && Selection.activeGameObject == null;
            var statusLabel = isAnimationWindowOpen ? "編集中" : (isShowingCached ? "最後に選択" : "選択中");
            EditorGUILayout.LabelField($"{statusLabel}: {activeRoot.name}", EditorStyles.miniLabel);

            DrawToolbar(clipsByLayer, controllerPath, animator);

            EditorGUILayout.BeginHorizontal();
            EditorGUI.BeginChangeCheck();
            _settings.ShowBlendTreeNested = EditorGUILayout.ToggleLeft("BlendTree 入れ子表示", _settings.ShowBlendTreeNested);
            if (EditorGUI.EndChangeCheck())
                _pendingSliderSave = true;
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);

            EnsurePathConflictCache(controller, controllerPath, clips);

            var ctx = new ClipListDrawContext
            {
                ControllerPath = controllerPath,
                ActiveRoot = activeRoot,
                Animator = animator,
                ActiveClip = activeClip,
                Settings = _settings,
                FoldoutState = _layerFoldoutState,
                SearchFilter = _searchFilter,
                OpenAnimationWindowOnClipSelect = _hostKind == HostKind.DedicatedWindow && !isAnimationWindowOpen,
                GetPathConflicts = clip =>
                    clip != null && _pathConflictCache.TryGetValue(clip.GetInstanceID(), out var entries) ? entries : null,
            };
            if (_hostKind == HostKind.AnimationWindowDropdown)
            {
                ctx.ClipSelectOverride = clip =>
                {
                    LastSelectedClip = clip;
                    AnimationClipSelectorStateManager.NotifyClipSelected(controllerPath, clip);
                    _onClipChosen?.Invoke(clip);
                    _onRequestClose?.Invoke();
                };
            }

            ScrollPosition = EditorGUILayout.BeginScrollView(ScrollPosition, GUILayout.ExpandHeight(true));
            foreach (var kvp in clipsByLayer)
                AnimationClipSelector.DrawGroupFoldout(ctx, kvp.Value, kvp.Key, kvp.Key, isLayer: true);
            EditorGUILayout.EndScrollView();

            if (_hostKind == HostKind.AnimationWindowDropdown && _canCreateClip)
            {
                EditorGUILayout.Space(4);
                if (SamirinUi.IconButton(SamirinUi.Icons.Add, "Create New Clip", 28f))
                    _onCreateNewClip?.Invoke();
            }

            var pending = AnimationClipSelector.ConsumePendingClipSelection();
            if (pending != null)
                LastSelectedClip = pending;
        }

        public void TickPendingSliderSave(Action saveSettings)
        {
            if (_pendingSliderSave && GUIUtility.hotControl == 0)
            {
                _pendingSliderSave = false;
                saveSettings?.Invoke();
            }
        }

        private void DrawToolbar(
            List<KeyValuePair<string, ClipGroup>> clipsByLayer,
            string controllerPath,
            Animator animator)
        {
            // ツールバー内のどの操作（検索欄を含む）でも変更扱いにして設定を保存する
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();

            void SetAllFoldouts(bool expanded)
            {
                AnimationClipSelector.SetAllFoldouts(clipsByLayer, controllerPath, expanded, _layerFoldoutState);
                AnimationClipSelectorStateManager.SaveFoldoutState(controllerPath, _layerFoldoutState);
                AnimationClipSelectorStateManager.RequestSave();
            }

            if (GUILayout.Button(SamirinUi.Icon(SamirinUi.Icons.FallClose, "すべて折りたたむ", "−"), GUILayout.Width(30), GUILayout.Height(20)))
                SetAllFoldouts(false);

            if (GUILayout.Button(SamirinUi.Icon(SamirinUi.Icons.FallOpen, "すべて開く", "＋"), GUILayout.Width(30), GUILayout.Height(20)))
                SetAllFoldouts(true);

            if (GUILayout.Button(SamirinUi.Icon(SamirinUi.Icons.Refresh, "リストを再読み込み", "↻"), GUILayout.Width(30), GUILayout.Height(20)))
                Reload(animator, controllerPath);

            EditorGUILayout.LabelField("検索", GUILayout.Width(28));
            GUI.SetNextControlName(SearchControlName);
            _searchFilter = EditorGUILayout.TextField(_searchFilter);
            if (_focusSearchRequested)
            {
                EditorGUI.FocusTextInControl(SearchControlName);
                if (Event.current.type == EventType.Repaint)
                    _focusSearchRequested = false;
            }
            if (GUILayout.Button(AnimationClipSelector.IconContent("winbtn_win_close", "×", "検索をクリア"), GUILayout.Width(22), GUILayout.Height(18)))
                _searchFilter = "";

            EditorGUILayout.LabelField("間隔", GUILayout.Width(28));
            var spacing = EditorGUILayout.Slider(_settings.ItemSpacing, 0f, 16f, GUILayout.Width(120));
            if (EditorGUI.EndChangeCheck())
            {
                _settings.ItemSpacing = spacing;
                _pendingSliderSave = true;
            }

            EditorGUILayout.EndHorizontal();
        }

        private void Reload(Animator animator, string controllerPath)
        {
            if (animator == null || animator.runtimeAnimatorController == null)
                return;

            if (AnimationWindowHelper.TryGetAnimationWindowState(out var activeRoot, out _))
            {
                if (activeRoot != null)
                    LastActiveRoot = activeRoot;
            }
            else if (Selection.activeGameObject != null
                     && AnimationClipSelector.GetAnimatorFromRoot(Selection.activeGameObject) != null)
            {
                LastActiveRoot = Selection.activeGameObject;
            }

            _pathConflictCacheControllerPath = controllerPath;
            _pathConflictCachePending = false;
            _pathConflictCache = AnimationClipSelector.BuildPathConflictCache(animator.runtimeAnimatorController);
            AnimationClipSelector.ClearPathConflictInvalidationFlag();
        }

        private void EnsurePathConflictCache(
            RuntimeAnimatorController controller,
            string controllerPath,
            List<AnimationClip> clips)
        {
            if (controllerPath != _pathConflictCacheControllerPath)
            {
                _pathConflictCacheControllerPath = controllerPath;
                InvalidateConflictCache();
            }

            if (AnimationClipSelector.ConsumePathConflictInvalidationFlag())
                InvalidateConflictCache();

            if (_pathConflictCache.Count > 0 || clips.Count == 0 || _pathConflictCachePending)
                return;

            _pathConflictCachePending = true;
            EditorApplication.delayCall += () =>
            {
                if (controllerPath == _pathConflictCacheControllerPath)
                {
                    _pathConflictCache = AnimationClipSelector.BuildPathConflictCache(controller);
                    _pathConflictCachePending = false;
                    AnimationClipSelector.RequestRepaintAllHosts();
                }
                else
                {
                    _pathConflictCachePending = false;
                }
            };
        }
    }
}
#endif
