# Beutl.Extensions.YtDlp

[yt-dlp](https://github.com/yt-dlp/yt-dlp) を使って動画・音声をダウンロードし、Beutl のタイムラインに追加する拡張機能です。

![アイコン](assets/icon.png)

UI は Beutl の表示言語に合わせて、日本語、英語、簡体字中国語、韓国語、スペイン語で表示されます。言語は Beutl の「設定」→「表示」→「言語」で選び、Beutl を再起動すると反映されます。

## 機能

- **Beutl のブラウザーからダウンロード**。YouTube などの視聴ページから、動画ごとに形式・画質と保存先を選んでダウンロードできます。
- **ツールタブ「yt-dlp」**（「検索」「履歴」の 2 画面）
  - 検索欄に**キーワード**を入れると YouTube / SoundCloud / ニコニコ動画 / Bilibili を検索し、サムネイル・タイトル・長さ・再生回数など、取得できた情報を一覧に表示します。件数は設定で変更できます（既定 20 件）。ニコニコ動画は公式のスナップショット検索 API を使用するため、最新の投稿が検索結果に反映されるまで時間がかかる場合があります。Bilibili は動画ごとに情報を取得するため、ほかのサイトより検索に時間がかかります。
  - 検索欄で **Enter** を押すと検索します。**URL** を入れると検索欄のアイコンが 🔍 から 🔗 に変わり、その動画を同じ行形式で 1 件表示します（`www.youtube.com/...` のようなスキーム無しの入力も可）。URL 入力は検索先の選択に関係なく、[yt-dlp の対応サイト](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md)の動画に利用できます。
  - 各行の **⬇** ボタン（または行のダブルクリック）で保存先（設定した保存先、未設定ならプロジェクトの `resources/yt-dlp/`）にダウンロード、**📚** ボタンで Beutl の素材フォルダー（`~/.beutl/materials/yt-dlp/`）にダウンロードします。ダウンロード中は行の中に進捗（%、サイズ、速度、残り時間）が出て、⬇ がキャンセル（✕）に変わります。完了は ✓ 付きの状態文字、失敗は赤い状態文字で分かります。
  - 各行の **形式**（「形式: 最高画質 ▾」）はその行がどの形式でダウンロードされるかを示します。クリックするとその動画の利用可能フォーマットを取得して個別に選べ、選ぶと「この動画: 1080p mp4」のようにアクセント色で表示されます。
  - ツールバーの **⚙** に共通設定をまとめています: 形式プリセット（最高画質（H.264 / MP4 優先）、1080p まで、720p まで、音声のみ（M4A）、カスタム引数）、カスタム引数、保存先、ダウンロード後にタイムラインへ追加。
  - 各行の 🌐 で動画ページをブラウザーで開けます。
  - ダウンロード完了後、再生ヘッドの位置に要素を追加します（映像 + 音声はグループ化され、空いているレイヤーに配置されます）。
  - 「履歴」画面では、ダウンロードしたファイルを再度タイムラインに追加したり、保存先フォルダーを開けます。履歴はファイルに直接保存されるのでタブを閉じても残り、Beutl でプロジェクトの名前を変えても引き継がれます。素材フォルダーへの履歴は `~/.beutl/yt-dlp-history.json`（すべてのプロジェクトで共有）、保存先への履歴はシーンと同じ場所の `.beutl/yt-dlp-history.json` です。「履歴から削除」はファイルを残したまま履歴だけを消します。
  - ツールバー右端の **⋮** から yt-dlp の更新とログの表示。
- **yt-dlp の自動インストール / 更新**: GitHub Releases から最新の展開済み（unpackaged）ビルドの zip を `~/.beutl/yt-dlp/` にダウンロード・展開し、SHA-256 で検証します。単一ファイル版は起動のたびに自己展開して数秒かかるため使いません。Beutl の「設定」→「追加コンポーネント」からも、インストール、更新、アンインストールができます。
- **AI エージェント向けの MCP ツール**: Beutl の「AI エージェント」設定からインストールした `beutl-agent` MCP サーバー経由で、エージェントが動画の検索からタイムラインへの追加までを行えます。詳しくは「[AI エージェントから使う](#ai-エージェントから使う)」を参照してください。
- **設定**（Beutl の設定 → 拡張機能）: yt-dlp の実行ファイル、FFmpeg の場所、既定の保存先、既定の形式、すべての呼び出しに付加する追加引数、検索結果の件数

## 動作要件

- Beutl 2.0.0-preview.25 以降
- FFmpeg（映像と音声の結合と、音声の m4a への変換に使います。YouTube の動画は多くが映像と音声に分かれて提供されるため、実質的に必須です。Beutl がインストールしたもの（Windows・Linux は `~/.beutl/ffmpeg`、macOS は Homebrew の `ffmpeg@8`）と PATH 上のものから、実際に起動できるものを自動検出します）
- yt-dlp は、拡張機能か、Beutl の「設定」→「追加コンポーネント」からインストールできます。既に PATH 上にある場合はそれを使います。
- JavaScript ランタイム（yt-dlp が YouTube の動画の取得に使います）。拡張機能から yt-dlp をインストール・更新すると、Deno も `~/.beutl/yt-dlp` に入ります。Deno の配布がない 32 ビット環境や、Deno の取得に失敗した環境では、yt-dlp だけが入ります。その場合は、[yt-dlp の案内](https://github.com/yt-dlp/yt-dlp/wiki/EJS)に沿って対応するランタイムを別途インストールしてください。パソコンにインストールされている Deno（2.3 以降）と Node.js（22 以降）も自動で検出します。自分で選ぶ場合は、追加引数に `--js-runtimes` を指定してください。
- YouTube が「HTTP Error 403」を返したときは、yt-dlp のメンテナーが案内している別のクライアント（[yt-dlp#18323](https://github.com/yt-dlp/yt-dlp/issues/18323)）と、既定のクライアントで 1 回ずつ再試行します。追加引数に `--extractor-args` がある場合は、その指定のまま再試行します。

## 利用上の注意

- この拡張機能は yt-dlp を呼び出すだけのフロントエンドです。ダウンロードするコンテンツの著作権と、各サイトの利用規約は、利用者ご自身の責任で確認してください。
- 権利者の許諾がないコンテンツや、サイトの利用規約でダウンロードが認められていないコンテンツはダウンロードしないでください。違法にアップロードされたものと知りながら著作物をダウンロードすることは、日本の著作権法で禁止されています。
- ダウンロードした素材を動画に使う場合も、権利者の許諾やライセンスの条件に従ってください。
- yt-dlp（[The Unlicense](https://github.com/yt-dlp/yt-dlp/blob/master/LICENSE)）はこの拡張機能に同梱していません。インストールを選んだときに GitHub の公式リリースから取得します。Deno（[MIT License](https://github.com/denoland/deno/blob/main/LICENSE.md)）も同じく同梱せず、yt-dlp のインストール時に GitHub の公式リリースから取得します。FFmpeg も同梱していません。

## 使い方

Beutl のブラウザーで視聴ページを開き、ブラウザーメニューの **「ファイルをダウンロード」** を選びます。動画情報の取得後にダイアログが開きます。画質プリセットや動画が提供する形式、保存先（設定済みのフォルダー・素材フォルダー・任意のフォルダー）、タイムラインへの追加を選び、**「ダウンロード」** で開始します。選択は今回のダウンロードにだけ適用され、進捗は yt-dlp タブに表示されます。

キーワードや URL を直接入力する場合は、yt-dlp タブから検索できます。

1. Beutl でシーンを開き、ツールタブの追加メニューから **yt-dlp** を開きます。
2. yt-dlp が見つからない場合はタブ内の **インストール** を押します（`~/.beutl/yt-dlp/` に保存されます）。
3. 検索欄にキーワードまたは URL を入力して Enter を押します。
4. 必要なら ⚙ で形式プリセットを、行の形式で動画ごとのフォーマットを選び、行の **⬇** を押します。「ダウンロード後にタイムラインへ追加」が有効なら完了後にタイムラインへ追加されます。

保存先が空の場合、プロジェクトフォルダーの `resources/yt-dlp/` に保存されます。

## AI エージェントから使う

Beutl が起動中のときは `beutl-agent` MCP サーバーに、起動していないときも、Beutl の「AI エージェント」設定からインストールした MCP サーバーに、次のツールが加わります。ツールは、この拡張機能のパッケージ ID `Beutl.Extensions.YtDlp` を前に付けた名前で一覧に出ます（`ytdlp_get_status` なら `Beutl.Extensions.YtDlp.ytdlp_get_status`）。以下の表と説明では、パッケージ ID を省いた名前で書きます。

エージェントが `instanceId` で Beutl を指定した呼び出しは、その Beutl で実行されます。シーンを扱うツールは、呼び出し時に Beutl で選択されているシーンを対象にします。Beutl のエージェントタブのスレッドからの呼び出しは、そのスレッドのシーンが対象です。そのシーンのプロジェクトがバックグラウンドで読み込まれていて、画面に表示されていないこともあります。

| ツール | 内容 |
| --- | --- |
| `ytdlp_get_status` | yt-dlp と FFmpeg の有無、JavaScript ランタイム、yt-dlp のバージョン、保存先と素材フォルダーの場所 |
| `ytdlp_install` | yt-dlp を GitHub の公式リリースからインストール・更新 |
| `ytdlp_search` | YouTube / SoundCloud / ニコニコ動画 / Bilibili のキーワード検索 |
| `ytdlp_get_info` | 1 本の動画のタイトル、長さ、利用できる形式 |
| `ytdlp_download` | ダウンロード、履歴への記録、タイムラインへの追加 |
| `ytdlp_list_history` | シーンの履歴と素材フォルダーの履歴 |

`ytdlp_download` の動作は次のとおりです。

- 形式は、プリセット（`best`、`upTo1080p`、`upTo720p`、`audioOnly`）か、`ytdlp_get_info` が返す `formatId` で選びます。指定しない場合は、設定の既定の形式を使います。
- 保存先は、yt-dlp タブに設定した保存先です。タブで設定していなければ拡張機能の設定の保存先、それもなければプロジェクトの `resources/yt-dlp/` を使います。`destination` に `materials` を指定すると素材フォルダーに保存し、`outputDirectory` に絶対パスを指定するとそのフォルダーに保存します。`outputDirectory` に指定できるのは、プロジェクトフォルダー、保存先、素材フォルダーの中だけです。シンボリックリンクで外へ出るパスも拒否します。
- 既定では、ダウンロードした動画を呼び出し時の再生ヘッドの位置に追加します。`startSeconds` と `layer` で位置を指定でき、指定したレイヤー以上の空いているレイヤーに置かれます。追加は元に戻せます。
- ダウンロードを待つあいだにシーンを閉じた場合、ファイルの保存と履歴への記録だけを行い、タイムラインには追加しません。

### Beutl を指定しない呼び出し

`instanceId` を付けずに、インストールした MCP サーバーで実行した呼び出しには、シーンもエディターもありません。検索（`ytdlp_search`）、動画の情報（`ytdlp_get_info`）、yt-dlp のインストール（`ytdlp_install`）、状態の確認（`ytdlp_get_status`）、素材フォルダーの履歴（`ytdlp_list_history`）は、そのまま使えます。`ytdlp_download` は、`addToTimeline` を `false` にして、`destination` に `materials` を指定するか、設定の保存先を使う場合に動きます。履歴に残るのは素材フォルダーへのダウンロードだけです。タイムラインへの追加を求めると、Beutl を指定して呼び直すよう案内するエラーを返します。この呼び出しは、Beutl の設定画面で保存した拡張機能の設定を、プロファイルの `extensionsSettings.json` から読み込んで使います。

エージェントに渡せる URL は http と https の動画ページだけです。プレイリストと、任意の yt-dlp 引数（カスタム引数）には対応していません。ダウンロードするコンテンツの権利と利用規約は、エージェントを使う場合もご自身で確認してください。

## 開発

### Beutl パッケージについて

`Beutl.Extensibility.Sdk` の `2.0.0-preview.25` を使用します。
SDK のバージョンは `.csproj` の `Project` 要素に直接指定しており、必要なパッケージは
`nuget.config` に登録された NuGet フィードから復元されます。
ブラウザーメニューの API（`BrowserDownloadExtension.TryDownloadPageAsync`）は 2.0.0-preview.14 で、MCP ツールの API（`McpToolExtension`）は 2.0.0-preview.16 で追加されたため、これより前の SDK ではビルドできません。MCP ツールの一覧上の名前にパッケージ ID が付き、インストールした MCP サーバーも拡張機能のツールを読み込むのは 2.0.0-preview.22 からです。yt-dlp のインストールに使う API（`RuntimeComponentExtension`）は 2.0.0-preview.24 で追加されました。

### ビルド・テスト

```bash
dotnet build Beutl.Extensions.YtDlp.slnx
dotnet test Beutl.Extensions.YtDlp.slnx
```

### Beutl で試す（サイドロード）

`DebugApplication=true` を付けてビルドすると `~/.beutl/sideloads/Beutl.Extensions.YtDlp/` に出力され、
次回起動時に Beutl が読み込みを確認します。

```bash
dotnet build src/Beutl.Extensions.YtDlp -c Debug -p:DebugApplication=true
```

ブラウザーメニューからのダウンロードも、公開版の Beutl 2.0.0-preview.25 以降でそのまま試せます。

### 公開手順

1. `src/Beutl.Extensions.YtDlp/Beutl.Extensions.YtDlp.csproj` の `Version` と `AssemblyVersion`、`PackageReleaseNotes` を更新し、[CHANGELOG.md](CHANGELOG.md) に変更点を追記します。
2. テストを通してからパッケージを作成します。`src/Beutl.Extensions.YtDlp/bin/Release/Beutl.Extensions.YtDlp.<version>.nupkg` ができます。

   ```bash
   dotnet test Beutl.Extensions.YtDlp.slnx
   dotnet pack src/Beutl.Extensions.YtDlp -c Release
   ```

3. [Beutl のデベロッパーページ](https://beutl.beditor.net/ja/developer)でリリースを作成し、`.nupkg` をアップロードします。対応バージョン（targetVersion）には SDK と同じ `2.0.0-preview.25` を入れます（NuGet のバージョン範囲として「これ以上」の意味になります）。
4. ストアの掲載情報は [docs/store-listing.md](docs/store-listing.md)、アイコンは [assets/icon.png](assets/icon.png) を使います。

## License

[MIT](LICENSE)
