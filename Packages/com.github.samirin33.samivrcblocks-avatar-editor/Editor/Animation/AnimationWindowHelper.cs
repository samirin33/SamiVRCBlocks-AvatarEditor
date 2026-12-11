#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// Animationウィンドウの取得・編集対象の切り替えを共通で行うヘルパー。
    /// </summary>
    public static class AnimationWindowHelper
    {
        public static EditorWindow GetAnimationWindow() => AnimationWindowReflection.GetAnimationWindow();

        /// <summary>Animationウィンドウの状態を取得（編集中のルートとクリップ）。ウィンドウがフォーカスされていなければ false。</summary>
        public static bool TryGetAnimationWindowState(out GameObject activeRoot, out AnimationClip activeAnimationClip) =>
            TryGetActiveState(requireFocus: true, out _, out activeRoot, out activeAnimationClip);

        /// <summary>
        /// Animation ウィンドウのフォーカス外でも、現在のルート・クリップ・再生ヘッドの時刻（取得できた場合）を得る。クリップが取れない場合は false。
        /// </summary>
        public static bool TryGetAnimationWindowStateUnfocused(out GameObject activeRoot, out AnimationClip activeAnimationClip, out float time)
        {
            time = 0f;
            if (!TryGetActiveState(requireFocus: false, out var state, out activeRoot, out activeAnimationClip)
                || activeAnimationClip == null)
                return false;
            AnimationWindowReflection.TryGetStateTime(state, out time);
            return true;
        }

        private static bool TryGetActiveState(bool requireFocus, out object state, out GameObject activeRoot, out AnimationClip activeAnimationClip)
        {
            state = null;
            activeRoot = null;
            activeAnimationClip = null;
            var window = GetAnimationWindow();
            if (window == null || (requireFocus && !window.hasFocus))
                return false;
            if (!AnimationWindowReflection.TryGetAnimationWindowState(out state))
                return false;

            activeRoot = AnimationWindowReflection.GetActiveRootGameObject(state);
            activeAnimationClip = AnimationWindowReflection.GetActiveAnimationClip(state);
            return true;
        }

        /// <summary>
        /// 編集対象クリップを設定する。
        /// Unity は activeAnimationClip 変更時に OnSelectionChanged → StopPreview/StopPlayback するため、
        /// 変更前の previewing / recording / playing / time を退避して復元する。
        /// </summary>
        public static void SetAnimationWindowClip(AnimationClip clip)
        {
            if (clip == null) return;
            var window = GetAnimationWindow();
            if (window == null) return;

            var state = CapturePlaybackState(window);
            window.GetType().GetProperty("animationClip", AnimationWindowReflection.InstanceFlags)?.SetValue(window, clip);

            // ExitGUI / 翌フレームの OnGUI で再度止められることがあるので 2 回復元する
            ScheduleRestorePlayback(state, pass: 0);
        }

        private struct PlaybackState
        {
            public bool Previewing;
            public bool Recording;
            public bool Playing;
            public float Time;
            public bool HasTime;
        }

        private static PlaybackState CapturePlaybackState(EditorWindow window)
        {
            var state = new PlaybackState
            {
                Previewing = AnimationWindowReflection.GetBool(window, "previewing"),
                Recording = AnimationWindowReflection.GetBool(window, "recording"),
                Playing = AnimationWindowReflection.GetBool(window, "playing"),
            };

            var timeProp = window.GetType().GetProperty("time", AnimationWindowReflection.InstanceFlags);
            if (timeProp != null && timeProp.PropertyType == typeof(float))
            {
                try
                {
                    state.Time = (float)timeProp.GetValue(window);
                    state.HasTime = true;
                }
                catch
                {
                    state.HasTime = false;
                }
            }
            return state;
        }

        private static void ScheduleRestorePlayback(PlaybackState state, int pass)
        {
            if (!state.Previewing && !state.Recording && !state.Playing && !state.HasTime)
                return;

            EditorApplication.delayCall += () =>
            {
                RestorePlaybackState(state);
                if (pass < 1)
                    ScheduleRestorePlayback(state, pass + 1);
            };
        }

        private static void RestorePlaybackState(PlaybackState state)
        {
            var window = GetAnimationWindow();
            if (window == null) return;

            // recording / playing は preview 前提。先に preview を戻す
            if (state.Previewing || state.Recording || state.Playing)
                AnimationWindowReflection.SetBool(window, "previewing", true, includeFields: true);

            if (state.Recording)
                AnimationWindowReflection.SetBool(window, "recording", true, includeFields: true);

            if (state.HasTime)
            {
                var timeProp = window.GetType().GetProperty("time", AnimationWindowReflection.InstanceFlags);
                if (timeProp != null && timeProp.CanWrite)
                {
                    try { timeProp.SetValue(window, state.Time); }
                    catch { }
                }
            }

            if (state.Playing)
                AnimationWindowReflection.SetBool(window, "playing", true, includeFields: true);

            window.Repaint();
        }

        /// <summary>Animationウィンドウが閉じていれば開き、指定クリップを編集対象にする</summary>
        public static void EnsureAnimationWindowOpenAndSetClip(AnimationClip clip)
        {
            if (clip == null) return;
            var window = GetAnimationWindow();
            if (window == null)
            {
                EditorApplication.ExecuteMenuItem("Window/Animation/Animation");
                EditorApplication.delayCall += () => SetAnimationWindowClip(clip);
                return;
            }

            if (!window.hasFocus)
                window.ShowTab();
            SetAnimationWindowClip(clip);
        }
    }
}
#endif
