using System;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Text;

namespace EudcInstall
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var opt = Options.Parse(args);

            if (opt.ParseError != null)
            {
                Console.Error.WriteLine("エラー: " + opt.ParseError);
                Console.Error.WriteLine("`EudcInstall help` でヘルプを表示します。");
                return Pause(opt, ExitCodes.ArgumentError);
            }

            if (opt.Command == Command.Help)
            {
                Console.WriteLine(Options.HelpText);
                return Pause(opt, ExitCodes.Success);
            }

            bool needsAdmin = opt.Command == Command.Install || opt.Command == Command.Uninstall;
            if (needsAdmin && !opt.WhatIf && !IsAdministrator())
            {
                if (opt.NoElevate)
                {
                    Console.Error.WriteLine("エラー: このコマンドには管理者権限が必要です。");
                    Console.Error.WriteLine("管理者として実行するか、--no-elevate を外して自動昇格させてください。");
                    return Pause(opt, ExitCodes.AccessDenied);
                }
                return Elevate(args);
            }

            using (var log = new Logger(opt.LogPath))
            {
                if (!string.IsNullOrEmpty(log.LogPath))
                    Console.WriteLine("ログ: " + log.LogPath);

                int code;
                try
                {
                    var installer = new EudcInstaller(opt, log);
                    switch (opt.Command)
                    {
                        case Command.Install: code = installer.Install(); break;
                        case Command.Uninstall: code = installer.Uninstall(); break;
                        case Command.Status: code = installer.Status(); break;
                        default:
                            Console.WriteLine(Options.HelpText);
                            code = ExitCodes.Success;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    log.Error("予期しないエラー: {0}", ex);
                    code = ExitCodes.Failed;
                }

                return Pause(opt, code);
            }
        }

        public static bool IsAdministrator()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                {
                    var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                    return new WindowsPrincipal(id).IsInRole(admins);
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>UAC で自分自身を昇格して再実行する。</summary>
        private static int Elevate(string[] args)
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            string arguments = BuildArguments(args.Concat(new[] { "--pause" }));

            Console.WriteLine("管理者権限が必要なため、昇格して実行し直します...");

            var psi = new ProcessStartInfo(exe, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = Environment.CurrentDirectory
            };

            try
            {
                var p = Process.Start(psi);
                if (p == null)
                {
                    Console.Error.WriteLine("エラー: 昇格したプロセスを起動できませんでした。");
                    return ExitCodes.AccessDenied;
                }
                p.WaitForExit();
                return p.ExitCode;
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // 1223 = ERROR_CANCELLED（UAC でキャンセルされた）
                Console.Error.WriteLine(ex.NativeErrorCode == 1223
                    ? "昇格がキャンセルされました。"
                    : "エラー: 昇格に失敗しました: " + ex.Message);
                return ExitCodes.AccessDenied;
            }
        }

        private static string BuildArguments(System.Collections.Generic.IEnumerable<string> args)
        {
            var sb = new StringBuilder();
            foreach (var a in args)
            {
                if (sb.Length > 0) sb.Append(' ');
                AppendQuoted(sb, a);
            }
            return sb.ToString();
        }

        /// <summary>CommandLineToArgvW の規則に沿って引数を引用符で囲む。</summary>
        private static void AppendQuoted(StringBuilder sb, string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0)
            {
                sb.Append(arg);
                return;
            }

            sb.Append('"');
            int i = 0;
            while (i < arg.Length)
            {
                int backslashes = 0;
                while (i < arg.Length && arg[i] == '\\') { backslashes++; i++; }

                if (i == arg.Length)
                {
                    // 閉じ引用符の直前の \ は 2 倍にする
                    sb.Append('\\', backslashes * 2);
                    break;
                }
                if (arg[i] == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1).Append('"');
                }
                else
                {
                    sb.Append('\\', backslashes).Append(arg[i]);
                }
                i++;
            }
            sb.Append('"');
        }

        private static int Pause(Options opt, int code)
        {
            if (opt != null && opt.Pause && !Console.IsInputRedirected)
            {
                Console.WriteLine();
                Console.Write("続けるには何かキーを押してください . . . ");
                try { Console.ReadKey(true); } catch { }
                Console.WriteLine();
            }
            return code;
        }
    }
}
