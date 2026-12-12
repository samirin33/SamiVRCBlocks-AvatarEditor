#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using Samirin33.AvatarEditor.Animation.Editor;

namespace Samirin33.SamirinVRCUtility.AvatarEditor
{
    /// <summary>
    /// Animation ウィンドウの Clip ドロップダウン置換用ポップアップ。
    /// 描画は <see cref="AnimationClipSelectorUI"/> を専用ウィンドウと共有する。
    /// </summary>
    internal sealed class AnimationClipSelectorPopup : PopupWindowContent
    {
        private const string HeightKey = "Samirin33.AvatarEditor.ClipSelector.PopupHeight";
        private const string ScrollXKey = "Samirin33.AvatarEditor.ClipSelector.PopupScrollX";
        private const string ScrollYKey = "Samirin33.AvatarEditor.ClipSelector.PopupScrollY";
        private const float MinHeight = 240f;
        private const float MaxHeight = 900f;
        private const float ResizeHandle = 10f;

        private static AnimationClipSelectorPopup _openInstance;

        private readonly AnimationClipSelectorUI _ui = new AnimationClipSelectorUI();
        private readonly Action<AnimationClip> _onClipChosen;
        private readonly Action _onCreateNewClip;
        private readonly bool _canCreateClip;
        private Vector2 _size;
        private bool _closeRequested;
        private bool _resizing;
        private float _resizeStartScreenY;
        private float _resizeStartHeight;

        private AnimationClipSelectorPopup(
            Action<AnimationClip> onClipChosen,
            bool canCreateClip,
            Action onCreateNewClip,
            Vector2 size)
        {
            _onClipChosen = onClipChosen;
            _canCreateClip = canCreateClip;
            _onCreateNewClip = onCreateNewClip;
            _size = size;
        }

        public static void Show(
            Rect activatorRect,
            Action<AnimationClip> onClipChosen,
            bool canCreateClip,
            Action onCreateNewClip)
        {
            var savedHeight = Mathf.Clamp(EditorPrefs.GetFloat(HeightKey, 520f), MinHeight, MaxHeight);
            var content = new AnimationClipSelectorPopup(
                onClipChosen,
                canCreateClip,
                onCreateNewClip,
                new Vector2(Mathf.Max(360f, activatorRect.width + 80f), savedHeight));
            PopupWindow.Show(activatorRect, content);
        }

        public static void RepaintIfOpen()
        {
            if (_openInstance?.editorWindow != null)
                _openInstance.editorWindow.Repaint();
        }

        // PopupWindow は毎フレーム FitWindowToContent → GetWindowSize を見る
        public override Vector2 GetWindowSize() => _size;

        public override void OnOpen()
        {
            _openInstance = this;
            _ui.BindSettings(AnimationClipSelector.LoadOrCreateSettings());
            _ui.ScrollPosition = new Vector2(
                SessionState.GetFloat(ScrollXKey, 0f),
                SessionState.GetFloat(ScrollYKey, 0f));

            _ui.ConfigureHost(
                AnimationClipSelectorUI.HostKind.AnimationWindowDropdown,
                onClipChosen: clip =>
                {
                    _onClipChosen?.Invoke(clip);
                    RequestClose();
                },
                onRequestClose: RequestClose,
                canCreateClip: _canCreateClip,
                onCreateNewClip: () =>
                {
                    var create = _onCreateNewClip;
                    RequestClose();
                    if (create != null)
                        EditorApplication.delayCall += () => create();
                });

            if (AnimationWindowHelper.TryGetAnimationWindowStateUnfocused(out var root, out _, out _))
            {
                var animator = AnimationClipSelector.GetAnimatorFromRoot(root);
                var controllerPath = AnimationClipSelector.GetControllerPath(animator != null ? animator.runtimeAnimatorController : null);
                if (!string.IsNullOrEmpty(controllerPath))
                {
                    _ui.CurrentControllerPath = controllerPath;
                    AnimationClipSelectorStateManager.RestoreFoldoutState(controllerPath, _ui.LayerFoldoutState);
                }

                _ui.LastActiveRoot = root;
            }

            _ui.RequestSearchFocus();
        }

