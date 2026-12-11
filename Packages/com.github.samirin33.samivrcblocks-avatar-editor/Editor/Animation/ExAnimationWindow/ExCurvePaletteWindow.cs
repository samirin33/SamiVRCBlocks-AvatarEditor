#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Animation.Editor
{
    /// <summary>
    /// イージングカーブ表のドック可能ウィンドウ。
    /// ClipSelector と同様にメニュー / Animation ツールバーから開き、レイアウトにドッキングできる。
    /// </summary>
    public sealed class ExCurvePaletteWindow : EditorWindow
    {
        private const string WindowTitle = "EX Curve Palette";

        private readonly ExCurvePaletteUI _ui = new ExCurvePaletteUI();

        [MenuItem("SBAvatarEditor/Animation/EX Curve Palette", false, 8)]
        public static void Open()
        {
            // 旧 ShowPopup などで閉じられないインスタンスが残っていれば破棄する
            foreach (var existing in Resources.FindObjectsOfTypeAll<ExCurvePaletteWindow>())
            {
                if (existing != null)
                    existing.Close();
            }

            var window = GetWindow<ExCurvePaletteWindow>(WindowTitle);
            window.Setup();
            window.Focus();
        }

        private void OnEnable()
        {
            Setup();
            EditorApplication.update += Repaint;
        }

        private void OnDisable()
        {
            EditorApplication.update -= Repaint;
        }

        private void Setup()
        {
            titleContent = new GUIContent(WindowTitle);
            minSize = new Vector2(420f, 280f);
            _ui.Configure(onApplied: null, onOpenDockable: null);
            _ui.ResetAnimClock();
        }

        private void OnGUI()
        {
            // BeginArea なしで通常の EditorWindow レイアウト（閉じる・ドッキングを阻害しない）
            _ui.Draw();
        }
    }
}
#endif
