using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32;

namespace EudcInstall
{
    internal static class ExitCodes
    {
        public const int Success = 0;
        public const int ArgumentError = 1;
        public const int AccessDenied = 2;
        public const int Failed = 3;
        public const int RebootRequired = 4;
    }

    internal sealed class EudcInstaller
    {
        private readonly Options _opt;
        private readonly Logger _log;
        private bool _rebootRequired;
        private int _failed;

        private const string EudcValueName = "SystemDefaultEUDCFont";

        public EudcInstaller(Options opt, Logger log)
        {
            _opt = opt;
            _log = log;
        }

        private string RegistryValueData
        {
            get { return _opt.FullPath ? Paths.TargetTte : Paths.EudcFileName; }
        }

        // ==================================================================
        // install
        // ==================================================================

        public int Install()
        {
            if (!ValidateSource()) return ExitCodes.ArgumentError;

            List<UserTarget> targets;
            try
            {
                targets = UserProfiles.Enumerate(_opt, _log);
            }
            catch (Exception ex)
            {
                _log.Error("ユーザープロファイルの列挙に失敗しました: {0}", ex.Message);
                return ExitCodes.Failed;
            }

            PrintPlan(targets);

            if (_opt.WhatIf)
            {
                _log.Section("ドライラン");
                _log.Info("--whatif が指定されているため、以下は実際には変更しません。");
            }
            else if (!Confirm())
            {
                _log.Info("中止しました。");
                return ExitCodes.AccessDenied;
            }

            EnablePrivileges();

            // --- 1. 外字フォントをセッションから切り離す（ロック解除・即時反映の準備） ---
            _log.Section("外字フォントの切り離し (EnableEUDC false)");
            if (_opt.NoEnableEudc)
            {
                _log.Skip("--no-enable-eudc が指定されています。");
            }
            else if (_opt.WhatIf)
            {
                _log.Info("gdi32!EnableEUDC(FALSE) を呼び出します。");
            }
            else
            {
                string err;
                if (Native.EnableEudc(false, out err))
                    _log.Change("外字フォントを切り離しました。");
                else
                    _log.Skip("EnableEUDC(FALSE): {0}（未読み込みの場合は正常です）", err);
            }

            // --- 2. バックアップ ---
            _log.Section("既存ファイルのバックアップ");
            Backup();

            // --- 3. ファイル配置 ---
            _log.Section("外字ファイルの配置");
            DeployFile(_opt.TtePath, Paths.TargetTte);
            if (!string.IsNullOrEmpty(_opt.EufPath))
                DeployFile(_opt.EufPath, Paths.TargetEuf);
            else
                _log.Skip("EUDC.EUF は配置しません（外字エディタでの再編集用データです）。");

            // --- 4. ユーザーごとのレジストリ ---
            _log.Section("ユーザーごとのレジストリ設定");
            foreach (var t in targets) ApplyUser(t, true);

            // --- 5. 外字フォントを再接続 ---
            _log.Section("外字フォントの再接続 (EnableEUDC true)");
            if (_opt.NoEnableEudc)
            {
                _log.Skip("--no-enable-eudc が指定されています。反映はサインアウト／再起動後です。");
            }
            else if (_opt.WhatIf)
            {
                _log.Info("gdi32!EnableEUDC(TRUE) を呼び出し、WM_FONTCHANGE をブロードキャストします。");
            }
            else
            {
                string err;
                if (Native.EnableEudc(true, out err))
                    _log.Change("外字フォントを接続しました（再起動不要で反映されます）。");
                else
                    _log.Warn("EnableEUDC(TRUE) に失敗しました: {0}", err);

                Native.BroadcastFontChange();
                _log.Change("WM_FONTCHANGE を全ウィンドウへ通知しました。");
            }

            return Finish("インストール");
        }

        // ==================================================================
        // uninstall
        // ==================================================================

