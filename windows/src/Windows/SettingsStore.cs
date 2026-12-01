using System;
using System.IO;
using System.Text;
using Microsoft.Win32;
using OllyCore;

namespace OllyWin
{
    /// <summary>Loads/saves settings in %APPDATA%\Olly\settings.json and manages "open at login".</summary>
    internal static class SettingsStore
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Olly");
        private static readonly string FilePath = Path.Combine(Folder, "settings.json");

        public static OllySettings Load()
        {
            try
            {
                if (File.Exists(FilePath)) return OllySettings.FromJson(File.ReadAllText(FilePath, Encoding.UTF8));
            }
            catch (Exception e)
            {
                Log.Write("Couldn't read settings: " + e.Message);
            }
            return new OllySettings();
        }

        /// <summary>Writes atomically (temp file, then swap) so a crash can't corrupt the file.</summary>
        public static void Save(OllySettings s)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, s.ToJson(), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
                else File.Move(tmp, FilePath);
            }
            catch (Exception e)
            {
                Log.Write("Couldn't save settings: " + e.Message);
            }
        }

        // ---------- Open at login (per-user Run key, no admin needed) ----------

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "Olly";

        public static bool LaunchAtLogin
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                        return k?.GetValue(RunValue) is string;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (k == null) return;
                        if (value) k.SetValue(RunValue, "\"" + System.Windows.Forms.Application.ExecutablePath + "\"");
                        else if (k.GetValue(RunValue) != null) k.DeleteValue(RunValue, false);
                    }
                }
                catch (Exception e)
                {
                    Log.Write("Couldn't change launch at login: " + e.Message);
                }
            }
        }
    }

    /// <summary>Small rolling log in %APPDATA%\Olly\olly.log for troubleshooting.</summary>
    internal static class Log
    {
        private static readonly object Gate = new object();

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(SettingsStore.Folder);
                    string path = Path.Combine(SettingsStore.Folder, "olly.log");
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > 512 * 1024) File.Delete(path);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine);
                }
            }
            catch { /* logging must never crash Olly */ }
        }
    }
}
