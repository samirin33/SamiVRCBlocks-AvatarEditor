#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// C キー用の一時パレット。PopupWindow なので外クリックで閉じる。
    /// </summary>
    internal sealed class ExCurvePalettePopup : PopupWindowContent
    {
        private readonly ExCurvePaletteUI _ui = new ExCurvePaletteUI();
        private Vector2 _size;
        private bool _closeRequested;

        public static void OpenNearMouse()
        {
            // PopupWindow.Show の activator は呼び出し元 OnGUI の GUI 座標
            var mouse = Event.current != null ? Event.current.mousePosition : new Vector2(200f, 200f);

            var content = new ExCurvePalettePopup();
            content._size = new Vector2(content._ui.PreferredWidth, Mathf.Min(content._ui.PreferredHeight, 720f));
            PopupWindow.Show(new Rect(mouse.x, mouse.y, 1f, 1f), content);
        }

        public override Vector2 GetWindowSize() => _size;

        public override void OnOpen()
        {
            _ui.Configure(
                onApplied: RequestClose,
                onOpenDockable: () =>
                {
                    RequestClose();
                    EditorApplication.delayCall += ExCurvePaletteWindow.Open;
                });
            _ui.ResetAnimClock();
            EditorApplication.update += RepaintHost;
        }

        public override void OnClose()
        {
            EditorApplication.update -= RepaintHost;
        }

        public override void OnGUI(Rect rect)
        {
            if (_closeRequested)
            {
                editorWindow.Close();
                return;
            }

            _ui.Draw(rect);

            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                RequestClose();
            }
        }

        private void RepaintHost()
        {
            if (editorWindow != null)
                editorWindow.Repaint();
        }

        private void RequestClose()
        {
            _closeRequested = true;
            editorWindow?.Repaint();
        }
    }
}
#endif
