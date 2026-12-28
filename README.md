# Just-Noticeable Texture Optimizer

NDMF-based non-destructive texture optimizer for VRChat avatars (lilToon aware).

> **Alpha release.** API・挙動は変わる可能性があります。

## Install

### VCC用インストーラーunitypackageによる方法（おすすめ）

https://github.com/Narazaka/Just-Noticeable-Texture-Optimizer/releases/latest から `net.narazaka.vrchat.jnto-installer.zip` をダウンロードして解凍し、対象のプロジェクトにインポートする。

### VCCによる方法

1. https://vpm.narazaka.net/ から「Add to VCC」ボタンを押してリポジトリをVCCにインストールします。
2. VCCでSettings→Packages→Installed Repositoriesの一覧中で「Narazaka VPM Listing」にチェックが付いていることを確認します。
3. アバタープロジェクトの「Manage Project」から「Just-Noticeable Texture Optimizer」をインストールします。

## Usage

アバタールートに `Just-Noticeable Texture Optimizer` コンポーネントを Add Component する。ビルド時に、着た状態を前後左右から描いて比べ、違いが気にならない大きさまでテクスチャを縮める。元のアセットは変更しない。

- **Preset**: 違いへの厳しさ。`High` や `Ultra` ほど縮みにくい。子の GameObject にもコンポーネントを付けると、その下だけ変えられる。布の質感を残したい服は `High` がよい
- **Exclude List**: 縮めないテクスチャ。GameObject を入れると、その下の Renderer が使うテクスチャをすべて除外する
- PC 向け。Android (Quest) や iOS 向けのビルドでは、圧縮済み (ASTC) のテクスチャは縮めない
- リップシンクに指定した顔のメッシュのテクスチャは縮めない
- `Tools/Jnto/Proposal Window` で、ビルドせずに結果の目安を見られる。`Tools/Just-Noticeable Texture Optimizer/Report` で、直近のビルドの結果を見られる
- 測った結果は `Library/Jnto` に保存され、変更が無ければ2回目からは描き直さない

## Changelog

- 0.1.0-alpha.2: Fixed the build failing on uncompressed RGB24 textures.
- 0.1.0-alpha.1: Reworked to choose texture sizes and formats by rendering the worn avatar and comparing the results. Settings other than the preset and the exclude list were removed.
- 0.1.0-alpha.0: Initial alpha release.

## License

[Zlib License](LICENSE.txt)
