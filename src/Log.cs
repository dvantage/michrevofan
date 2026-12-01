using System;
using System.IO;
using System.Text;

namespace MichrevoFan
{
    // Tiny thread-safe file logger with a 1 MB rollover.
    static class Log
    {
        static readonly object Sync = new object();
        static string file;

        // Also print every line to the console (console test build).
        public static bool Echo;

        public static string FilePath { get { return file; } }

        public static void Init(string path)
        {
            file = path;
            try { Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))); }
            catch { }
        }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }
        public static void Error(string message) { Write("ERROR", message); }
        public static void Error(string message, Exception ex) { Write("ERROR", message + ": " + Describe(ex)); }

        public static string Describe(Exception ex)
        {
            if (ex == null) return "";
            var sb = new StringBuilder();
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (sb.Length > 0) sb.Append(" -> ");
                sb.Append(e.GetType().Name).Append(": ").Append(e.Message.Trim());
            }
            return sb.ToString();
        }

        static void Write(string level, string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + level + " " + message;
            lock (Sync)
            {
                if (Echo)
                {
                    try { Console.WriteLine(line); }
                    catch { }
                }
                if (file == null) return;
                try
                {
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > 1024 * 1024)
                    {
                        string old = file + ".1";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(file, old);
                    }
                    File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}
