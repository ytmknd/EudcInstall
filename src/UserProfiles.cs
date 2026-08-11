using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace EudcInstall
{
    /// <summary>レジストリを書き込む対象ユーザー 1 件分。</summary>
    internal sealed class UserTarget
    {
        /// <summary>画面表示用の名前</summary>
        public string DisplayName;

        /// <summary>SID 文字列（.DEFAULT / Default プロファイルの場合は疑似値）</summary>
        public string Sid;

        /// <summary>HKEY_USERS 直下のサブキー名。ハイブ読み込みが必要な場合は null。</summary>
        public string LoadedSubKey;

        /// <summary>読み込むべき NTUSER.DAT のパス（LoadedSubKey が null のとき有効）</summary>
        public string HiveFile;

        /// <summary>新規ユーザーの雛形（C:\Users\Default）かどうか</summary>
        public bool IsDefaultProfile;

        public bool NeedsLoad { get { return LoadedSubKey == null; } }

        public string Describe()
        {
            string kind = IsDefaultProfile ? "新規ユーザーの雛形"
                        : Sid == ".DEFAULT" ? "ログオン画面 / SYSTEM"
                        : NeedsLoad ? "未ログオン" : "ログオン中";
            return string.Format("{0} [{1}] ({2})", DisplayName, Sid, kind);
        }
    }

    internal static class UserProfiles
    {
        private const string ProfileListKey =
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";

        /// <summary>
        /// 書き込み対象ユーザーを列挙する。
        /// ProfileList の実ユーザー（S-1-5-21-* / S-1-12-1-*）＋ Default プロファイル ＋ HKU\.DEFAULT。
        /// </summary>
        public static List<UserTarget> Enumerate(Options opt, Logger log)
        {
            var result = new List<UserTarget>();

            HashSet<string> loadedHives = GetLoadedHiveNames();
            HashSet<string> wantedSids = null;
            bool currentOnly = false;

            if (!string.IsNullOrEmpty(opt.UsersSpec) &&
                !opt.UsersSpec.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                if (opt.UsersSpec.Equals("current", StringComparison.OrdinalIgnoreCase))
                {
                    currentOnly = true;
                }
                else
                {
                    wantedSids = new HashSet<string>(
                        opt.UsersSpec.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                                     .Select(s => s.Trim()),
                        StringComparer.OrdinalIgnoreCase);
                }
            }

            string currentSid = null;
            try { currentSid = WindowsIdentity.GetCurrent().User.Value; }
            catch { /* 取得できなくても致命的ではない */ }

            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var profileList = hklm.OpenSubKey(ProfileListKey))
            {
                if (profileList == null)
                    throw new InvalidOperationException("ProfileList キーを開けませんでした。");

                foreach (var sid in profileList.GetSubKeyNames().OrderBy(s => s, StringComparer.OrdinalIgnoreCase))
                {
                    if (!IsRealUserSid(sid)) continue;
                    if (currentOnly && !string.Equals(sid, currentSid, StringComparison.OrdinalIgnoreCase)) continue;
                    if (wantedSids != null && !wantedSids.Contains(sid)) continue;

                    string profilePath;
                    using (var pk = profileList.OpenSubKey(sid))
                    {
                        if (pk == null) continue;
                        profilePath = ExpandRegistryString(pk, "ProfileImagePath");
                    }
                    if (string.IsNullOrEmpty(profilePath)) continue;

                    var t = new UserTarget
                    {
                        DisplayName = Path.GetFileName(profilePath.TrimEnd('\\')),
                        Sid = sid
                    };

                    if (loadedHives.Contains(sid))
                    {
                        t.LoadedSubKey = sid;
                    }
                    else
                    {
                        t.HiveFile = Path.Combine(profilePath, "NTUSER.DAT");
                        if (ConfirmedMissing(t.HiveFile))
                        {
                            if (log != null)
                                log.Warn("NTUSER.DAT が見つからないためスキップします: {0}", t.HiveFile);
                            continue;
                        }
                    }
                    result.Add(t);
                }

                // 新規ユーザーの雛形（C:\Users\Default）
                if (!opt.NoDefaultProfile && !currentOnly && wantedSids == null)
                {
                    string defaultProfile = ExpandRegistryString(profileList, "Default");
                    if (string.IsNullOrEmpty(defaultProfile))
                        defaultProfile = Path.Combine(
                            Path.GetPathRoot(Paths.WindowsDir) + "Users", "Default");

                    string hive = Path.Combine(defaultProfile, "NTUSER.DAT");
                    if (!ConfirmedMissing(hive))
                    {
                        result.Add(new UserTarget
                        {
                            DisplayName = "Default (新規ユーザーの雛形)",
                            Sid = "Default",
                            HiveFile = hive,
                            IsDefaultProfile = true
                        });
                    }
                    else if (log != null)
                    {
                        log.Warn("既定プロファイルのハイブが見つかりません: {0}", hive);
                    }
                }
            }

            // ログオン画面 / SYSTEM
            if (!opt.NoDotDefault && !currentOnly && wantedSids == null)
            {
                result.Add(new UserTarget
                {
                    DisplayName = ".DEFAULT",
                    Sid = ".DEFAULT",
                    LoadedSubKey = ".DEFAULT"
                });
            }

            return result;
        }

        /// <summary>
        /// ファイルが「確実に存在しない」ときだけ true を返す。
        /// 他ユーザーのプロファイルフォルダは非管理者だと参照できず File.Exists が
        /// 常に false を返すため、判定できない場合は「存在する」側に倒す。
        /// </summary>
        private static bool ConfirmedMissing(string file)
        {
            try
            {
                if (File.Exists(file)) return false;

                string dir = Path.GetDirectoryName(file);
                if (string.IsNullOrEmpty(dir)) return true;
                if (!Directory.Exists(dir)) return true;

                // 読めないフォルダなら例外になる → 判定不能として「存在する」扱い
                Directory.GetFiles(dir, "NTUSER.DAT");
                return true;
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (IOException) { return false; }
        }

        private static string ExpandRegistryString(RegistryKey key, string valueName)
        {
            var v = key.GetValue(valueName, null, RegistryValueOptions.None) as string;
            return string.IsNullOrEmpty(v) ? null : Environment.ExpandEnvironmentVariables(v);
        }

        /// <summary>サービスアカウント等を除いた実ユーザーの SID か。</summary>
        private static bool IsRealUserSid(string sid)
        {
            // ローカル/ドメインユーザー: S-1-5-21-...
            // Azure AD / Microsoft アカウント: S-1-12-1-...
            return sid.StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase)
                || sid.StartsWith("S-1-12-1-", StringComparison.OrdinalIgnoreCase);
        }

        private static HashSet<string> GetLoadedHiveNames()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var hku = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64))
                {
                    foreach (var n in hku.GetSubKeyNames())
                    {
                        // "<SID>_Classes" は本体ではないので除く
                        if (n.EndsWith("_Classes", StringComparison.OrdinalIgnoreCase)) continue;
                        set.Add(n);
                    }
                }
            }
            catch { /* 列挙できなければ「未ロード」として扱う */ }
            return set;
        }

        /// <summary>
        /// 対象ユーザーのレジストリルートを開き、body に渡す。
        /// 未ロードのプロファイルは RegLoadKey で一時マウントし、必ず RegUnLoadKey で解放する。
        /// </summary>
        public static void Access(UserTarget target, bool writable, Action<RegistryKey> body)
        {
            using (var hku = RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Registry64))
            {
                if (!target.NeedsLoad)
                {
                    using (var k = hku.OpenSubKey(target.LoadedSubKey, writable))
                    {
                        if (k == null)
                            throw new InvalidOperationException(
                                "HKEY_USERS\\" + target.LoadedSubKey + " を開けませんでした。");
                        body(k);
                    }
                    return;
                }

                string tempName = "EudcInstall_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                int rc = Native.RegLoadKey(Native.HKEY_USERS, tempName, target.HiveFile);
                if (rc != 0)
                    throw new Win32Exception(rc,
                        string.Format("ハイブの読み込みに失敗しました ({0}): {1}",
                            target.HiveFile, new Win32Exception(rc).Message));

                try
                {
                    using (var k = hku.OpenSubKey(tempName, writable))
                    {
                        if (k == null)
                            throw new InvalidOperationException(
                                "読み込んだハイブを開けませんでした: " + target.HiveFile);
                        body(k);
                    }
                }
                finally
                {
                    UnloadWithRetry(tempName);
                }
            }
        }

        /// <summary>
        /// RegUnLoadKey はハイブ内のキーハンドルが 1 つでも残っていると失敗するため、
        /// GC を挟みつつ数回リトライする。
        /// </summary>
        private static void UnloadWithRetry(string tempName)
        {
            int rc = 0;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                rc = Native.RegUnLoadKey(Native.HKEY_USERS, tempName);
                if (rc == 0) return;
                Thread.Sleep(200);
            }
            throw new Win32Exception(rc,
                string.Format("ハイブ HKU\\{0} を解放できませんでした: {1}",
                    tempName, new Win32Exception(rc).Message));
        }
    }
}