        public int Uninstall()
        {
            List<UserTarget> targets;
            try
            {
                targets = UserProfiles.Enumerate(_opt, _log);
            }
            catch (Exception ex)
            {
                _log.Error("ユーザープロファイルの列挙に失敗しました: {0}", ex.Message);
                return ExitCodes.Failed;
            }

            _log.Section("取り消し対象");
            _log.Info("ユーザー: {0} 件", targets.Count);
            foreach (var t in targets) _log.Info("    {0}", t.Describe());
            _log.Info("ファイル: {0} / {1}", Paths.TargetTte, Paths.TargetEuf);

            if (_opt.WhatIf) _log.Info("(--whatif: 実際には変更しません)");
            else if (!Confirm()) { _log.Info("中止しました。"); return ExitCodes.AccessDenied; }

            EnablePrivileges();

            _log.Section("外字フォントの切り離し");
            if (!_opt.NoEnableEudc && !_opt.WhatIf)
            {
                string err;
                if (Native.EnableEudc(false, out err)) _log.Change("外字フォントを切り離しました。");
                else _log.Skip("EnableEUDC(FALSE): {0}", err);
            }

            _log.Section("ユーザーごとのレジストリ削除");
            foreach (var t in targets) ApplyUser(t, false);

            _log.Section("ファイルの復元 / 削除");
            RestoreOrDelete(Paths.TargetTte);
            RestoreOrDelete(Paths.TargetEuf);

            if (!_opt.NoEnableEudc && !_opt.WhatIf && File.Exists(Paths.TargetTte))
            {
                string err;
                Native.EnableEudc(true, out err);
            }
            if (!_opt.WhatIf) Native.BroadcastFontChange();

            return Finish("アンインストール");
        }

        // ==================================================================
        // status
        // ==================================================================

        public int Status()
        {
            Console.WriteLine("外字 (EUDC) の現在の状態");
            Console.WriteLine();

            _log.Section("フォントファイル");
            ShowFile(Paths.TargetTte);
            ShowFile(Paths.TargetEuf);

            _log.Section("ユーザーごとのレジストリ (EUDC\\<コードページ>\\" + EudcValueName + ")");
            bool isAdmin = Program.IsAdministrator();
            if (!isAdmin)
                _log.Warn("管理者として実行していないため、他ユーザーや未ログオンのプロファイルは読めません。");
            else
                EnablePrivileges(quiet: true);

            List<UserTarget> targets = null;
            try
            {
                var opt2 = new Options
                {
                    Command = Command.Status,
                    UsersSpec = _opt.UsersSpec,
                    NoDefaultProfile = _opt.NoDefaultProfile,
                    NoDotDefault = _opt.NoDotDefault
                };
                targets = UserProfiles.Enumerate(opt2, null);
            }
            catch (Exception ex)
            {
                _log.Error("プロファイルの列挙に失敗しました: {0}", ex.Message);
            }

            if (targets != null)
            {
                foreach (var t in targets)
                {
                    try
                    {
                        UserProfiles.Access(t, false, root =>
                        {
                            var values = new List<string>();
                            using (var eudc = root.OpenSubKey("EUDC"))
                            {
                                if (eudc != null)
                                {
                                    foreach (var cp in eudc.GetSubKeyNames().OrderBy(x => x))
                                        using (var k = eudc.OpenSubKey(cp))
                                        {
                                            var v = k == null ? null : k.GetValue(EudcValueName) as string;
                                            if (!string.IsNullOrEmpty(v)) values.Add(cp + "=" + v);
                                        }
                                }
                            }
                            if (values.Count == 0) _log.Skip("{0}: 未設定", t.Describe());
                            else _log.Change("{0}: {1}", t.Describe(), string.Join(", ", values));
                        });
                    }
                    catch (Exception ex)
                    {
                        _log.Warn("{0}: 読み取れませんでした ({1})", t.Describe(), ex.Message);
                    }
                }
            }

            _log.Section("バックアップ");
            try
            {
                if (Directory.Exists(Paths.BackupRoot))
                {
                    var dirs = Directory.GetDirectories(Paths.BackupRoot)
                                        .OrderByDescending(d => d).ToList();
                    if (dirs.Count == 0) _log.Skip("バックアップはありません。");
                    foreach (var d in dirs)
                        _log.Info("    {0}  ({1})", Path.GetFileName(d),
                            string.Join(", ", Directory.GetFiles(d).Select(Path.GetFileName)));
                }
                else _log.Skip("バックアップはありません。");
            }
            catch (Exception ex)
            {
                _log.Warn("バックアップの列挙に失敗しました: {0}", ex.Message);
            }

            Console.WriteLine();
            return ExitCodes.Success;
        }

