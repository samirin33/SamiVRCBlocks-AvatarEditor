using System;
using System.Globalization;
using Samirin33.AvatarEditor.Animation.Editor;
using UnityEngine;

namespace Samirin33.AvatarEditor.Tools.Editor
{
    /// <summary>
    /// Animator ウィンドウ / Inspector 拡張（Harmony）の設定。
    /// グラフ描画のたびに参照されるため、値は初回読み込み後にメモリへ保持する。
    /// </summary>
    internal static class AnimatorExtensionSettings
    {
        private const string Prefix = "Samirin33.AvatarEditor.AnimatorExtension.";

        private const float MinGrid = 1f;
        private const float MaxGrid = 500f;

        private static readonly Setting<bool> InspectorOverrideSetting = Bool("InspectorOverride", true);
        private static readonly Setting<bool> ParameterTreeSetting = Bool("ParameterTree", true);
        private static readonly Setting<bool> NodeInfoSetting = Bool("NodeInfo", true);
        private static readonly Setting<bool> UniformNodeSizeSetting = Bool("UniformNodeSize", true);
        private static readonly Setting<bool> GridVisibleSetting = Bool("GridVisible", true);
        private static readonly Setting<bool> GridSnapSetting = Bool("GridSnap", true);
        private static readonly Setting<float> GridXSetting = Float("GridX", 10f);
        private static readonly Setting<float> GridYSetting = Float("GridY", 10f);
        private static readonly Setting<float> GridMajorSetting = Float("GridMajorEvery", 10f);
        private static readonly Setting<bool> EdgeHighlightSetting = Bool("EdgeHighlight", true);
        private static readonly Setting<bool> EdgePassThroughSetting = Bool("EdgePassThrough", true);
        private static readonly Setting<bool> EditAnimationSetting = Bool("EditAnimation", true);
        private static readonly Setting<bool> BlendTreeColumnViewSetting = Bool("BlendTreeColumnView", true);
        private static readonly Setting<int> BlendTreeColumnsSetting = Int("BlendTreeColumns", AnimatorBlendTreeColumnView.DefaultColumnMask);
        private static readonly Setting<bool> WindowExtensionSetting = Bool("FooterExtended", true);
        private static readonly Setting<bool> FocusOnPlayModeSetting = Bool("FocusOnPlayMode", true);

        /// <summary>Animator 編集中の Inspector を AnimatorStateController 表示で上書きする。</summary>
        public static bool InspectorOverride { get => InspectorOverrideSetting.Value; set => InspectorOverrideSetting.Value = value; }

        /// <summary>
        /// Animator ウィンドウ全体の拡張 UI（グラフ・Parameters・BlendTree カラム・下部バー）。
        /// オフで Unity 従来表示。フッター右端のボタンから切り替えられる。
        /// </summary>
        public static bool WindowExtension { get => WindowExtensionSetting.Value; set => WindowExtensionSetting.Value = value; }

        /// <summary>Animator ウィンドウの Parameters 一覧をフォルダ階層表示にする。</summary>
        public static bool ParameterTree { get => ParameterTreeSetting.Value; set => ParameterTreeSetting.Value = value; }

        /// <summary>ステートノードに Clip 名・長さ・ループを表示する。</summary>
        public static bool NodeInfo { get => NodeInfoSetting.Value; set => NodeInfoSetting.Value = value; }

        /// <summary>Entry / Exit / Any State をステートと同じ大きさで表示する。</summary>
        public static bool UniformNodeSize { get => UniformNodeSizeSetting.Value; set => UniformNodeSizeSetting.Value = value; }

        public static bool GridVisible { get => GridVisibleSetting.Value; set => GridVisibleSetting.Value = value; }
        public static bool GridSnap { get => GridSnapSetting.Value; set => GridSnapSetting.Value = value; }

        public static float GridX { get => GridXSetting.Value; set => GridXSetting.Value = Mathf.Clamp(value, MinGrid, MaxGrid); }
        public static float GridY { get => GridYSetting.Value; set => GridYSetting.Value = Mathf.Clamp(value, MinGrid, MaxGrid); }

        /// <summary>太線を何マスごとに引くか（0 で太線なし）。</summary>
        public static int GridMajorEvery
        {
            get => Mathf.Clamp(Mathf.RoundToInt(GridMajorSetting.Value), 0, 100);
            set => GridMajorSetting.Value = Mathf.Clamp(value, 0, 100);
        }

        /// <summary>選択ノードに接続した遷移を強調・前面表示し、クリック判定も優先する。</summary>
        public static bool EdgeHighlight { get => EdgeHighlightSetting.Value; set => EdgeHighlightSetting.Value = value; }

        /// <summary>他ノードの上を通過する遷移を破線で描き、接続していないことを示す。</summary>
        public static bool EdgePassThrough { get => EdgePassThroughSetting.Value; set => EdgePassThroughSetting.Value = value; }

        /// <summary>遷移を作成したとき・ステートをドロップして確定したときに、グラフ上でアニメーション演出を行う。</summary>
        public static bool EditAnimation { get => EditAnimationSetting.Value; set => EditAnimationSetting.Value = value; }

        /// <summary>Animator ウィンドウの BlendTree 表示を、ノードグラフではなくカラム状の表で編集できるようにする。</summary>
        public static bool BlendTreeColumnView { get => BlendTreeColumnViewSetting.Value; set => BlendTreeColumnViewSetting.Value = value; }

        /// <summary>BlendTree のカラム表示で見せる列（<see cref="AnimatorBlendTreeColumnView.Column"/> のビットマスク）。</summary>
        public static int BlendTreeColumns { get => BlendTreeColumnsSetting.Value; set => BlendTreeColumnsSetting.Value = value; }

        /// <summary>
        /// Play モード開始時に表示位置を復元したあと、Animator ウィンドウへフォーカスを移すか。
        /// オフだと Game ビューなど他ウィンドウのフォーカスを奪わない。
        /// </summary>
        public static bool FocusOnPlayMode { get => FocusOnPlayModeSetting.Value; set => FocusOnPlayModeSetting.Value = value; }

        private static Setting<bool> Bool(string key, bool defaultValue) =>
            new Setting<bool>(key, defaultValue, ProjectScopedEditorSettings.GetBool, ProjectScopedEditorSettings.SetBool);

        private static Setting<int> Int(string key, int defaultValue) =>
            new Setting<int>(key, defaultValue,
                (k, d) => int.TryParse(ProjectScopedEditorSettings.GetString(k, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : d,
                (k, v) => ProjectScopedEditorSettings.SetString(k, v.ToString(CultureInfo.InvariantCulture)));

        private static Setting<float> Float(string key, float defaultValue) =>
            new Setting<float>(key, defaultValue,
                (k, d) => float.TryParse(ProjectScopedEditorSettings.GetString(k, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : d,
                (k, v) => ProjectScopedEditorSettings.SetString(k, v.ToString(CultureInfo.InvariantCulture)));

        private sealed class Setting<T>
        {
            private readonly string _key;
            private readonly T _default;
            private readonly Func<string, T, T> _read;
            private readonly Action<string, T> _write;
            private bool _loaded;
            private T _value;

            public Setting(string key, T defaultValue, Func<string, T, T> read, Action<string, T> write)
            {
                _key = Prefix + key;
                _default = defaultValue;
                _read = read;
                _write = write;
            }

            public T Value
            {
                get
                {
                    if (!_loaded)
                    {
                        _value = _read(_key, _default);
                        _loaded = true;
                    }

                    return _value;
                }
                set
                {
                    _value = value;
                    _loaded = true;
                    _write(_key, value);
                }
            }
        }
    }
}
