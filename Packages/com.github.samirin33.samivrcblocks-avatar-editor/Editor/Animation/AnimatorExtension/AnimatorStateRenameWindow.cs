using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator グラフで選択中のステートのステート名を再クリックして変更する小さな入力ポップアップ。
    /// 入力は Animator ウィンドウとは別ウィンドウで受けるため、グラフ側の Delete / Ctrl+D / F などのキー操作は届かない。
    /// 自作のグローバルショートカットは <see cref="IsOpen"/> を見て無効化する。
    /// Enter / フォーカス喪失で確定、Esc で取り消し。
    /// </summary>
    internal sealed class AnimatorStateRenameWindow : EditorWindow
    {
        private const string ControlName = "SamirinAnimatorStateRename";
        /// <summary>Unity エディターの標準フォントサイズ。ノードのタイトルもこの大きさで描かれる。</summary>
        private const float BaseFontSize = 12f;

        private AnimatorState _state;
        private string _text;
        private float _zoom = 1f;
        private GUIStyle _fieldStyle;
        private bool _focusPending = true;
        private bool _finished;

        /// <summary>入力中か。true の間は Animator 用のショートカットを実行しない。</summary>
        public static bool IsOpen { get; private set; }

        /// <param name="labelScreenRect">ノードのステート名ラベル（スクリーン座標）。この位置・大きさにぴったり重ねて表示する。</param>
        /// <param name="zoom">グラフのズーム倍率。文字サイズを元のラベルに合わせるために使う。</param>
        public static void Open(AnimatorState state, Rect labelScreenRect, float zoom)
        {
            if (state == null)
                return;
            foreach (var existing in Resources.FindObjectsOfTypeAll<AnimatorStateRenameWindow>())
                existing.Close();

            var window = CreateInstance<AnimatorStateRenameWindow>();
            window._state = state;
            window._text = state.name;
            window._zoom = Mathf.Max(0.1f, zoom);
            // ShowAsDropDown は指定矩形の直下に出るため、下端がラベル上端に来る高さ 0 の矩形を渡し、あとで位置を厳密に合わせる
            window.ShowAsDropDown(new Rect(labelScreenRect.x, labelScreenRect.y, labelScreenRect.width, 0f), labelScreenRect.size);
            window.position = labelScreenRect;
            window.Focus();
        }

        private GUIStyle FieldStyle
        {
            get
            {
                if (_fieldStyle != null)
                    return _fieldStyle;
                // ノードのタイトルと同じ中央揃え・同じ文字サイズ（ズームに追従）。縦は欄の中央に置く
                _fieldStyle = new GUIStyle(EditorStyles.textField)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = Mathf.Max(1, Mathf.RoundToInt(BaseFontSize * _zoom)),
                    padding = new RectOffset(2, 2, 0, 0),
                    fixedHeight = 0f,
                    stretchHeight = true,
                };
                return _fieldStyle;
            }
        }

        private void OnEnable() => IsOpen = true;

        private void OnDisable() => IsOpen = false;

        private void OnLostFocus() => Commit();

        private void OnGUI()
        {
            if (_state == null)
            {
                Close();
                return;
            }

            var e = Event.current;
            if (e.type == EventType.KeyDown && GUI.GetNameOfFocusedControl() == ControlName)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    e.Use();
                    Commit();
                    return;
                }

                if (e.keyCode == KeyCode.Escape)
                {
                    e.Use();
                    Cancel();
                    return;
                }
            }

            GUI.SetNextControlName(ControlName);
            _text = EditorGUI.TextField(new Rect(0f, 0f, position.width, position.height), _text, FieldStyle);

            if (_focusPending)
            {
                EditorGUI.FocusTextInControl(ControlName);
                if (e.type == EventType.Repaint && GUI.GetNameOfFocusedControl() == ControlName)
                {
                    // 開いた直後は全選択にして、そのまま打ち直せるようにする
                    if (GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl) is TextEditor editor)
                        editor.SelectAll();
                    _focusPending = false;
                }
            }
        }

        private void Commit()
        {
            if (_finished)
                return;
            _finished = true;
            var state = _state;
            var newName = _text;
            Close();
            AnimatorStateNameLink.RenameManually(state, newName);
        }

        private void Cancel()
        {
            _finished = true;
            Close();
        }
    }
}
