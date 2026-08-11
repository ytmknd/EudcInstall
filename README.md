# 外字インストーラ (EudcInstall)

外字 (EUDC) を、この PC の **全ユーザーおよび今後作成されるユーザー** に適用するコマンドラインツールです。

---

## 何をするか

処理は次の 2 つだけです。

1. `EUDC.TTE` / `EUDC.EUF` を `%WINDIR%\Fonts\` へ配置する
2. 各ユーザーのレジストリに **システム既定の外字フォント** を登録する

```
HKEY_USERS\<各ユーザーの SID>\EUDC\932\SystemDefaultEUDCFont = "EUDC.TTE"
```

触るのは日本語のコードページ **932 のみ** です。936 / 949 / 950 のキーは触りません。
また、既に同じ値が設定されているユーザーは、キーの作成も含めて**何も書き込まずにスキップ**します。

書き込み先は以下のすべてです。

| 対象 | 内容 |
|---|---|
| ログオン中のユーザー | `HKEY_USERS\<SID>` へ直接書き込み |
| 未ログオンのユーザー | `NTUSER.DAT` を `RegLoadKey` で一時マウントして書き込み |
| `C:\Users\Default\NTUSER.DAT` | **新規ユーザーの雛形。今後作成されるユーザーはここを継承します** |
| `HKEY_USERS\.DEFAULT` | ログオン画面 / SYSTEM アカウント |

### 行わないこと

- フォントリンク (`HKLM\...\FontLink\SystemLink`) への登録
- フォント別の外字関連付け（`EUDC\932` にフォント名で個別の `.TTE` を紐づけるもの）
- コードページ 936 / 949 / 950 のレジストリ操作
- 既に正しく設定済みのユーザーへの書き込み

登録するのは **システム既定の外字フォント (`SystemDefaultEUDCFont`) のみ** です。

### 再起動なしで反映される仕組み

単にファイルをコピーしただけでは、実行中のセッションに反映されません。本ツールは
`gdi32.dll` の `EnableEUDC` を使い、次の順序で処理します。

```
EnableEUDC(FALSE)   ← 外字フォントをシステムから切り離す（ファイルのロックも外れる）
    ↓
EUDC.TTE / EUDC.EUF をコピー
    ↓
各ユーザーのレジストリを設定
    ↓
EnableEUDC(TRUE)    ← 外字フォントを接続し直す
    ↓
WM_FONTCHANGE をブロードキャスト（起動中アプリへ通知）
```

---

## 使い方（かんたん）

コマンドを打たずに使う場合は、以下のバッチをダブルクリックしてください。
`3_` と `9_` は実行時に UAC の確認ダイアログが表示されます。

| ファイル | 内容 |
|---|---|
| `1_現在の状態を確認.bat` | 今どうなっているかを表示（変更しません） |
| `2_変更内容を確認（ドライラン）.bat` | 何が変わるかだけを表示（変更しません） |
| `3_外字をインストール.bat` | 実際にインストールする |
| `9_外字をアンインストール.bat` | 設定を取り消す |

---

## 使い方（コマンドライン）

```
EudcInstall install   [オプション]   外字をインストールする
EudcInstall uninstall [オプション]   インストール内容を取り消す
EudcInstall status                   現在の状態を表示する（読み取りのみ・管理者不要）
EudcInstall help                     ヘルプを表示する
```

`install` / `uninstall` は管理者権限が必要です。管理者でない場合は UAC で自動的に昇格します。

### 典型的な手順

```bat
rem 1. 現状を確認する
EudcInstall status

rem 2. 何が変更されるか確認する（システムは一切変更しません）
EudcInstall install --tte D:\外字\EUDC.TTE --euf D:\外字\EUDC.EUF --whatif

rem 3. 実行する
EudcInstall install --tte D:\外字\EUDC.TTE --euf D:\外字\EUDC.EUF

