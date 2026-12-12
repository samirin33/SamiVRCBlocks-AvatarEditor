# EX Animation Window

## 概要

**EX Animation Window** は、Unity 標準の Animation ウィンドウ（ドープシート）を Harmony で拡張する機能群です。選択キー間へイージングカーブを一括適用できます。

## 開き方

- Animation ウィンドウを開くと自動で有効になります（設定でオフ可）
- Preferences: **`Preferences/Samirin Editor Tools/EX Animation Window`**
- メニュー: **`SBAvatarEditor/Animation/EX Curve Palette`**（ドック可能ウィンドウ）
- Animation ツールバーのツールメニューからも開けます

## 使い方

### イージングカーブ表（Shift+C）

1. ドープシートで **キーを2つ以上選択**する（同一カーブ上の連続区間に適用）
2. **Shift+C** を押す（ポップアップ）
3. 表からカーブ種類を選ぶ（形状プレビューとボールのアニメーション付き）
4. セルをクリックすると、選択キー間の **Weighted ハンドル** を数式に近い立方ベジエで書き換える

> **注意:** 素の **C** は Unity 標準のキー接線モード切替です。上書きしません。

#### カーブ種類

| Family | 内容 |
|--------|------|
| Linear | 等速 |
| Ease | Sine |
| Quad / Cubic / Quart / Quint | 多項式 |
| Expo | 指数 |
| Circ | 円弧 |
| Over | Back（オーバーシュート） |

各 Family（Linear 以外）は **In / Out / InOut / OutIn** を持ちます。

### オプション・設定

- **EX Animation Window を有効化** … 全体のオン/オフ

## 注意事項

- イージング適用は編集可能な AnimationClip のみです（FBX 内蔵クリップなどは不可）
- キーは追加せず、区間両端の接線・ウェイト（Weighted）だけを変更します
- Expo / Circ / Over などは1区間の立方ベジエでは完全一致できず近似になります

## 関連

- [ループキー](16-loop-key.md)
- [Transform Wiggle / Squish](15-transform-wiggle-squish.md)
- [Animation Clip Selector](06-animation-clip-selector.md)
