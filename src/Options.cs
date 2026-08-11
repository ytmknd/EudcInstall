using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EudcInstall
{
    internal enum Command
    {
        Help,
        Install,
        Uninstall,
        Status
    }

    internal sealed class Options
    {
        public Command Command = Command.Help;

        public string TtePath;
        public string EufPath;
        public bool NoEuf;

        /// <summary>
        /// 触るコードページ。日本語環境の 932 のみを既定とし、
        /// 936 / 949 / 950 には一切手を出さない。
        /// </summary>
        public int[] CodePages = { 932 };

        /// <summary>"all" / "current" / SID のカンマ区切り</summary>
        public string UsersSpec = "all";
        public bool NoDefaultProfile;
        public bool NoDotDefault;

        public bool FullPath;
        public bool NoBackup;
        public bool NoEnableEudc;
        public bool WhatIf;
        public bool Yes;
        public bool NoLog;
        public bool NoElevate;
        public bool Pause;
        public string LogPath;

        public string ParseError;

        public static string ExeDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'); }
        }

        public static Options Parse(string[] args)
        {
            var o = new Options();
            if (args.Length == 0)
            {
                o.Command = Command.Help;
                return o;
            }

            int i = 0;
            switch (args[0].ToLowerInvariant().TrimStart('-', '/'))
            {
                case "install": o.Command = Command.Install; i = 1; break;
                case "uninstall": o.Command = Command.Uninstall; i = 1; break;
                case "remove": o.Command = Command.Uninstall; i = 1; break;
                case "status": o.Command = Command.Status; i = 1; break;
                case "help": case "h": case "?": o.Command = Command.Help; return o;
                default:
                    o.ParseError = "不明なコマンド: " + args[0];
                    return o;
            }

            for (; i < args.Length; i++)
            {
                string a = args[i];
                string key = a.StartsWith("--") ? a.Substring(2)
                           : a.StartsWith("-") || a.StartsWith("/") ? a.Substring(1)
                           : null;
                if (key == null)
                {
                    o.ParseError = "不明な引数: " + a;
                    return o;
                }

                string inlineValue = null;
                int eq = key.IndexOf('=');
                if (eq >= 0)
                {
                    inlineValue = key.Substring(eq + 1);
                    key = key.Substring(0, eq);
                }
                key = key.ToLowerInvariant();

                Func<string> next = () =>
                {
                    if (inlineValue != null) return inlineValue;
                    if (i + 1 >= args.Length)
                    {
                        o.ParseError = "--" + key + " には値が必要です。";
                        return null;
                    }
                    return args[++i];
                };

                switch (key)
                {
                    case "tte": o.TtePath = next(); break;
                    case "euf": o.EufPath = next(); break;
                    case "no-euf": o.NoEuf = true; break;

                    case "codepages":
                    case "cp":
                        {
                            var v = next();
                            if (v == null) return o;
                            {
                                var list = new List<int>();
                                foreach (var part in v.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                                {
                                    int n;
                                    if (!int.TryParse(part.Trim(), out n))
                                    {
                                        o.ParseError = "コードページの指定が不正です: " + part;
                                        return o;
                                    }
                                    list.Add(n);
                                }
                                if (list.Count == 0) { o.ParseError = "--codepages が空です。"; return o; }
                                o.CodePages = list.Distinct().ToArray();
                            }
                            break;
                        }

                    case "users": o.UsersSpec = next(); break;
                    case "no-default-profile": o.NoDefaultProfile = true; break;
                    case "no-dot-default": o.NoDotDefault = true; break;

                    case "full-path": o.FullPath = true; break;
                    case "no-backup": o.NoBackup = true; break;
                    case "no-enable-eudc": o.NoEnableEudc = true; break;
                    case "whatif": case "what-if": case "dry-run": o.WhatIf = true; break;
                    case "y": case "yes": o.Yes = true; break;
                    case "no-log": o.NoLog = true; break;
                    case "log": o.LogPath = next(); break;
                    case "no-elevate": o.NoElevate = true; break;
                    case "pause": o.Pause = true; break;

                    default:
                        o.ParseError = "不明なオプション: " + a;
                        return o;
                }

                if (o.ParseError != null) return o;
            }

            o.ApplyDefaults();
            return o;
        }

        private void ApplyDefaults()
        {
            if (Command == Command.Install)
            {
                if (string.IsNullOrEmpty(TtePath))
                    TtePath = Path.Combine(ExeDir, "EUDC.TTE");

                if (!NoEuf && string.IsNullOrEmpty(EufPath))
                {
                    // --tte と同じフォルダの EUDC.EUF → exe と同じフォルダの EUDC.EUF の順に探す
                    var candidates = new List<string>();
                    try
                    {
                        var tteDir = Path.GetDirectoryName(Path.GetFullPath(TtePath));
                        if (!string.IsNullOrEmpty(tteDir))
                        {
                            var baseName = Path.GetFileNameWithoutExtension(TtePath);
                            candidates.Add(Path.Combine(tteDir, baseName + ".EUF"));
                            candidates.Add(Path.Combine(tteDir, "EUDC.EUF"));
                        }
                    }
                    catch { /* パス不正なら後段の検証でエラーになる */ }
                    candidates.Add(Path.Combine(ExeDir, "EUDC.EUF"));

                    EufPath = candidates.FirstOrDefault(File.Exists);
                }
            }

            if (NoEuf) EufPath = null;

            if (!NoLog && string.IsNullOrEmpty(LogPath) && Command != Command.Status)
            {
                LogPath = Path.Combine(Paths.DataDir,
                    string.Format("EudcInstall-{0:yyyyMMdd-HHmmss}.log", DateTime.Now));
            }
            if (NoLog) LogPath = null;
        }

        public const string HelpText = @"
外字インストーラ (EudcInstall) 1.0
  外字 (EUDC) を、この PC の全ユーザーおよび今後作成されるユーザーに適用します。
  Windows 11 で動作しなくなった『外字コピー屋さん (cpeudc)』の代替です。

  行う処理は次の 2 つだけです。
    1. EUDC.TTE / EUDC.EUF を %WINDIR%\Fonts へ配置する
    2. 各ユーザーの EUDC\932\SystemDefaultEUDCFont を設定する
       （システム既定の外字フォントとしての登録）
  フォントリンク (SystemLink) やフォント別の外字関連付けは行いません。
  コードページ 936 / 949 / 950 のレジストリには手を触れません。
  既に正しく設定されているユーザーは書き込みをスキップします。

使い方:
  EudcInstall install   [オプション]   外字をインストールする
  EudcInstall uninstall [オプション]   インストール内容を取り消す
  EudcInstall status                   現在の状態を表示する（読み取りのみ）
  EudcInstall help                     このヘルプを表示する

install / uninstall は管理者権限が必要です。管理者でない場合は自動で昇格します。

■ 主なオプション
  --tte <パス>          配置する外字フォント。既定は exe と同じ場所の EUDC.TTE
  --euf <パス>          外字エディタ用ビットマップ。既定は --tte と同じ場所の EUDC.EUF
  --no-euf              EUDC.EUF を配置しない

  --codepages <一覧>    レジストリに書くコードページ。既定は 932（日本語）のみ。
                        指定しなかったコードページのキーには一切触れません。
  --users <指定>        対象ユーザー。all（既定） / current / SID をカンマ区切り
  --no-default-profile  C:\Users\Default への書き込みを行わない
                        （＝今後作成されるユーザーには適用されなくなります）
  --no-dot-default      HKU\.DEFAULT（ログオン画面・SYSTEM）へ書き込まない

  --full-path           レジストリ値をフルパスにする（既定は ""EUDC.TTE"" の相対名）
  --no-backup           既存の EUDC.TTE / EUDC.EUF を退避しない
  --no-enable-eudc      gdi32!EnableEUDC を呼ばない（反映は再起動後になります）

  --whatif              何も変更せず、実行予定の操作だけを表示する
  -y, --yes             確認プロンプトを表示しない（無人実行用）
  --log <パス>          ログの出力先。既定は %ProgramData%\EudcInstall\
  --no-log              ログファイルを作らない
  --no-elevate          管理者でない場合に自動昇格せずエラー終了する
  --pause               終了時にキー入力を待つ

■ 終了コード
  0 成功 / 1 引数エラー / 2 権限不足・ユーザーキャンセル / 3 処理失敗 / 4 成功（要再起動）

■ 使用例
  EudcInstall status
  EudcInstall install --tte D:\外字\EUDC.TTE --euf D:\外字\EUDC.EUF --whatif
  EudcInstall install --tte D:\外字\EUDC.TTE --euf D:\外字\EUDC.EUF -y
  EudcInstall install --codepages 932 -y
  EudcInstall uninstall -y
";
    }
}
