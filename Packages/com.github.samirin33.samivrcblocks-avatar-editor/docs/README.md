# 機能別ドキュメント

SamiVRCBlocks-AvatarEditor の各機能の使い方です。パッケージ全体の導入は [../README.md](../README.md) を先に読んでください。

トップメニューは **`SBAvatarEditor`** です。

## メニュー構成

| カテゴリ | 項目 |
|----------|------|
| **File** | Package Exporter / VN3 License Generator |
| **Animation** | Animation Clip Selector / AnimatorStateController / Animation Clip Binding Path Replace / Animator Controller Clip Replace / Transform Wiggle Squish / Loop Key / EX Curve Palette |
| **Parameter** | VRChat Avatar Param Setter / VRChat FaceTracking Param Setter |
| **Menu** | Rich Text Editor |
| **Performance** | FPS Limiter / Image Compressor / Item Analyzer |
| **Settings** | Animator Default Setting / Animator Binding |

メニューに無い拡張（右クリックや公式 Inspector への差し込み、Preferences）も下表に含めています。

## ドキュメント一覧

| # | 機能 | ひとこと | 詳細 |
|---|------|----------|------|
| 01 | Animator デフォルト設定 | 新規ステート・遷移・レイヤーに決めた初期値を自動適用する | [01](features/01-animator-default-setting.md) |
| 02 | Animator Behaviour コピー | StateMachineBehaviour を右クリックでコピー／ペーストする | [02](features/02-animator-behaviour-copy.md) |
| 03 | Animation Clip Binding Path Replace | クリップ内のバインドパスを一括リネームする | [03](features/03-animation-clip-binding-path-replace.md) |
| 04 | Animator Controller Clip Replace | Controller 内のクリップ参照を一括差し替える | [04](features/04-animator-controller-clip-replace.md) |
| 05 | VRChat Avatar Param Setter | 不足している VRChat 用パラメータを一括追加する | [05](features/05-vrc-avatar-param-setter.md) |
| 06 | Animation Clip Selector | 編集中 Animator の編集可能クリップ一覧を出す | [06](features/06-animation-clip-selector.md) |
| 07 | FPS Limiter | エディタ上の最大 FPS を制限する | [07](features/07-fps-limiter.md) |
| 08 | Package Exporter | 指定フォルダをバージョン付き UnityPackage で書き出す | [08](features/08-package-exporter.md) |
| 09 | VN3 License Generator | VN3 準拠の利用規約テキストを生成する | [09](features/09-license-generator.md) |
| 10 | Animator Binding | 遷移作成・ステート作成などのショートカット | [10](features/10-animator-binding.md) |
| 11 | AnimatorStateController | ステート／遷移の Inspector を編集しやすくする（パラメータ列も拡張） | [11](features/11-animator-state-controller.md) |
| 12 | Image Compressor | 画像のリサイズ・形式変換・圧縮 | [12](features/12-image-compressor.md) |
| 13 | Item Analyzer | プレハブのメッシュ／同期パラメータ等を解析する | [13](features/13-item-analyzer.md) |
| 14 | Menu Rich Text Editor | MA Menu / Expressions Menu 名を TMP リッチテキストで編集する | [14](features/14-menu-rich-text-editor.md) |
| 15 | Transform Wiggle / Squish | ウィグル／スクウィッシュ用 AnimationClip を作る | [15](features/15-transform-wiggle-squish.md) |
| 16 | ループキー | 編集中クリップに自然なループ用キーを足す | [16](features/16-loop-key.md) |
| 17 | VRC Dynamics Parameter Copy | PhysBone / Contact のパラメータ名を Inspector からコピーする | [17](features/17-vrc-dynamics-parameter-copy.md) |
| 18 | EX Animation Window | Animation ウィンドウへイージング一括適用などを足す | [18](features/18-ex-animation-window.md) |

新規ドキュメントは [FEATURE_TEMPLATE.md](FEATURE_TEMPLATE.md) をコピーし、この一覧へ行を追加してください。