        // ==================================================================
        // 内部処理
        // ==================================================================

        private bool ValidateSource()
        {
            if (string.IsNullOrEmpty(_opt.TtePath) || !File.Exists(_opt.TtePath))
            {
                _log.Error("外字フォントが見つかりません: {0}", _opt.TtePath ?? "(未指定)");
                _log.Info("--tte で EUDC.TTE のパスを指定してください。");
                return false;
            }

            try
            {
                var head = ReadHead(_opt.TtePath, 4);
                // sfnt (TrueType) のシグネチャ 00 01 00 00、または 'ttcf' / 'OTTO'
                bool ok = (head[0] == 0x00 && head[1] == 0x01 && head[2] == 0x00 && head[3] == 0x00)
                          || (head[0] == 't' && head[1] == 't' && head[2] == 'c' && head[3] == 'f')
                          || (head[0] == 'O' && head[1] == 'T' && head[2] == 'T' && head[3] == 'O');
                if (!ok)
                {
                    _log.Error("{0} は TrueType フォントではないようです。", _opt.TtePath);
                    return false;
                }
            }
            catch (Exception ex)
            {
                _log.Error("{0} を読み取れません: {1}", _opt.TtePath, ex.Message);
                return false;
            }

            if (!string.IsNullOrEmpty(_opt.EufPath))
            {
                if (!File.Exists(_opt.EufPath))
                {
                    _log.Warn("EUDC.EUF が見つかりません: {0}（配置をスキップします）", _opt.EufPath);
                    _opt.EufPath = null;
                }
                else
                {
                    try
                    {
                        var sig = System.Text.Encoding.ASCII.GetString(ReadHead(_opt.EufPath, 31));
                        if (!sig.StartsWith("Windows EUDC Editor", StringComparison.Ordinal))
                            _log.Warn("{0} は外字エディタのビットマップファイルではないようです。そのまま配置します。", _opt.EufPath);
                    }
                    catch (Exception ex)
                    {
                        _log.Warn("{0} を読み取れません: {1}", _opt.EufPath, ex.Message);
                    }
                }
            }
            return true;
        }

