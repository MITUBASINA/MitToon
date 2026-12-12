# MitToon 開発ガイド (AI エージェント / 共同開発者向け)

ChatGPT (Codex) などの AI エージェントや、ほかの開発者がこのリポジトリを更新するときの決まりごとです。作業の前に全部読んでください。

## リポジトリ

| 項目 | 内容 |
|---|---|
| GitHub | https://github.com/MITUBASINA/MitToon |
| ブランチ | `main` (リリースもここから) |
| VCC リスティング | https://mitubasina.github.io/MitToon/index.json |
| 配布ページ | GitHub Pages (`Website/` の中身。`Build Repo Listing` が公開) |
| ライセンス | MIT (`Packages/com.mittoon.shader/LICENSE.md`、同梱コードの表記は `ThirdPartyNotices.txt`) |
| 作者 | MITUBASINA (X: @MITUBASINA) |
| 元テンプレート | vrchat-community/template-package |

## 何のリポジトリか

VRChat アバター用のトゥーンシェーダー MitToon の VPM パッケージです。

- Unity 2022.3 (VRChat の現行バージョン) / Built-in Render Pipeline。Unity 6 でもコンパイルが通ることを保ってください。
- 配布物は `Packages/com.mittoon.shader/` だけです。リポジトリ直下の `Assets/`、`ProjectSettings/` などはテンプレートの Unity プロジェクトです。
- `Tools/` は開発用のスクリプトで、配布物には入りません。

## フォルダ構成 (`Packages/com.mittoon.shader/`)

| 場所 | 中身 |
|---|---|
| `package.json` | パッケージ情報。`version` がリリース番号で、インスペクターの表示もここから読みます。`vpmDependencies` は `{}` でも消さないこと (消すとリスティング作成が落ちます) |
| `Shaders/MitToon.shader` | 本体。ほかのバリエーション (Outline / TwoPass / Tessellation / Gem / Fur とその組み合わせ) もそれぞれ `Properties` を持っています |
| `Shaders/MitToon Lite.shader`, `MitToon Lite Outline.shader` | 軽量版。**自動生成なので手で編集しない** (下の「Lite」参照) |
| `Shaders/MitToon FakeShadow.shader` | 疑似影 (別系統、プロパティも別) |
| `Shaders/Hidden/` | エディター用 (マスクペイント) |
| `Shaders/Include/MitToonInput.hlsl` | マテリアルのプロパティ宣言 (CBUFFER とテクスチャ) |
| `Shaders/Include/MitToonSurface.hlsl` | 表面 (メインカラー、レイヤー、ノーマル、発光、ディゾルブなど) |
| `Shaders/Include/MitToonLighting.hlsl` | 影、リム、マットキャップ、ライティング、色調補正 |
| `Shaders/Include/MitToonPassBIRP.hlsl` | 各パスの頂点 / フラグメント関数 |
| `Shaders/Include/MitToonPlatformBIRP.hlsl` | BIRP のライト、環境光、VRC Light Volumes |
| `Shaders/Include/MitToonCommon.hlsl` ほか | 共通関数、BRDF、GI、スクリーンスペース、テッセレーション、ファー |
| `Shaders/Include/ThirdParty/` | 同梱の外部コード (ライセンス表記を ThirdPartyNotices に) |
| `Editor/MitToonShaderGUI.cs` | インスペクター。`KeywordMap` (トグルとキーワードの対応)、`SyncKeywords`、`ApplyRenderMode`、`LiteModules` など |
| `Editor/MitToonBuildOptimizer.cs`, `MitToonShaderBake.cs` | アップロード時の最適化 (不要データの削除、設定の焼き込み、マスク統合、使われないパスの削除) |
| `Editor/MitToonPresets.cs`, `MitToonSectionPresets.cs` | プリセット |
| `Editor/MitToonCompatConverter.cs` | lilToon などからの変換 |
| `Editor/MitToonAvatarBatch.cs` | アバターのマテリアル一括設定 |
| `Editor/NDMF/`, `Editor/VRC/` | NDMF プラグインと VRChat SDK のビルドフック (それぞれ別 asmdef) |
| `Runtime/` | ランタイムコンポーネント (MitToon.Runtime asmdef) |

