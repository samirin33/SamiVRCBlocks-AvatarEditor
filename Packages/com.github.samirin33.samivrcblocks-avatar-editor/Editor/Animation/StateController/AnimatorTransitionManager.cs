using Samirin33.Editor;
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// <see cref="AnimatorStateControllerView"/> を独立ウィンドウで表示するホスト。
    /// 通常は Inspector 上書き（<see cref="AnimatorStateControllerInspectorPatch"/>）で同じビューが表示される。
    /// </summary>
    public sealed class AnimatorTransitionManager : EditorWindow
    {
        private AnimatorStateControllerView _view;
        private Vector2 _scroll;

        [MenuItem("SBAvatarEditor/Animation/AnimatorStateController", false, 3)]
        public static void Open()
        {
            var window = GetWindow<AnimatorTransitionManager>("AnimatorStateController");
            window.minSize = new Vector2(560f, 320f);
            window.EnsureView().HandleSelectionChange();
            // ウィンドウ表示直後は Selection / Animator の同期が次フレームまで遅れることがあるため再読み込みする
            EditorApplication.delayCall += () =>
            {
                if (window != null)
                    window.EnsureView().HandleSelectionChange();
            };
        }

        private AnimatorStateControllerView EnsureView()
        {
            if (_view != null)
                return _view;
            _view = new AnimatorStateControllerView { RepaintRequested = Repaint };
            _view.Enable();
            return _view;
        }

        private void OnEnable()
        {
            EnsureView();
            Repaint();
        }

        private void OnFocus()
        {
            Repaint();
        }

        private void OnSelectionChange() => EnsureView().HandleSelectionChange();

        private void OnDisable()
        {
            _view?.Dispose();
            _view = null;
        }

        private void OnGUI()
        {
            var view = EnsureView();
            SamirinEditorStyleHelper.DrawWithBlueBackground(() =>
            {
                EditorGUILayout.BeginVertical(GUILayout.ExpandHeight(true));
                _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));
                view.DrawContent();
                EditorGUILayout.EndScrollView();
                EditorGUILayout.EndVertical();
            }, new Rect(0, 0, position.width, position.height));
        }
    }
}