        private static byte[] ReadHead(string path, int count)
        {
            var buf = new byte[count];
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int read = 0;
                while (read < count)
                {
                    int n = fs.Read(buf, read, count - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            return buf;
        }

        private void PrintPlan(List<UserTarget> targets)
        {
            _log.Section("実行内容");
            _log.Info("外字フォント   : {0}", _opt.TtePath);
            _log.Info("               → {0}", Paths.TargetTte);
            _log.Info("編集用ビットマップ: {0}", string.IsNullOrEmpty(_opt.EufPath) ? "(なし)" : _opt.EufPath);
            if (!string.IsNullOrEmpty(_opt.EufPath))
                _log.Info("               → {0}", Paths.TargetEuf);
            _log.Info("レジストリ値   : EUDC\\{0}\\{1} = \"{2}\"",
                CodePageLabel, EudcValueName, RegistryValueData);
            _log.Info("                 （指定外のコードページのキーには触れません）");
            _log.Info("対象ユーザー   : {0} 件", targets.Count);
            foreach (var t in targets) _log.Info("    {0}", t.Describe());

            if (!targets.Any(t => t.IsDefaultProfile))
                _log.Warn("既定プロファイル (C:\\Users\\Default) が対象に含まれていません。今後作成されるユーザーには適用されません。");
        }

        private bool Confirm()
        {
            if (_opt.Yes) return true;
            if (Console.IsInputRedirected)
            {
                _log.Error("入力がリダイレクトされています。無人実行するには -y を指定してください。");
                return false;
            }
            Console.WriteLine();
            Console.Write("続行しますか? [y/N]: ");
            var ans = Console.ReadLine();
            Console.WriteLine();
            return ans != null && ans.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
        }

        private void EnablePrivileges(bool quiet = false)
        {
            foreach (var priv in new[] { "SeBackupPrivilege", "SeRestorePrivilege" })
            {
                string err;
                if (!Native.EnablePrivilege(priv, out err) && !quiet)
                    _log.Warn("{0} を有効化できませんでした: {1}", priv, err);
            }
        }

        private void Backup()
        {
            if (_opt.NoBackup) { _log.Skip("--no-backup が指定されています。"); return; }

            var existing = new[] { Paths.TargetTte, Paths.TargetEuf }.Where(File.Exists).ToList();
            if (existing.Count == 0) { _log.Skip("退避が必要な既存ファイルはありません。"); return; }

            string dir = Path.Combine(Paths.BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            if (_opt.WhatIf)
            {
                foreach (var f in existing) _log.Info("{0} → {1}", f, dir);
                return;
            }

            try
            {
                Directory.CreateDirectory(dir);
                foreach (var f in existing)
                {
                    File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
                    _log.Change("{0} を退避しました → {1}", Path.GetFileName(f), dir);
                }
            }
            catch (Exception ex)
            {
                _log.Warn("バックアップに失敗しました: {0}", ex.Message);
            }
        }

        private void DeployFile(string source, string dest)
        {
            try
            {
                if (File.Exists(dest) && FileHash(source) == FileHash(dest))
                {
                    _log.Skip("{0} は既に同一内容です。", dest);
                    return;
                }
            }
            catch { /* ハッシュが取れなければそのままコピーを試みる */ }

            if (_opt.WhatIf)
            {
                _log.Info("{0} → {1}", source, dest);
                return;
            }

            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.Copy(source, dest, true);
                    _log.Change("{0} を配置しました。", dest);
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    if (attempt == 4)
                    {
                        _log.Warn("{0} を直接置き換えられませんでした: {1}", dest, ex.Message);
                        if (ScheduleReplaceOnReboot(source, dest)) return;
                        _log.Error("{0} の配置に失敗しました。", dest);
                        _failed++;
                        return;
                    }
                    Thread.Sleep(200);
                }
                catch (Exception ex)
                {
                    _log.Error("{0} の配置に失敗しました: {1}", dest, ex.Message);
                    _failed++;
                    return;
                }
            }
        }

        /// <summary>
        /// 他セッションが掴んでいて置き換えられない場合、再起動時に置き換えるよう予約する。
        /// </summary>
        private bool ScheduleReplaceOnReboot(string source, string dest)
        {
            string staging = dest + ".new";
            try
            {
                File.Copy(source, staging, true);
                if (Native.MoveFileEx(staging, dest,
                        Native.MOVEFILE_REPLACE_EXISTING | Native.MOVEFILE_DELAY_UNTIL_REBOOT))
                {
                    _rebootRequired = true;
                    _log.Change("{0} は次回起動時に置き換えられるよう予約しました。", dest);
                    return true;
                }
                _log.Error("MoveFileEx の予約に失敗しました (エラー {0})。",
                    System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                try { File.Delete(staging); } catch { }
                return false;
            }
            catch (Exception ex)
            {
                _log.Error("再起動時置き換えの準備に失敗しました: {0}", ex.Message);
                return false;
            }
        }

        private void RestoreOrDelete(string dest)
        {
            string backup = null;
            try
            {
                if (Directory.Exists(Paths.BackupRoot))
                {
                    backup = Directory.GetDirectories(Paths.BackupRoot)
                        .OrderByDescending(d => d)
                        .Select(d => Path.Combine(d, Path.GetFileName(dest)))
                        .FirstOrDefault(File.Exists);
                }
            }
            catch { }

            if (_opt.WhatIf)
            {
                if (backup != null) _log.Info("{0} → {1} を復元", backup, dest);
                else if (File.Exists(dest)) _log.Info("{0} を削除", dest);
                return;
            }

            try
            {
                if (backup != null)
                {
                    File.Copy(backup, dest, true);
                    _log.Change("{0} をバックアップから復元しました。", dest);
                }
                else if (File.Exists(dest))
                {
                    File.Delete(dest);
                    _log.Change("{0} を削除しました。", dest);
                }
                else
                {
                    _log.Skip("{0} は存在しません。", dest);
                }
            }
            catch (Exception ex)
            {
                _log.Warn("{0} の処理に失敗しました: {1}（再起動後に手動で削除してください）", dest, ex.Message);
            }
        }

        private void ApplyUser(UserTarget t, bool install)
        {
            try
            {
                if (_opt.WhatIf)
                {
                    List<int> pending = null;
                    try
                    {
                        UserProfiles.Access(t, false, root =>
                        {
                            pending = install ? GetPendingCodePages(root) : GetPresentCodePages(root);
                        });
                    }
                    catch (Exception ex)
                    {
                        _log.Info("{0}: EUDC\\{1}\\{2} を{3}（現在値を確認できませんでした: {4}）",
                            t.Describe(), CodePageLabel, EudcValueName,
                            install ? "設定" : "削除", ex.Message);
                        return;
                    }

                    if (pending.Count == 0)
                        _log.Skip("{0}: {1}のためスキップ", t.Describe(),
                            install ? "既に設定済み" : "設定が無い");
                    else
                        _log.Info("{0}: EUDC\\{1}\\{2} を{3}",
                            t.Describe(),
                            string.Join("|", pending.Select(c => c.ToString()).ToArray()),
                            EudcValueName,
                            install ? "設定" : "削除");
                    return;
                }

                int changed = 0, same = 0;
                UserProfiles.Access(t, true, root =>
                {
                    if (install) WriteEudcValues(root, ref changed, ref same);
                    else RemoveEudcValues(root, ref changed);
                });

                if (changed > 0)
                    _log.Change("{0}: {1} 件を{2}しました。", t.Describe(), changed, install ? "設定" : "削除");
                else if (same > 0)
                    _log.Skip("{0}: 既に設定済みのため何もしませんでした。", t.Describe());
                else
                    _log.Skip("{0}: 変更はありません。", t.Describe());
            }
            catch (Exception ex)
            {
                _log.Error("{0}: 失敗しました: {1}", t.Describe(), ex.Message);
                _failed++;
            }
        }

        /// <summary>対象コードページの現在値を読む（存在しなければ null）。</summary>
        private string ReadCurrentValue(RegistryKey root, int codePage)
        {
            using (var eudc = root.OpenSubKey("EUDC"))
            {
                if (eudc == null) return null;
                using (var k = eudc.OpenSubKey(codePage.ToString()))
                    return k == null ? null : k.GetValue(EudcValueName) as string;
            }
        }

        /// <summary>設定が必要な（値が違う／未設定の）コードページ。</summary>
        private List<int> GetPendingCodePages(RegistryKey root)
        {
            return _opt.CodePages
                .Where(cp => !string.Equals(ReadCurrentValue(root, cp), RegistryValueData,
                                            StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        /// <summary>対象コードページのうち、実際に値が設定されているもの。</summary>
        private List<int> GetPresentCodePages(RegistryKey root)
        {
            return _opt.CodePages.Where(cp => ReadCurrentValue(root, cp) != null).ToList();
        }

        private string CodePageLabel
        {
            get { return string.Join("|", _opt.CodePages.Select(c => c.ToString()).ToArray()); }
        }

        /// <summary>
        /// 対象コードページのうち、値が違う／未設定のものだけを書き込む。
        /// 既に正しく設定済みなら CreateSubKey も含めて一切レジストリに触らない。
        /// </summary>
        private void WriteEudcValues(RegistryKey root, ref int changed, ref int same)
        {
            var needed = GetPendingCodePages(root);
            same += _opt.CodePages.Length - needed.Count;
            if (needed.Count == 0) return;

            using (var eudc = root.CreateSubKey("EUDC"))
            {
                foreach (var cp in needed)
                {
                    using (var k = eudc.CreateSubKey(cp.ToString()))
                    {
                        k.SetValue(EudcValueName, RegistryValueData, RegistryValueKind.String);
                        changed++;
                    }
                }
            }
        }

        /// <summary>
        /// 対象コードページの SystemDefaultEUDCFont だけを削除する。
        /// 指定外のコードページ（936 / 949 / 950 など）のキーには触れない。
        /// </summary>
        private void RemoveEudcValues(RegistryKey root, ref int changed)
        {
            bool eudcMayBeEmpty;

            using (var eudc = root.OpenSubKey("EUDC", true))
            {
                if (eudc == null) return;

                foreach (var cp in _opt.CodePages)
                {
                    string name = cp.ToString();
                    bool subKeyEmpty = false;

                    using (var k = eudc.OpenSubKey(name, true))
                    {
                        if (k == null) continue;
                        if (k.GetValue(EudcValueName) == null) continue;

                        k.DeleteValue(EudcValueName, false);
                        changed++;
                        subKeyEmpty = k.ValueCount == 0 && k.SubKeyCount == 0;
                    }

                    // 値が無くなって空になったコードページキーだけを削除する
                    if (subKeyEmpty) eudc.DeleteSubKey(name, false);
                }

                eudcMayBeEmpty = eudc.ValueCount == 0 && eudc.SubKeyCount == 0;
            }

            // 他のコードページが残っていない場合だけ EUDC キー自体を削除する
            if (eudcMayBeEmpty) root.DeleteSubKey("EUDC", false);
        }

        private void ShowFile(string path)
        {
            if (!File.Exists(path))
            {
                _log.Skip("{0} : なし", path);
                return;
            }
            var fi = new FileInfo(path);
            string hash;
            try { hash = FileHash(path).Substring(0, 16) + "..."; }
            catch (Exception ex) { hash = "(" + ex.Message + ")"; }
            _log.Change("{0} : {1:N0} バイト / {2:yyyy-MM-dd HH:mm:ss} / SHA256 {3}",
                path, fi.Length, fi.LastWriteTime, hash);
        }

        private static string FileHash(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        private int Finish(string what)
        {
            _log.Section("結果");
            if (_opt.WhatIf)
            {
                _log.Info("--whatif のため、システムは変更されていません。");
                return ExitCodes.Success;
            }

            if (_failed > 0 || _log.ErrorCount > 0)
            {
                _log.Error("{0}中にエラーが {1} 件発生しました。", what, Math.Max(_failed, _log.ErrorCount));
                return ExitCodes.Failed;
            }

            _log.Info("{0}が完了しました。", what);
            _log.Info("・起動中のアプリケーションは、再起動しないと外字が表示されない場合があります。");
            _log.Info("・他のユーザーが同時にサインインしている場合、そのセッションへの反映は");
            _log.Info("  サインアウト後になります。");
            if (!_opt.NoEnableEudc)
            {
                _log.Info("・別の管理者アカウントで昇格した場合、対話中のセッションへの即時反映は");
                _log.Info("  行われないことがあります。その場合はサインアウトしてください。");
            }
            else
            {
                _log.Info("・--no-enable-eudc を指定したため、反映はサインアウト／再起動後です。");
            }

            if (_rebootRequired)
            {
                _log.Warn("ファイルが使用中だったため、置き換えは次回起動時に行われます。再起動してください。");
                return ExitCodes.RebootRequired;
            }
            return ExitCodes.Success;
        }
    }
}
