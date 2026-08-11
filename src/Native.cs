using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace EudcInstall
{
    /// <summary>
    /// Win32 API の P/Invoke 定義とその薄いラッパー。
    /// </summary>
    internal static class Native
    {
        // ------------------------------------------------------------------
        // gdi32 : EUDC（外字）フォントのセッションへの接続 / 切り離し
        // ------------------------------------------------------------------

        [DllImport("gdi32.dll", EntryPoint = "EnableEUDC", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnableEUDCNative([MarshalAs(UnmanagedType.Bool)] bool fEnableEUDC);

        /// <summary>
        /// 現在のセッションの外字フォントをロード(true)／アンロード(false)する。
        /// コピー前に false、レジストリ設定後に true を呼ぶことで、
        /// %WINDIR%\Fonts\EUDC.TTE のロックを外しつつ再起動なしで反映できる。
        /// </summary>
        public static bool EnableEudc(bool enable, out string error)
        {
            error = null;
            try
            {
                if (EnableEUDCNative(enable)) return true;
                int err = Marshal.GetLastWin32Error();
                // 外字が元々読み込まれていない状態での EnableEUDC(false) は
                // 失敗を返すことがあるが、実害はない。
                error = err == 0 ? "EnableEUDC が false を返しました。" : new Win32Exception(err).Message;
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                error = "gdi32.dll に EnableEUDC がエクスポートされていません。";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------
        // advapi32 : レジストリハイブの読み込み / 解放
        // ------------------------------------------------------------------

        public static readonly IntPtr HKEY_USERS = new IntPtr(unchecked((int)0x80000003));

        [DllImport("advapi32.dll", EntryPoint = "RegLoadKeyW", CharSet = CharSet.Unicode)]
        public static extern int RegLoadKey(IntPtr hKey, string lpSubKey, string lpFile);

        [DllImport("advapi32.dll", EntryPoint = "RegUnLoadKeyW", CharSet = CharSet.Unicode)]
        public static extern int RegUnLoadKey(IntPtr hKey, string lpSubKey);

        // ------------------------------------------------------------------
        // advapi32 : 特権の有効化（RegLoadKey には SeRestore/SeBackup が必須）
        // ------------------------------------------------------------------

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const uint SE_PRIVILEGE_ENABLED = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privilege0;
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("advapi32.dll", EntryPoint = "LookupPrivilegeValueW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out LUID lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle,
            [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
            ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>指定した特権を現在のプロセストークンで有効化する。</summary>
        public static bool EnablePrivilege(string privilegeName, out string error)
        {
            error = null;
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out token))
                {
                    error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }

                LUID luid;
                if (!LookupPrivilegeValue(null, privilegeName, out luid))
                {
                    error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }

                var tp = new TOKEN_PRIVILEGES
                {
                    PrivilegeCount = 1,
                    Privilege0 = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SE_PRIVILEGE_ENABLED }
                };

                if (!AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero))
                {
                    error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }

                // AdjustTokenPrivileges は一部だけ成功した場合でも TRUE を返す
                int last = Marshal.GetLastWin32Error();
                if (last == 1300 /* ERROR_NOT_ALL_ASSIGNED */)
                {
                    error = "この特権はトークンに割り当てられていません（管理者として実行していない可能性があります）。";
                    return false;
                }
                return true;
            }
            finally
            {
                if (token != IntPtr.Zero) CloseHandle(token);
            }
        }

        // ------------------------------------------------------------------
        // kernel32 : 再起動時までコピーを遅延させるフォールバック
        // ------------------------------------------------------------------

        public const uint MOVEFILE_REPLACE_EXISTING = 0x1;
        public const uint MOVEFILE_COPY_ALLOWED = 0x2;
        public const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveFileEx(string lpExistingFileName, string lpNewFileName, uint dwFlags);

        // ------------------------------------------------------------------
        // user32 : フォント変更の通知
        // ------------------------------------------------------------------

        private static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);
        private const uint WM_FONTCHANGE = 0x001D;
        private const uint SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
            uint flags, uint timeout, out IntPtr result);

        /// <summary>起動中のアプリケーションにフォント一覧の変更を通知する。</summary>
        public static void BroadcastFontChange()
        {
            IntPtr dummy;
            SendMessageTimeout(HWND_BROADCAST, WM_FONTCHANGE, IntPtr.Zero, IntPtr.Zero,
                SMTO_ABORTIFHUNG, 3000, out dummy);
        }
    }
}
