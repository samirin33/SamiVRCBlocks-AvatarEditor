using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    public partial class TransformWiggleSquishWindow
    {
        private const float PreviewHoldSeconds = 0.4f;

        private AnimationClip _previewClip;
        private AnimationModeDriver _animationDriver;
        private bool _previewing;
        private bool _previewRegistered;
        private float _previewTime;
        private double _lastPreviewStamp;

        private void StartPreview()
        {
            if (_previewing)
                return;

            AnimationWindowReflection.StopAnimationWindowPreview();
            if (AnimationMode.InAnimationMode() && !AnimationMode.InAnimationMode(GetAnimationDriver()))
            {
                SetStatus("Animation ウィンドウのプレビューを止められませんでした。", MessageType.Warning);
                return;
            }

            if (!TryGetPreviewRoot(out _, out string rootError))
            {
                SetStatus(rootError, MessageType.Warning);
                return;
            }

            if (!RebuildPreviewClip())
                return;

            AnimationMode.StartAnimationMode(GetAnimationDriver());
            _previewing = true;
            _previewTime = 0f;
            _lastPreviewStamp = EditorApplication.timeSinceStartup;
            if (!_previewRegistered)
            {
                EditorApplication.update += OnPreviewUpdate;
                _previewRegistered = true;
            }

            SamplePreview();
            SceneView.RepaintAll();
            Repaint();
        }

        private void StopPreview()
        {
            bool wasPreviewing = _previewing || _previewClip != null;
            if (_previewRegistered)
            {
                EditorApplication.update -= OnPreviewUpdate;
                _previewRegistered = false;
            }

            _previewing = false;
            if (_animationDriver != null && AnimationMode.InAnimationMode(_animationDriver))
                AnimationMode.StopAnimationMode(_animationDriver);

            DestroyPreviewClip();
            if (!wasPreviewing)
                return;

            SceneView.RepaintAll();
            Repaint();
        }

        private void OnPreviewUpdate()
        {
            if (!_previewing || _previewClip == null || !TryGetPreviewRoot(out _, out _))
            {
                StopPreview();
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            float delta = (float)(now - _lastPreviewStamp);
            _lastPreviewStamp = now;
            if (delta < 0f || delta > 0.1f)
                delta = 0.016f;

            _previewTime += delta * Mathf.Max(0.1f, _settings.previewSpeed);
            float length = Mathf.Max(_previewClip.length, 0.0001f);
            if (_settings.loop)
                _previewTime = Mathf.Repeat(_previewTime, length);
            else if (_previewTime > length + PreviewHoldSeconds)
                _previewTime = 0f;

            SamplePreview();
            SceneView.RepaintAll();
            Repaint();
        }

        private void SamplePreview()
        {
            if (_previewClip == null || !TryGetPreviewRoot(out Transform root, out _))
                return;

            float length = Mathf.Max(_previewClip.length, 0.0001f);
            float sampleTime = Mathf.Clamp(_previewTime, 0f, length);
            AnimationMode.BeginSampling();
            AnimationMode.SampleAnimationClip(root.gameObject, _previewClip, sampleTime);
            AnimationMode.EndSampling();
        }

        private bool RebuildPreviewClip()
        {
            if (!TryGetBindingPath(out string path, out string error))
            {
                SetStatus(error, MessageType.Warning);
                return false;
            }

            DestroyPreviewClip();
            _previewClip = TransformWiggleSquishUtility.CreateClip(_settings, path, "WiggleSquishPreview");
            _previewClip.hideFlags = HideFlags.HideAndDontSave;
            return true;
        }

        private bool TryGetPreviewRoot(out Transform root, out string error)
        {
            root = null;
            error = null;
            if (_target == null)
            {
                error = "Animation ウィンドウで、シーン上の対象を開いてください。";
                return false;
            }

            Transform resolved = ResolveRoot();
            if (resolved == null)
            {
                error = "プレビューする基準ルートがありません。";
                return false;
            }

            if (!_settings.manualPath && TransformWiggleSquishUtility.GetRelativePath(_target, resolved) == null)
            {
                error = "対象は基準ルートの子ではありません。";
                return false;
            }

            if (!resolved.gameObject.scene.IsValid())
            {
                error = "プレビューはシーン上のオブジェクトで行えます。";
                return false;
            }

            root = resolved;
            return true;
        }

        private AnimationModeDriver GetAnimationDriver()
        {
            if (_animationDriver == null)
            {
                _animationDriver = CreateInstance<AnimationModeDriver>();
                _animationDriver.hideFlags = HideFlags.HideAndDontSave;
            }

            return _animationDriver;
        }

        private void DestroyAnimationDriver()
        {
            if (_animationDriver == null)
                return;

            if (AnimationMode.InAnimationMode(_animationDriver))
                AnimationMode.StopAnimationMode(_animationDriver);

            DestroyImmediate(_animationDriver);
            _animationDriver = null;
        }

        private void DestroyPreviewClip()
        {
            if (_previewClip == null)
                return;
            DestroyImmediate(_previewClip);
            _previewClip = null;
        }
    }
}
