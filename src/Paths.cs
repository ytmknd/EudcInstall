using System;
using System.IO;

namespace EudcInstall
{
    internal static class Paths
    {
        /// <summary>C:\Windows</summary>
        public static string WindowsDir
        {
            get { return Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'); }
        }

        /// <summary>C:\Windows\Fonts</summary>
        public static string FontsDir
        {
            get { return Path.Combine(WindowsDir, "Fonts"); }
        }

        /// <summary>C:\Windows\Fonts\EUDC.TTE</summary>
        public static string TargetTte
        {
            get { return Path.Combine(FontsDir, "EUDC.TTE"); }
        }

        /// <summary>C:\Windows\Fonts\EUDC.EUF</summary>
        public static string TargetEuf
        {
            get { return Path.Combine(FontsDir, "EUDC.EUF"); }
        }

        /// <summary>レジストリに書き込むフォント名（相対名）</summary>
        public const string EudcFileName = "EUDC.TTE";

        /// <summary>C:\ProgramData\EudcInstall</summary>
        public static string DataDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "EudcInstall");
            }
        }

        /// <summary>C:\ProgramData\EudcInstall\Backup</summary>
        public static string BackupRoot
        {
            get { return Path.Combine(DataDir, "Backup"); }
        }
    }
}