rem 4. 結果を確認する
EudcInstall status
```

`EUDC.TTE` / `EUDC.EUF` を `EudcInstall.exe` と同じフォルダに置いておけば、
`--tte` / `--euf` の指定を省略できます。

### 主なオプション

| オプション | 既定値 | 説明 |
|---|---|---|
| `--tte <パス>` | exe と同じ場所の `EUDC.TTE` | 配置する外字フォント |
| `--euf <パス>` | `--tte` と同じ場所の `EUDC.EUF` | 外字エディタ用ビットマップ |
| `--no-euf` | — | `EUDC.EUF` を配置しない |
| `--codepages <一覧>` | `932` | 書き込むコードページ。指定しなかったものには触れません |
| `--users <指定>` | `all` | `all` / `current` / SID をカンマ区切り |
| `--no-default-profile` | — | `C:\Users\Default` へ書き込まない（**新規ユーザーに効かなくなります**） |
| `--no-dot-default` | — | `HKU\.DEFAULT` へ書き込まない |
| `--full-path` | — | レジストリ値をフルパス (`C:\WINDOWS\Fonts\EUDC.TTE`) にする |
| `--no-backup` | — | 既存ファイルを退避しない |
| `--no-enable-eudc` | — | `EnableEUDC` を呼ばない（反映は再起動後） |
| `--whatif` | — | 何も変更せず、実行予定の操作だけ表示 |
| `-y, --yes` | — | 確認プロンプトを出さない（無人実行用） |
| `--log <パス>` | `%ProgramData%\EudcInstall\` | ログの出力先 |
| `--no-log` | — | ログファイルを作らない |
| `--no-elevate` | — | 管理者でない場合に自動昇格せずエラー終了 |
| `--pause` | — | 終了時にキー入力を待つ |

### 終了コード

| 値 | 意味 |
|---|---|
| 0 | 成功 |
| 1 | 引数エラー |
| 2 | 権限不足 / UAC キャンセル |
| 3 | 処理失敗 |
| 4 | 成功したが再起動が必要（ファイルが使用中で置き換えを予約した場合） |

---

## 元に戻す

```bat
EudcInstall uninstall
```

- 全ユーザーの `EUDC\932\SystemDefaultEUDCFont` を削除します
  （`--codepages` で指定していないコードページのキーは残したままにします）
- `%ProgramData%\EudcInstall\Backup\` にバックアップがあれば `%WINDIR%\Fonts` へ復元し、
  無ければ配置した `EUDC.TTE` / `EUDC.EUF` を削除します

---

## 他の PC へ配布する

`bin\EudcInstall.exe` は .NET Framework 4.8 向けの単一 exe です。
Windows 10 / 11 には標準で搭載されているため、**追加のランタイムは不要** です。

```bat
rem 例: フォルダごとコピーして無人実行
\\server\share\EudcInstall\EudcInstall.exe install -y
```

`-y` を付けると確認プロンプトを出さずに実行します。ログオンスクリプトや
Intune / GPO からの配布にも使えます（管理者権限で実行してください）。

---

## 注意点

- 起動中のアプリケーションは、再起動しないと外字が表示されない場合があります。
- 他のユーザーが同時にサインインしている場合、そのセッションへの反映はサインアウト後になります。
- 別の管理者アカウントで昇格した場合、`EnableEUDC` は昇格先のセッションに対して働くため、
  対話中のセッションへ即時反映されないことがあります。その場合はサインアウトしてください。
- `EUDC.EUF` は外字エディタ (`eudcedit.exe`) が外字を再編集するためのビットマップ元データです。
  今後この PC で外字を追加・修正する予定があるなら、必ず一緒に配置してください。

---

## ビルド

```bat
build.bat
```

必要なもの:

- .NET SDK（`dotnet` コマンド）
- .NET Framework 4.8 ターゲティングパック

出力は `bin\EudcInstall.exe` です。

### ソース構成

| ファイル | 役割 |
|---|---|
| `src/Program.cs` | 引数解析の入口、UAC 昇格、コマンド振り分け |
| `src/Options.cs` | オプション定義とパース、ヘルプ文 |
| `src/EudcInstaller.cs` | install / uninstall / status の本体 |
| `src/UserProfiles.cs` | ProfileList の列挙、`NTUSER.DAT` の load / unload |
| `src/Native.cs` | P/Invoke（`EnableEUDC`、`RegLoadKey`、特権昇格、`MoveFileEx` ほか） |
| `src/Paths.cs` | 各種パス定数 |
| `src/Logger.cs` | コンソールとログファイルへの出力 |
