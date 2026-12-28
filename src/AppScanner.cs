using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RecKoning
{
    /// <summary>One line of the list: a process together with its children, or the whole PC.</summary>
    sealed class AppEntry
    {
        public int ProcessId;
        public string Name;
        public string Detail;
        public ImageSource Icon;
        public bool UsesAudio;
        public volatile float Level;

        public bool WholePc { get { return ProcessId == Track.Everything; } }
    }

    /// <summary>Where the window gets its list from. The demo has made-up applications.</summary>
    interface IAppSource : IDisposable
    {
        /// <summary>The latest list, the whole PC first. A new array appears only when something in it changed.</summary>
        AppEntry[] Apps { get; }
        /// <summary>Set while the window is minimized, so the program uses no processor time.</summary>
        bool Paused { set; }
        void Start();
    }

    /// <summary>
    /// Keeps a list of the applications that play sound or have a window, and how loud each one is.
    /// All the work happens on its own thread; the window only reads the latest result.
    /// </summary>
    sealed class AppScanner : IAppSource
    {
        const int RescanEvery = 2000, MeterEvery = 60;

        // Their process trees hold unrelated programs, or they only host windows of others.
        static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer.exe", "ApplicationFrameHost.exe", "TextInputHost.exe", "ShellExperienceHost.exe",
            "StartMenuExperienceHost.exe", "SearchApp.exe", "SearchHost.exe", "LockApp.exe", "svchost.exe", "audiodg.exe"
        };

        sealed class Meter
        {
            public AppEntry App;
            public IAudioMeterInformation Source;
        }

        sealed class FileDetails
        {
            public string Name;
            public ImageSource Icon;
        }

        readonly Dictionary<string, FileDetails> files = new Dictionary<string, FileDetails>(StringComparer.OrdinalIgnoreCase);
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        static readonly int ownProcessId = Process.GetCurrentProcess().Id;
        Dictionary<int, AppEntry> known = new Dictionary<int, AppEntry>();
        List<Meter> meters = new List<Meter>();
        readonly AppEntry wholePc = new AppEntry { ProcessId = Track.Everything, Name = L.T("The whole PC|Όλο το PC"), Icon = Paint.Glyph("\uE977"), UsesAudio = true };
        volatile AppEntry[] apps = new AppEntry[0];
        volatile bool paused;

        public AppEntry[] Apps { get { return apps; } }

        public bool Paused { set { paused = value; } }

        public void Start()
        {
            Thread thread = new Thread(Run);
            thread.SetApartmentState(ApartmentState.MTA);
            thread.IsBackground = true;
            thread.Name = "Scanner";
            thread.Start();
        }

        public void Dispose()
        {
            stop.Set();
        }

        void Run()
        {
            Stopwatch sinceScan = null;
            do
            {
                if (paused) continue;
                if (sinceScan == null || sinceScan.ElapsedMilliseconds > RescanEvery)
                {
                    try { Scan(); }
                    catch (Exception ex) { Debug.WriteLine(ex); }   // a device or program vanished mid-scan; the next scan is in 2 s
                    sinceScan = Stopwatch.StartNew();
                }
                ReadMeters();
            }
            while (!stop.WaitOne(MeterEvery));
        }

        void ReadMeters()
        {
            float loudest = 0;
            foreach (AppEntry app in apps)
            {
                if (app.WholePc) continue;
                float level = 0;
                foreach (Meter meter in meters)
                {
                    float value;
                    if (meter.App == app && meter.Source.GetPeakValue(out value) >= 0 && value > level) level = value;
                }
                app.Level = level;
                loudest = Math.Max(loudest, level);
            }
            wholePc.Level = loudest;
        }

        // ----------------------------------------------------------------- scan

        void Scan()
        {
            Dictionary<int, Native.ProcessEntry> processes = Native.ListProcesses();
            Dictionary<int, AppEntry> found = new Dictionary<int, AppEntry>();
            List<Meter> newMeters = new List<Meter>();
            Dictionary<int, string> titles = WindowTitles();

            foreach (KeyValuePair<int, IAudioMeterInformation> session in AudioSessions())
            {
                AppEntry app = Find(session.Key, processes, titles, found);
                if (app == null)
                {
                    Marshal.ReleaseComObject(session.Value);
                    continue;
                }
                app.UsesAudio = true;
                newMeters.Add(new Meter { App = app, Source = session.Value });
            }

            Dictionary<int, string> details = new Dictionary<int, string>();
            foreach (KeyValuePair<int, string> window in titles)
            {
                AppEntry app = Find(window.Key, processes, titles, found);
                if (app != null && !details.ContainsKey(app.ProcessId)) details[app.ProcessId] = window.Value;
            }

            bool changed = found.Count != known.Count;
            foreach (AppEntry app in found.Values)
            {
                string detail;
                details.TryGetValue(app.ProcessId, out detail);
                if (detail == app.Name) detail = null;
                AppEntry before;
                if (!known.TryGetValue(app.ProcessId, out before) || before != app || app.Detail != detail) changed = true;
                app.Detail = detail;
            }

            List<Meter> oldMeters = meters;
            meters = newMeters;
            foreach (Meter meter in oldMeters) Marshal.ReleaseComObject(meter.Source);

            AppEntry[] sorted = new[] { wholePc }.Concat(found.Values
                .OrderByDescending(a => a.UsesAudio)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(a => a.ProcessId)).ToArray();
            known = found;
            if (changed || !sorted.SequenceEqual(apps)) apps = sorted;
        }

        // Returns the application a process belongs to, or null when it is not one to offer.
        AppEntry Find(int processId, Dictionary<int, Native.ProcessEntry> processes, Dictionary<int, string> titles, Dictionary<int, AppEntry> found)
        {
            int root = RootOf(processId, processes, titles);
            Native.ProcessEntry process;
            if (root == ownProcessId || !processes.TryGetValue(root, out process) || Ignored.Contains(process.FileName)) return null;

            AppEntry app;
            if (found.TryGetValue(root, out app)) return app;

            string path = Native.ProcessPath(root);
            FileDetails file = DetailsOf(path ?? process.FileName, path != null);
            if (!known.TryGetValue(root, out app) || app.Name != file.Name)
                app = new AppEntry { ProcessId = root, Name = file.Name, Icon = file.Icon };
            found[root] = app;
            return app;
        }

        // Browsers, Discord, games and the like play sound from a helper process.
        // Recording the topmost process covers all of its helpers.
        static int RootOf(int processId, Dictionary<int, Native.ProcessEntry> processes, Dictionary<int, string> titles)
        {
            Native.ProcessEntry current;
            if (!processes.TryGetValue(processId, out current)) return processId;

            for (int steps = 0; steps < 20; steps++)
            {
                Native.ProcessEntry parent;
                if (current.ParentId == 0 || !processes.TryGetValue(current.ParentId, out parent)) break;
                if (!IsHelper(current, parent, titles.ContainsKey(current.Id))) break;
                // Windows reuses process numbers, so a "parent" that started later is a stranger.
                if (Native.StartTime(parent.Id) > Native.StartTime(current.Id)) break;
                current = parent;
            }
            return current.Id;
        }

        static bool IsHelper(Native.ProcessEntry child, Native.ProcessEntry parent, bool childHasWindow)
        {
            if (Ignored.Contains(parent.FileName)) return false;
            if (string.Equals(parent.FileName, child.FileName, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(child.FileName, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)) return true;
            if (childHasWindow) return false;

            // A windowless program installed inside its parent's folder. Steam keeps games there too; those stand alone.
            string childPath = Native.ProcessPath(child.Id), parentPath = Native.ProcessPath(parent.Id);
            if (childPath == null || parentPath == null) return false;
            string folder = Path.GetDirectoryName(parentPath) + "\\";
            return childPath.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                && childPath.IndexOf("\\steamapps\\", folder.Length - 1, StringComparison.OrdinalIgnoreCase) < 0;
        }

        FileDetails DetailsOf(string path, bool readable)
        {
            FileDetails details;
            if (files.TryGetValue(path, out details)) return details;

            details = new FileDetails();
            details.Name = Path.GetFileNameWithoutExtension(path);
            if (readable)
            {
                try
                {
                    string description = FileVersionInfo.GetVersionInfo(path).FileDescription;
                    if (!string.IsNullOrWhiteSpace(description)) details.Name = description.Trim();
                }
                catch (IOException) { }
                try
                {
                    using (System.Drawing.Icon icon = System.Drawing.Icon.ExtractAssociatedIcon(path))
                        details.Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    details.Icon.Freeze();                  // so that the thread of the window may use it
                }
                catch (Exception) { }
            }
            if (details.Icon == null) details.Icon = Paint.Glyph("\uE74C");
            files[path] = details;
            return details;
        }

        // -------------------------------------------------------- audio sessions

        /// <summary>The processes that have opened a playback stream themselves.</summary>
        public static HashSet<int> ProcessesWithSound()
        {
            HashSet<int> result = new HashSet<int>();
            foreach (KeyValuePair<int, IAudioMeterInformation> session in AudioSessions())
            {
                result.Add(session.Key);
                Marshal.ReleaseComObject(session.Value);
            }
            return result;
        }

        static List<KeyValuePair<int, IAudioMeterInformation>> AudioSessions()
        {
            List<KeyValuePair<int, IAudioMeterInformation>> result = new List<KeyValuePair<int, IAudioMeterInformation>>();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            IMMDeviceCollection devices;
            uint deviceCount;
            if (enumerator.EnumAudioEndpoints(0, 1, out devices) < 0) return result;    // playback devices in use
            devices.GetCount(out deviceCount);

            Guid managerId = typeof(IAudioSessionManager2).GUID;
            for (uint d = 0; d < deviceCount; d++)
            {
                IMMDevice device;
                object activated;
                IAudioSessionEnumerator sessions;
                int count;
                if (devices.Item(d, out device) < 0) continue;
                if (device.Activate(ref managerId, 23, IntPtr.Zero, out activated) < 0) continue;
                if (((IAudioSessionManager2)activated).GetSessionEnumerator(out sessions) < 0) continue;
                if (sessions.GetCount(out count) < 0) continue;

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 session;
                    uint processId;
                    int state;
                    if (sessions.GetSession(i, out session) < 0) continue;
                    bool wanted = session.IsSystemSoundsSession() != 0
                        && session.GetState(out state) >= 0 && state != 2       // 2 = expired
                        && session.GetProcessId(out processId) >= 0 && processId != 0;
                    if (!wanted) { Marshal.ReleaseComObject(session); continue; }
                    session.GetProcessId(out processId);
                    result.Add(new KeyValuePair<int, IAudioMeterInformation>((int)processId, (IAudioMeterInformation)session));
                }
                Marshal.ReleaseComObject(sessions);
                Marshal.ReleaseComObject(activated);
                Marshal.ReleaseComObject(device);
            }
            Marshal.ReleaseComObject(devices);
            Marshal.ReleaseComObject(enumerator);
            return result;
        }

        // --------------------------------------------------------------- windows

        /// <summary>The processes that own a normal window, with its title.</summary>
        public static Dictionary<int, string> WindowTitles()
        {
            Dictionary<int, string> titles = new Dictionary<int, string>();
            Native.EnumWindows(delegate(IntPtr window, IntPtr unused)
            {
                if (!Native.IsWindowVisible(window) || Native.GetWindow(window, 4) != IntPtr.Zero) return true;     // 4 = owner
                int processId = Native.WindowProcess(window);
                if (processId == ownProcessId) return true;         // asking our own window for its title would wait for its thread
                if ((Native.GetWindowLong(window, -20) & 0x80) != 0) return true;                                   // tool window
                int cloaked;
                if (Native.DwmGetWindowAttribute(window, 14, out cloaked, 4) >= 0 && cloaked != 0) return true;     // hidden store app

                StringBuilder text = new StringBuilder(256);
                if (Native.GetWindowText(window, text, text.Capacity) == 0) return true;

                StringBuilder className = new StringBuilder(64);
                Native.GetClassName(window, className, className.Capacity);
                if (className.ToString() == "ApplicationFrameWindow")
                {
                    IntPtr content = Native.FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                    if (content != IntPtr.Zero) processId = Native.WindowProcess(content);
                }
                if (!titles.ContainsKey(processId)) titles[processId] = text.ToString();
                return true;
            }, IntPtr.Zero);
            return titles;
        }
    }
}