asmdef: `MitToon.Editor`, `MitToon.Runtime`, `MitToon.NDMF` (NDMF がある時だけ), `MitToon.VRC` (VRChat SDK がある時だけ)。

## 変更するときの決まり

### プロパティを足す / 変える
1. **すべての** MitToon シェーダー (`Shaders/*.shader`、FakeShadow と Hidden を除く) の `Properties` に同じ行を足す。ラベルは `"日本語|English"` の形。
2. `Shaders/Include/MitToonInput.hlsl` に宣言を足す (数値と色は CBUFFER の中)。
3. `Editor/MitToonShaderGUI.cs` の該当モジュールに表示を足す。
4. キーワードで切り替える機能なら `[Toggle(_LUMI_XXX)]` と `#pragma shader_feature_local` を全シェーダーに足し、`KeywordMap` にも登録する。キーワードを増やすと読み込みが重くなるので、なるべく uniform の `if` / `[branch]` で済ませる。
5. 最後に Lite を作り直す (下記)。

### Lite (軽量版)
- `MitToon.shader` / `MitToon Outline.shader` / `MitToonInput.hlsl` から `python Tools/make_lite.py` で生成します。これらを変えたら必ず実行して、生成物もコミットしてください。
- Lite で使える機能は `Tools/make_lite.py` の `FEATURES` (コンパイルに含める機能) と `OFF` (定数 0 にするトグル) で決まります。インスペクター側は `MitToonShaderGUI.cs` の `LiteModules` / `LiteHiddenProps` / `LiteHiddenCategories`。
- Lite では機能が常にコンパイルされているので、トグルで切り替えるには HLSL 側で `LUMI_LITE_ON(_UseXxx)` を使います (通常版では常に true になるマクロ)。

### 守ること
- **見た目を変えない**: 軽量化やリファクタリングで既存マテリアルの見た目が変わってはいけません。見た目が変わるのは、ユーザーが選ぶ新しいオプションだけにします。
- **他作者の製品名を書かない**: コードと UI に他のシェーダーやツールの名前を出さない。例外は VRC Light Volumes、lilToon、Poiyomi (どれも MIT) と ThirdPartyNotices。
- **既存のエンコーディングと改行を保つ**: `MitToonShaderGUI.cs` は UTF-8 (BOM 付き)。ほかのファイルも開いたときの形式のまま保存する。
- **[HDR] の色**: MitToon の `[HDR]` カラーは Unity がリニア変換しないので、C# から値を作るときは `.linear` を付けない (HDR でない色は付ける)。
- **fxc (DX11) の落とし穴**: 外側の条件が定数に畳まれる入れ子の `[branch]` は「duplicate attribute」エラーになります。`out` 引数の関数を early return の後で呼ぶ形も壊れやすいので避ける。
- **VR**: ステレオ (シングルパス インスタンシング) でコンパイルが通ることを保つ。演出系 (リム、マットキャップなど) は中央の目を基準にする既存の仕組み (`LumiStyleEyePositionWS` など) に合わせる。
- UI の文言は日本語を主に、英語も併記 (`T("日本語", "English")`)。

### テスト
- このリポジトリには自動テストがありません (テストは作者のローカル開発プロジェクトにあり、Unity が必要です)。
- Unity を動かせない環境では、変更点と確認してほしい箇所 (どのシェーダー、どの設定、どの見た目) を PR に書いて作者に確認を頼んでください。
- 少なくとも次は目で確かめる: HLSL の構文、全シェーダーへの追加漏れ、`MitToonInput.hlsl` との名前の一致、Lite の再生成。

## コミットとリリース

- 作業はブランチを切って Pull Request にしてください。`main` へのマージとリリースは作者が Unity で確認してから行います。
- コミットメッセージは英語で、リリースのコミットは `1.2.14: 要点, 要点` の形 (1 行目) と、変更内容の説明 (本文)。
- リリース手順 (作者):
  1. `package.json` の `version` を上げる。**一度出した番号は使い回さない** (`git tag` で確認。同じ番号だと VCC 利用者に更新が届かず、Build Release も失敗します)。
  2. プッシュして、Actions の **Build Release** を実行。
  3. リリースができると **Build Repo Listing** が動き、VCC のリスティングと GitHub Pages が更新されます。
  4. 失敗したリリースは、タグごと消してから作り直す。