        public override void OnClose()
        {
            SessionState.SetFloat(ScrollXKey, _ui.ScrollPosition.x);
            SessionState.SetFloat(ScrollYKey, _ui.ScrollPosition.y);
            EditorPrefs.SetFloat(HeightKey, _size.y);

            if (!string.IsNullOrEmpty(_ui.CurrentControllerPath))
            {
                AnimationClipSelectorStateManager.SaveFoldoutState(_ui.CurrentControllerPath, _ui.LayerFoldoutState);
                AnimationClipSelectorStateManager.RequestSave();
            }

            AnimationClipSelectorStateManager.FlushPendingSave();
            if (_openInstance == this)
                _openInstance = null;
        }

        public override void OnGUI(Rect rect)
        {
            if (_closeRequested)
            {
                editorWindow.Close();
                return;
            }

            // リサイズ中は HotControl を握り、中のスクロールにイベントを奪われないようにする
            int resizeId = GUIUtility.GetControlID(FocusType.Passive);
            HandleResize(rect, resizeId);

            var contentRect = new Rect(0f, 0f, rect.width, Mathf.Max(0f, rect.height - ResizeHandle));
            GUILayout.BeginArea(contentRect);
            _ui.Draw(contentRect, drawBlueBackground: false);
            _ui.TickPendingSliderSave(() => AnimationClipSelector.SaveSettingsAsset(AnimationClipSelector.LoadOrCreateSettings()));
            GUILayout.EndArea();

            DrawResizeGrip(rect);
        }

        private void DrawResizeGrip(Rect rect)
        {
            var handleRect = new Rect(0f, rect.height - ResizeHandle, rect.width, ResizeHandle);
            EditorGUI.DrawRect(handleRect, new Color(0.12f, 0.12f, 0.12f, 1f));
            float midY = handleRect.center.y;
            float midX = handleRect.center.x;
            EditorGUI.DrawRect(new Rect(midX - 12f, midY - 2f, 24f, 1f), new Color(1f, 1f, 1f, 0.35f));
            EditorGUI.DrawRect(new Rect(midX - 12f, midY + 1f, 24f, 1f), new Color(1f, 1f, 1f, 0.35f));
            EditorGUIUtility.AddCursorRect(handleRect, MouseCursor.ResizeVertical);
        }

        private void HandleResize(Rect rect, int controlId)
        {
            var handleRect = new Rect(0f, rect.height - ResizeHandle, rect.width, ResizeHandle);
            var evt = Event.current;
            if (evt == null)
                return;

            switch (evt.GetTypeForControl(controlId))
            {
                case EventType.MouseDown:
                    if (evt.button == 0 && handleRect.Contains(evt.mousePosition))
                    {
                        GUIUtility.hotControl = controlId;
                        _resizing = true;
                        _resizeStartScreenY = GUIUtility.GUIToScreenPoint(evt.mousePosition).y;
                        _resizeStartHeight = _size.y;
                        evt.Use();
                    }
                    break;

                case EventType.MouseDrag:
                    if (GUIUtility.hotControl == controlId && _resizing)
                    {
                        float screenY = GUIUtility.GUIToScreenPoint(evt.mousePosition).y;
                        float delta = screenY - _resizeStartScreenY;
                        _size.y = Mathf.Clamp(_resizeStartHeight + delta, MinHeight, MaxHeight);
                        // position は触らず GetWindowSize 経由で PopupWindow に反映させる
                        editorWindow?.Repaint();
                        evt.Use();
                    }
                    break;

                case EventType.MouseUp:
                    if (GUIUtility.hotControl == controlId)
                    {
                        GUIUtility.hotControl = 0;
                        _resizing = false;
                        EditorPrefs.SetFloat(HeightKey, _size.y);
                        evt.Use();
                    }
                    break;
            }
        }

        private void RequestClose()
        {
            _closeRequested = true;
            editorWindow?.Repaint();
        }
    }
}
#endif
