// Starts the program, and keeps what the user chose.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;

namespace RecKoning
{
    /// <summary>Two languages. Every text is written once, as "English|Greek".</summary>
    static class L
    {
        public static bool Greek;
        static readonly CultureInfo El = CultureInfo.GetCultureInfo("el-GR"), En = CultureInfo.InvariantCulture;
        public static CultureInfo Culture { get { return Greek ? El : En; } }

        public static string T(string both)
        {
            int i = both.IndexOf('|');
            return i < 0 ? both : Greek ? both.Substring(i + 1) : both.Substring(0, i);
        }

        public static string F(string both, params object[] a) { return string.Format(Culture, T(both), a); }

        /// <summary>auto follows Windows: its language, or else the region it is set to.</summary>
        public static void Choose(string setting)
        {
            Greek = setting == "el" || (setting != "en" && new[] { CultureInfo.InstalledUICulture, CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture }.Any(c => c.TwoLetterISOLanguageName == "el"));
        }
    }

    /// <summary>A small text file in the user's own application data.</summary>
    sealed class Settings
    {
        readonly string file;
        public string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Rec-Koning");
        public string Lang = "auto";
        public bool Joined;

        public Settings(string home)
        {
            file = Path.Combine(home ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Rec-Koning"), "settings.txt");
            try
            {
                if (!File.Exists(file)) return;
                foreach (string line in File.ReadAllLines(file))
                {
                    int i = line.IndexOf('=');
                    if (i < 0) continue;
                    string key = line.Substring(0, i).Trim(), value = line.Substring(i + 1).Trim();
                    if (key == "folder" && Path.IsPathRooted(value)) Folder = value;
                    else if (key == "lang" && (value == "el" || value == "en")) Lang = value;
                    else if (key == "joined") Joined = value == "1";
                }
            }
            catch (Exception) { }                           // unreadable or damaged: start with the usual ones
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllLines(file, new[] { "folder=" + Folder, "lang=" + Lang, "joined=" + (Joined ? "1" : "0") });
            }
            catch (Exception) { }                           // the choice then lasts until the program closes
        }
    }

    static class Program
    {
        /// <summary>--demo: made-up applications, records nothing. --en, --el: language. --settings folder: keep the settings there.</summary>
        [STAThread]
        static void Main(string[] args)
        {
            int at = Array.IndexOf(args, "--settings");
            Settings settings = new Settings(at >= 0 && at + 1 < args.Length ? args[at + 1] : null);
            L.Choose(args.Contains("--en") ? "en" : args.Contains("--el") ? "el" : settings.Lang);

            Application app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show(e.Exception.Message, "Rec-Koning", MessageBoxButton.OK, MessageBoxImage.Warning);
                e.Handled = true;
            };
            new Shell(settings, args.Contains("--demo")).W.Show();
            app.Run();
        }
    }
}
