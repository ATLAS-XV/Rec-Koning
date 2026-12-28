// The window: what is on it, and what happens when something is chosen.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RecKoning
{
    /// <summary>One line of the list.</summary>
    sealed class Row : INotifyPropertyChanged
    {
        public AppEntry App;
        string status = "";
        Brush mark = Paint.Calm;
        double level, fade = 1;
        bool chosen;

        public event PropertyChangedEventHandler PropertyChanged;
        void Set<T>(ref T field, T value, string name)
        {
            if (Equals(field, value)) return;
            field = value;
            if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(name));
        }

        public string Name { get { return App.Name; } }
        public ImageSource Icon { get { return App.Icon; } }
        public string Status { get { return status; } set { Set(ref status, value, "Status"); } }
        public Brush Mark { get { return mark; } set { Set(ref mark, value, "Mark"); } }
        public double Level { get { return level; } set { Set(ref level, value, "Level"); } }
        public double Fade { get { return fade; } set { Set(ref fade, value, "Fade"); } }
        public bool Chosen { get { return chosen; } set { Set(ref chosen, value, "Chosen"); } }
    }

    /// <summary>One finished file, in the list on the left.</summary>
    sealed class SavedFile
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string Length { get; set; }
    }

    sealed class Shell
    {
        const float Audible = 0.003f;
        const int MostSaved = 4;

        public Window W { get; private set; }

        readonly Settings settings;
        readonly bool demo;
        readonly IAppSource source;
        readonly ObservableCollection<Row> rows = new ObservableCollection<Row>();
        readonly ObservableCollection<SavedFile> saved = new ObservableCollection<SavedFile>();
        readonly Dictionary<Track, DateTime> lastSound = new Dictionary<Track, DateTime>();
        readonly List<Track> ended = new List<Track>();
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render);
        AppEntry[] shownApps;
        Recorder recorder;
        bool stopping;
        double[] held;
        int ticks;

        public Shell(Settings settings, bool demo)
        {
            this.settings = settings;
            this.demo = demo;
            source = demo ? (IAppSource)new DemoApps() : new AppScanner();
            timer.Interval = TimeSpan.FromMilliseconds(50);
            timer.Tick += delegate { Tick(); };
            Build();
            source.Start();
            timer.Start();
        }

        // ---------------------------------------------------------------- window

        T Get<T>(string name) where T : class { return (T)W.FindName(name); }
        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        void Build()
        {
            using (StreamReader r = new StreamReader(Resource("Window.xaml")))
                W = (Window)XamlReader.Parse(r.ReadToEnd().Replace("assembly=Rec-Koning", "assembly=" + Assembly.GetExecutingAssembly().GetName().Name));
            using (Stream s = Resource("app.ico"))
            {
                BitmapDecoder icon = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                W.Icon = icon.Frames.OrderBy(f => Math.Abs(f.PixelWidth - 32)).First();
                Get<Image>("Logo").Source = icon.Frames.OrderByDescending(f => f.PixelWidth).First();
            }
            W.SourceInitialized += delegate { int on = 1; Native.DwmSetWindowAttribute(new WindowInteropHelper(W).Handle, 20, ref on, 4); };     // a dark frame

            Get<TextBlock>("Caption").Text = L.T("by ATLAS-XV, beta|από ATLAS-XV, beta");
            Get<ListBox>("Apps").ItemsSource = rows;
            Get<ItemsControl>("Saved").ItemsSource = saved;
            Get<ItemsControl>("Saved").AddHandler(Button.ClickEvent, new RoutedEventHandler((s, e) => ShowFile((string)((Button)e.OriginalSource).Tag)));
            Get<Tape>("Tape").Empty = L.T("What you choose shows its sound here.|Ό,τι διαλέξεις δείχνει εδώ τον ήχο του.");

            Click("Min", delegate { W.WindowState = WindowState.Minimized; });
            Click("Max", delegate { W.WindowState = W.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; });
            Click("Quit", delegate { W.Close(); });
            Click("Go", delegate { if (recorder == null) Start(); else Stop(); });
            Click("Change", delegate { ChangeFolder(); });
            Click("Open", delegate { OpenFolder(); });
            Click("Lang", delegate { ChangeLanguage(); });
            Get<Button>("Lang").Content = L.Greek ? "English" : "Ελληνικά";

            CheckBox joined = Get<CheckBox>("Joined");
            joined.IsChecked = settings.Joined;
            joined.Click += delegate { settings.Joined = joined.IsChecked == true; settings.Save(); Refresh(); };

            W.StateChanged += delegate
            {
                source.Paused = W.WindowState == WindowState.Minimized;
                Get<Button>("Max").Content = W.WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
                // A maximized window without a frame reaches past the edge of the screen by the width of that frame.
                ((FrameworkElement)W.Content).Margin = W.WindowState == WindowState.Maximized ? new Thickness(30, 8, 30, 26) : new Thickness(22, 0, 22, 18);
            };
            W.Closing += delegate
            {
                timer.Stop();
                source.Dispose();
                if (recorder == null) return;
                recorder.Stop();                            // finish the files instead of asking
                recorder.WaitUntilFinished(10000);
            };
            Refresh();
        }

        void Click(string name, Action act) { Get<Button>(name).Click += delegate { act(); }; }

        void ChangeLanguage()
        {
            settings.Lang = L.Greek ? "en" : "el";
            settings.Save();
            Process.Start(Assembly.GetExecutingAssembly().Location, demo ? "--demo" : "");
            W.Close();
        }

        // --------------------------------------------------------------- updates

        void Tick()
        {
            AppEntry[] apps = source.Apps;
            if (apps != shownApps) ShowApps(apps);
            if (++ticks % 20 == 0) Refresh();
            if (W.WindowState == WindowState.Minimized) { if (recorder != null) TakePeaks(); return; }

            foreach (Row row in rows)
            {
                float level = row.App.Level;
                row.Level = Math.Max(Paint.Loudness(level), row.Level - 0.05);
                bool recorded = recorder != null && row.Chosen;
                row.Mark = recorded ? Paint.Rec : level > Audible ? Paint.Playing : row.Level > 0 ? row.Mark : Paint.Calm;
            }

            // The tape gets one bar for every two looks: the louder of the two.
            double[] levels = (recorder != null ? TakePeaks() : Chosen.Select(r => (double)r.App.Level)).Select(Paint.Loudness).ToArray();
            if (held != null && held.Length == levels.Length)
            {
                Get<Tape>("Tape").Push(levels.Zip(held, Math.Max).ToArray(), recorder != null);
                held = null;
            }
            else held = levels;
            if (recorder != null) ShowClock(recorder.Elapsed);
        }

        double[] TakePeaks()
        {
            DateTime now = DateTime.UtcNow;
            return recorder.Tracks.Select(delegate(Track t)
            {
                float peak = t.TakePeak();
                if (peak > 0) lastSound[t] = now;
                return (double)peak;
            }).ToArray();
        }

        void ShowApps(AppEntry[] apps)
        {
            shownApps = apps;
            // An application that was restarted has a new process, but stays chosen.
            HashSet<string> lost = new HashSet<string>(rows.Where(r => r.Chosen && apps.All(a => a.ProcessId != r.App.ProcessId)).Select(r => r.Name));

            for (int i = rows.Count - 1; i >= 0; i--) if (!apps.Contains(rows[i].App)) rows.RemoveAt(i);
            for (int i = 0; i < apps.Length; i++)
            {
                int at = -1;
                for (int n = i; n < rows.Count; n++) if (rows[n].App == apps[i]) { at = n; break; }
                if (at < 0)
                {
                    Row row = new Row { App = apps[i], Chosen = recorder == null && lost.Remove(apps[i].Name) };
                    row.PropertyChanged += (s, e) => { if (e.PropertyName == "Chosen") Refresh(); };
                    rows.Insert(i, row);
                }
                else if (at != i) rows.Move(at, i);
            }
            Refresh();
        }

        IEnumerable<Row> Chosen { get { return rows.Where(r => r.Chosen); } }
        int ChosenApps { get { return Chosen.Count(r => !r.App.WholePc); } }
        int ChosenFiles { get { int apps = ChosenApps; return (settings.Joined ? Math.Min(1, apps) : apps) + (Chosen.Count() - apps); } }

        static string Count(int n, string one, string many) { return L.F(n == 1 ? one : many, n); }
        static string Files(int n) { return Count(n, "{0} file|{0} αρχείο", "{0} files|{0} αρχεία"); }

        static string Names(IEnumerable<string> all, int most)
        {
            string[] names = all.Distinct().ToArray();
            string text = string.Join(", ", names.Take(most));
            return names.Length <= most ? text : text + L.F(" and {0} more| και άλλα {0}", names.Length - most);
        }

        // Puts every text and button in the state that fits what is going on.
        void Refresh()
        {
            bool recording = recorder != null;
            foreach (Row row in rows)
            {
                row.Fade = recording && !row.Chosen ? 0.4 : 1;
                row.Status = recording && row.Chosen ? L.T("Being recorded|Γράφεται")
                    : row.App.WholePc ? L.T("Everything you hear, from every program|Ό,τι ακούγεται, από κάθε πρόγραμμα")
                    : !string.IsNullOrEmpty(row.App.Detail) ? row.App.Detail
                    : row.App.Level > Audible ? L.T("Playing sound|Παίζει ήχο") : L.T("Quiet|Ησυχία");
            }

            Get<ListBox>("Apps").IsEnabled = !recording;
            Get<CheckBox>("Joined").IsEnabled = !recording && ChosenApps > 1;
            Get<Button>("Change").Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
            Get<Button>("Lang").IsEnabled = !recording;
            TextBlock folder = Get<TextBlock>("Folder");
            folder.Text = Path.Combine(Path.GetFileName(Path.GetDirectoryName(settings.Folder) ?? ""), Path.GetFileName(settings.Folder));
            if (folder.Text == "") folder.Text = settings.Folder;       // the root of a drive
            folder.ToolTip = settings.Folder;

            Get<Tape>("Tape").Show((recording ? recorder.Tracks.Select(t => LaneOf(t.Roots, t.Name)) : Chosen.Select(r => LaneOf(new[] { r.App.ProcessId }, r.Name))).ToArray());

            Button go = Get<Button>("Go");
            go.IsEnabled = recording ? !stopping : Chosen.Any();
            Get<TextBlock>("GoHead").Text = recording ? L.T("STOP|ΣΤΟΠ") : L.T("RECORD|ΓΡΑΨΕ");
            Get<TextBlock>("GoSub").Text = recording ? L.F("and save {0}|και αποθήκευση: {0}", Files(recorder.Tracks.Length))
                : !Chosen.Any() ? L.T("Choose something first|Διάλεξε πρώτα κάτι")
                : ChosenApps == 0 ? L.F("the whole PC, {0}|όλο το PC, {0}", Files(1))
                : L.F(Chosen.Count() > ChosenApps ? "the PC and {0}, {1}|το PC και {0}, {1}" : "{0}, {1}", Count(ChosenApps, "{0} app|{0} εφαρμογή", "{0} apps|{0} εφαρμογές"), Files(ChosenFiles));

            if (recording) ShowRecording();
            else if (ended.Count > 0) ShowEnd();
            else Say(L.T("READY|ΕΤΟΙΜΟ"), Chosen.Any() ? L.F("Will record only: {0}.|Θα γράψει μόνο: {0}.", Names(Chosen.Select(r => r.Name), 4))
                : L.T("Choose one app, several, or the whole PC. Only what you choose gets into the recording.|Διάλεξε μία εφαρμογή, πολλές, ή όλο το PC. Στην εγγραφή μπαίνει μόνο ό,τι διαλέξεις."), Paint.Dim);
        }

        // A lane is told by its processes, so that it keeps its sound when the recording starts.
        static KeyValuePair<string, string> LaneOf(int[] roots, string name) { return new KeyValuePair<string, string>(string.Join(",", roots), name); }

        void Say(string headline, string message, Brush colour)
        {
            Get<TextBlock>("Headline").Text = headline;
            TextBlock text = Get<TextBlock>("Message");
            if (text.Text != message) text.Text = message;
            text.Foreground = colour;
        }

        void ShowClock(TimeSpan time)
        {
            string text = time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
            TextBlock clock = Get<TextBlock>("Clock");
            if (clock.Text == text) return;
            clock.Text = text;
            if (recorder != null) W.Title = "● " + text + "  Rec-Koning";
        }

        // Tells the user while it can still be fixed, not after five minutes of silence.
        void ShowRecording()
        {
            string headline = L.T("RECORDING|ΓΡΑΦΕΙ");
            DateTime now = DateTime.UtcNow;
            Track[] running = recorder.Tracks.Except(ended).ToArray();
            Track[] quiet = running.Where(t => (now - lastSound[t]).TotalSeconds > 3).ToArray();
            string closed = ended.Count == 0 ? "" : L.F(" Closed and saved: {0}.| Έκλεισε και αποθηκεύτηκε: {0}.", Names(ended.Select(t => t.Name), 2));

            if (quiet.Length > 0 && quiet.Length == running.Length)
            {
                int[] mine = running.SelectMany(t => t.Roots).ToArray();
                AppEntry[] playing = source.Apps.Where(a => !a.WholePc && a.Level > Audible).OrderByDescending(a => a.Level).ToArray();
                if (playing.Any(a => mine.Contains(a.ProcessId)))
                    Say(headline, L.F("Careful: {0} plays sound, but it does not reach the file.|Προσοχή: παίζει ήχο, αλλά δεν φτάνει στο αρχείο: {0}.", Names(playing.Where(a => mine.Contains(a.ProcessId)).Select(a => a.Name), 2)), Paint.Warn);
                else
                    Say(headline, L.F("No sound now from: {0}.|Δεν ακούγεται ήχος από: {0}.", Names(quiet.Select(t => t.Name), 3))
                        + (playing.Length == 0 ? "" : L.F(" Playing now: {0}.| Παίζει τώρα: {0}.", Names(playing.Select(a => a.Name), 2))) + closed, Paint.Warn);
                return;
            }

            Track[] never = quiet.Where(t => !t.Heard).ToArray();
            if (never.Length > 0) Say(headline, L.F("Still without any sound: {0}.|Χωρίς καθόλου ήχο ως τώρα: {0}.", Names(never.Select(t => t.Name), 3)) + closed, Paint.Warn);
            else Say(headline, (running.Any(t => t.WholePc) && running.Length == 1 ? L.T("Everything the PC plays.|Ό,τι ακούγεται στο PC.")
                : L.F("Only: {0}. Nothing else gets in.|Μόνο: {0}. Τίποτα άλλο δεν μπαίνει.", Names(running.Select(t => t.Name), 4))) + closed, Paint.Dim);
        }

        void ShowEnd()
        {
            Track[] failed = ended.Where(t => t.Outcome == Outcome.Failed).ToArray(), silent = ended.Where(t => !t.Heard).ToArray();
            string text = L.F("{0} in the folder.|{0} στον φάκελο.", Files(ended.Count));
            if (ended.Any(t => t.Outcome == Outcome.AppClosed)) text += L.F(" Closed by itself: {0}.| Έκλεισε μόνη της: {0}.", Names(ended.Where(t => t.Outcome == Outcome.AppClosed).Select(t => t.Name), 2));
            if (silent.Length > 0) text += L.F(" Careful, no sound at all in: {0}.| Προσοχή, χωρίς καθόλου ήχο: {0}.", Names(silent.Select(t => t.Name), 3));
            if (failed.Length > 0) text = L.F("An error stopped: {0}. {1}|Σταμάτησε από σφάλμα: {0}. {1}", Names(failed.Select(t => t.Name), 2), failed[0].Error.Message);
            Say(failed.Length > 0 ? L.T("NOT ALL WAS SAVED|ΔΕΝ ΣΩΘΗΚΑΝ ΟΛΑ") : L.T("SAVED|ΑΠΟΘΗΚΕΥΤΗΚΕ"), text, silent.Length + failed.Length > 0 ? Paint.Warn : Paint.Dim);
        }

        // ------------------------------------------------------------- recording

        List<Track> NewTracks()
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
            List<Track> tracks = new List<Track>();
            Row[] apps = Chosen.Where(r => !r.App.WholePc).ToArray();

            foreach (Row pc in Chosen.Where(r => r.App.WholePc)) tracks.Add(NewTrack(tracks, pc.Name, stamp, pc.App.ProcessId));
            if (settings.Joined && apps.Length > 1)
            {
                string name = string.Join(" + ", apps.Take(3).Select(r => r.Name)) + (apps.Length > 3 ? " + " + (apps.Length - 3) : "");
                tracks.Add(NewTrack(tracks, name, stamp, apps.Select(r => r.App.ProcessId).ToArray()));
            }
            else foreach (Row app in apps) tracks.Add(NewTrack(tracks, app.Name, stamp, app.App.ProcessId));
            return tracks;
        }

        Track NewTrack(List<Track> others, string name, string stamp, params int[] roots)
        {
            string unique = name;
            for (int i = 2; others.Any(t => t.Name == unique); i++) unique = name + " (" + i + ")";
            string file = Path.GetInvalidFileNameChars().Aggregate(unique, (n, c) => n.Replace(c, ' ')).Trim();
            if (file.Length > 100) file = file.Substring(0, 100).Trim();
            string path = Path.Combine(settings.Folder, file + " " + stamp + ".mp3");
            for (int i = 2; File.Exists(path) || others.Any(t => t.FilePath == path); i++) path = Path.Combine(settings.Folder, file + " " + stamp + " (" + i + ").mp3");
            return new Track(unique, path, roots);
        }

        public void Start(TimeSpan demoHead = default(TimeSpan))
        {
            if (!Chosen.Any()) return;
            Recorder next;
            try
            {
                if (!demo) Directory.CreateDirectory(settings.Folder);
                List<Track> tracks = NewTracks();
                next = demo ? new DemoRecorder(tracks, source.Apps, demoHead) : new Recorder(tracks);
                next.TrackEnded += t => W.Dispatcher.BeginInvoke(new Action(() => OneEnded(t)));
                next.Ended += () => W.Dispatcher.BeginInvoke(new Action(AllEnded));
                next.Start();
            }
            catch (Exception ex)
            {
                string why = ex is COMException && Environment.OSVersion.Version.Build < 19041 ? L.T("It needs Windows 10 version 2004 or newer.|Χρειάζονται Windows 10 έκδοση 2004 ή νεότερα.") : ex.Message;
                MessageBox.Show(W, L.T("The recording did not start.|Δεν ξεκίνησε η εγγραφή.") + "\n\n" + why, "Rec-Koning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            ended.Clear();
            lastSound.Clear();
            foreach (Track track in next.Tracks) lastSound[track] = DateTime.UtcNow;
            recorder = next;
            stopping = false;
            ShowClock(TimeSpan.Zero);
            Refresh();
        }

        void Stop()
        {
            stopping = true;
            Get<Button>("Go").IsEnabled = false;
            recorder.Stop();
        }

        void OneEnded(Track track)
        {
            ended.Add(track);
            if (track.Outcome != Outcome.Failed || File.Exists(track.FilePath))
            {
                saved.Insert(0, new SavedFile { Name = track.Name, Path = track.FilePath, Length = track.Length.ToString(track.Length.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss") });
                while (saved.Count > MostSaved) saved.RemoveAt(MostSaved);
                Get<StackPanel>("SavedBox").Visibility = Visibility.Visible;
            }
            if (recorder != null) Refresh();
        }

        void AllEnded()
        {
            ShowClock(recorder.Elapsed);
            recorder = null;
            W.Title = "Rec-Koning";
            Refresh();
        }

        // ---------------------------------------------------------------- folder

        sealed class Owner : System.Windows.Forms.IWin32Window { public IntPtr Handle { get; set; } }

        void ChangeFolder()
        {
            using (System.Windows.Forms.FolderBrowserDialog dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = L.T("Where should the recordings go?|Πού να αποθηκεύονται οι εγγραφές;");
                if (Directory.Exists(settings.Folder)) dialog.SelectedPath = settings.Folder;
                if (dialog.ShowDialog(new Owner { Handle = new WindowInteropHelper(W).Handle }) != System.Windows.Forms.DialogResult.OK) return;
                settings.Folder = dialog.SelectedPath;
                settings.Save();
                Refresh();
            }
        }

        void OpenFolder()
        {
            Directory.CreateDirectory(settings.Folder);
            Process.Start("explorer.exe", "\"" + settings.Folder + "\"");
        }

        void ShowFile(string path)
        {
            if (File.Exists(path)) Process.Start("explorer.exe", "/select,\"" + path + "\"");
            else OpenFolder();
        }
    }
}
