# SamiVRCBlocks-AvatarEditor

VRChat Avatar 3.0 向けの Unity エディタ拡張です。Animator の編集時短、アニメーションクリップの一括操作、パラメータ追加、メニューのリッチテキスト編集など、アバター制作の手作業をメニューから減らせます。

## 必要環境

| 項目 | 条件 |
|------|------|
| Unity | 2022.3（VRChat 対応版） |
| VRChat Avatars | 3.7.0 以上 |
| SamiVRCBlocks-Avatar | 0.9.0 以上（同梱ランタイム／共通基盤） |

有料のキーは不要です。一部機能は Harmony で Unity / VRChat 公式 Inspector を拡張します。

## インストール

VPM リポジトリ: [https://samirin33.github.io/Samirin33VPM/](https://samirin33.github.io/Samirin33VPM/)

### VPM（推奨）

1. [VRChat Creator Companion](https://vcc.docs.vrchat.com/vpm/installation)（または ALCOM）を開く
2. **Settings** → **Packages** → **Add Repository**
3. `https://samirin33.github.io/Samirin33VPM/vpm.json` を追加する
4. プロジェクトのパッケージ一覧から **SamiVRCBlocks-AvatarEditor** を入れる（依存する **SamiVRCBlocks-Avatar** も入ります）

### 手動（UPM / Git）

1. 先に [SamiVRCBlocks-Avatar](https://github.com/samirin33/SamiVRCBlocks-Avatar) を入れる
2. `Window` → `Package Manager` → `+` → `Add package from git URL`
3. `https://github.com/samirin33/SamiVRCBlocks-AvatarEditor.git` を入力する

## 使い始め

1. Unity メニュー **`SBAvatarEditor`** を開く
2. 使いたい項目を選ぶ（例: **Animation** → **AnimatorStateController**）
3. 開いたウィンドウまたは上書きされた Inspector の案内に沿って操作する

メニュー構成の一覧と各機能の手順は [機能別ドキュメント](docs/README.md) にあります。

## メニュー構成

メニュー: **`SBAvatarEditor`**

| カテゴリ | 項目 |
|----------|------|
| **File** | Package Exporter / VN3 License Generator |
| **Animation** | Animation Clip Selector / AnimatorStateController / Animation Clip Binding Path Replace / Animator Controller Clip Replace / Transform Wiggle Squish / Loop Key / EX Curve Palette |
| **Parameter** | VRChat Avatar Param Setter / VRChat FaceTracking Param Setter |
| **Menu** | Rich Text Editor |
| **Performance** | FPS Limiter / Image Compressor / Item Analyzer |
| **Settings** | Animator Default Setting / Animator Binding |

メニュー外の拡張もあります（Animator Behaviour のコピー、PhysBone / Contact のパラメータ名コピー、Animation ウィンドウのイージングなど）。詳細は [docs/README.md](docs/README.md) を参照してください。

ビルド時コンポーネント本体は姉妹パッケージ [SamiVRCBlocks-Avatar](https://github.com/samirin33/SamiVRCBlocks-Avatar) です。

## ライセンス

MIT License

<details>
<summary>ツールと AI アシスタント向けの資料</summary>

SamiVRCBlocks-AvatarEditor は、VRChat アバター作者向けの Unity エディタ拡張パッケージです。トップメニュー `SBAvatarEditor` からツールを開き、Animator・AnimationClip・Expressions Menu・アセット処理を効率化します。ランタイム用 Udon は含みません。

存在する理由: Animator まわりの繰り返し作業（遷移の一括作成、パス置換、パラメータ不足の追加、メニュー表記のリッチテキスト）を、公式 UI の近くで短く済ませるためです。対象は Avatar 3.0 を Unity 上で編集する作者です。

- 表示名: SamiVRCBlocks-AvatarEditor
- パッケージ ID: `com.github.samirin33.samivrcblocks-avatar-editor`
- 版: `package.json` の `version`（リポジトリ同梱時点）
- Unity: 2022.3 / 言語: C#（Editor 専用）
- 依存: `com.vrchat.avatars` >= 3.7.0、`com.github.samirin33.samivrcblocks-avatar` >= 0.9.0
- ライセンス: MIT / 著者: samirin33
- 状態: 公開・継続開発
- 注意: 一部機能は Harmony による Inspector / ウィンドウ拡張

最小の使い方: `SBAvatarEditor` → `Animation` → `AnimatorStateController` を開き、編集中の Animator ステートの遷移条件を Inspector 上で編集する。

リンク:
- 機能一覧: `docs/README.md`
- 機能テンプレ: `docs/FEATURE_TEMPLATE.md`
- リポジトリ: https://github.com/samirin33/SamiVRCBlocks-AvatarEditor
- VPM: https://samirin33.github.io/Samirin33VPM/
- 姉妹: https://github.com/samirin33/SamiVRCBlocks-Avatar

</details>
