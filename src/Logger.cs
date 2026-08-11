using System;
using System.IO;
using System.Text;

namespace EudcInstall
{
    internal enum Level
    {
        Info,
        Step,
        Change,
        Skip,
        Warn,
        Error
    }

    /// <summary>コンソールとログファイルへの二重出力。</summary>
    internal sealed class Logger : IDisposable
    {
        private StreamWriter _file;
        public string LogPath { get; private set; }
        public int WarnCount { get; private set; }
        public int ErrorCount { get; private set; }

        public Logger(string logPath)
        {
            if (string.IsNullOrEmpty(logPath)) return;
            try
            {
                var dir = Path.GetDirectoryName(logPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                _file = new StreamWriter(logPath, true, new UTF8Encoding(true)) { AutoFlush = true };
                LogPath = logPath;
                _file.WriteLine("==== EudcInstall {0:yyyy-MM-dd HH:mm:ss} ====", DateTime.Now);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("警告: ログファイルを開けませんでした ({0}): {1}", logPath, ex.Message);
                _file = null;
            }
        }

        public void Write(Level level, string message)
        {
            string tag;
            ConsoleColor? color = null;
            switch (level)
            {
                case Level.Step: tag = "  "; color = ConsoleColor.Cyan; break;
                case Level.Change: tag = "  + "; color = ConsoleColor.Green; break;
                case Level.Skip: tag = "  = "; break;
                case Level.Warn: tag = "  ! "; color = ConsoleColor.Yellow; WarnCount++; break;
                case Level.Error: tag = "  x "; color = ConsoleColor.Red; ErrorCount++; break;
                default: tag = ""; break;
            }

            string line = tag + message;

            if (color.HasValue && !Console.IsOutputRedirected)
            {
                var prev = Console.ForegroundColor;
                Console.ForegroundColor = color.Value;
                Console.WriteLine(line);
                Console.ForegroundColor = prev;
            }
            else
            {
                Console.WriteLine(line);
            }

            if (_file != null)
                _file.WriteLine("[{0:HH:mm:ss}] {1,-6} {2}", DateTime.Now, level.ToString().ToUpperInvariant(), message);
        }

        public void Info(string format, params object[] args) { Write(Level.Info, Fmt(format, args)); }
        public void Step(string format, params object[] args) { Write(Level.Step, Fmt(format, args)); }
        public void Change(string format, params object[] args) { Write(Level.Change, Fmt(format, args)); }
        public void Skip(string format, params object[] args) { Write(Level.Skip, Fmt(format, args)); }
        public void Warn(string format, params object[] args) { Write(Level.Warn, Fmt(format, args)); }
        public void Error(string format, params object[] args) { Write(Level.Error, Fmt(format, args)); }

        public void Section(string title)
        {
            Console.WriteLine();
            Write(Level.Info, "── " + title + " " + new string('─', Math.Max(0, 56 - GetWidth(title))));
        }

        private static int GetWidth(string s)
        {
            int w = 0;
            foreach (char c in s) w += c < 0x80 ? 1 : 2;
            return w;
        }

        private static string Fmt(string format, object[] args)
        {
            return (args == null || args.Length == 0) ? format : string.Format(format, args);
        }

        public void Dispose()
        {
            if (_file != null)
            {
                _file.WriteLine();
                _file.Dispose();
                _file = null;
            }
        }
    }
}
