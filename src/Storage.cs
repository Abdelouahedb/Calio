using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Calio
{
    static class Json
    {
        static JavaScriptSerializer New() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 200 }; }
        public static string Write(object value) { return New().Serialize(value); }
        public static T Read<T>(string text) { return New().Deserialize<T>(text); }
        public static Dictionary<string, object> Read(string text)
        {
            return New().DeserializeObject(text) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }
    }

    static class Files
    {
        public static string Folder = DefaultFolder();

        static string DefaultFolder()
        {
            var portable = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Calio-Data");
            return Directory.Exists(portable) || Directory.Exists(portable.Replace("Calio-Data", "Dayline-Data")) ? portable
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Calio");
        }

        /// <summary>Copies data saved under the app's former name, Dayline. The old folder is left as it is.</summary>
        public static void ImportFormerData()
        {
            var parent = Path.GetDirectoryName(Folder);
            var former = Path.Combine(parent, Path.GetFileName(Folder).Replace("Calio", "Dayline"));
            if (former == Folder || !Directory.Exists(former)) return;
            if (File.Exists(PathOf("settings.json")) || File.Exists(PathOf("accounts.bin"))) return;
            Directory.CreateDirectory(Folder);
            foreach (var file in Directory.GetFiles(former))
                if (!file.EndsWith(".tmp")) File.Copy(file, PathOf(Path.GetFileName(file)), true);
        }

        public static string PathOf(string name) { return Path.Combine(Folder, name); }

        public static void Write(string name, byte[] data)
        {
            Directory.CreateDirectory(Folder);
            var path = PathOf(name);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, data);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }

        /// <summary>Encrypts with DPAPI, so only this Windows account can read the file.</summary>
        public static void WriteSecret(string name, string text)
        {
            Write(name, ProtectedData.Protect(Encoding.UTF8.GetBytes(text), null, DataProtectionScope.CurrentUser));
        }

        public static string ReadSecret(string name)
        {
            try
            {
                var path = PathOf(name);
                return File.Exists(path)
                    ? Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser)) : null;
            }
            catch (CryptographicException) { return null; }
            catch (IOException) { return null; }
        }
    }

    public class Settings
    {
        public string Theme { get; set; }
        public string Accent { get; set; }
        public int Opacity { get; set; }
        public string Backdrop { get; set; }
        public bool Use24Hour { get; set; }
        public bool ShowSeconds { get; set; }
        public int FirstDay { get; set; }
        public int SyncMinutes { get; set; }
        public bool Notifications { get; set; }
        public string Hotkey { get; set; }
        public bool Pinned { get; set; }
        public bool ClockClick { get; set; }
        public bool CalendarCollapsed { get; set; }
        public bool TrayIcon { get; set; }
        public string TrayStyle { get; set; }
        public string LastCalendar { get; set; }
        public List<string> Hidden { get; set; }

        public static Settings Current = new Settings();
        public static bool Volatile;

        public Settings()
        {
            Theme = "System"; Backdrop = "Acrylic"; Opacity = 60; ShowSeconds = true; Use24Hour = true;
            FirstDay = 1; SyncMinutes = 5; Notifications = true; Hotkey = "Win+Alt+C";
            TrayIcon = true; TrayStyle = "Tile";
            Hidden = new List<string>();
        }

        public static void Load(bool regional24)
        {
            Current = new Settings { Use24Hour = regional24 };
            try
            {
                var path = Files.PathOf("settings.json");
                if (File.Exists(path)) Current = Json.Read<Settings>(File.ReadAllText(path)) ?? Current;
            }
            catch (Exception e)
            {
                if (!(e is ArgumentException || e is InvalidOperationException || e is IOException)) throw;
            }
            if (Current.Hidden == null) Current.Hidden = new List<string>();
        }

        public void Save()
        {
            if (Volatile) return;
            try { Files.Write("settings.json", Encoding.UTF8.GetBytes(Json.Write(this))); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static class Startup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static string Command { get { return "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\" --background"; } }

        /// <summary>Moves a startup entry made under the former name to this exe.</summary>
        public static void ImportFormerEntry()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Key, true))
            {
                var former = key == null ? null : key.GetValue("Dayline") as string;
                if (former == null || !former.EndsWith("Dayline.exe\" --background", StringComparison.OrdinalIgnoreCase)) return;
                key.DeleteValue("Dayline", false);
            }
            Enabled = true;
        }

        public static bool Enabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                    return key != null && string.Equals(key.GetValue("Calio") as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (value) key.SetValue("Calio", Command);
                    else key.DeleteValue("Calio", false);
                }
            }
        }
    }
}
