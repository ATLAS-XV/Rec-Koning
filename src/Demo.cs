// Made-up applications, for pictures and for looking around. Records nothing.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace RecKoning
{
    sealed class DemoApps : IAppSource
    {
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly AppEntry[] apps;
        Timer timer;

        public DemoApps()
        {
            apps = new[]
            {
                New(0, "The whole PC|Όλο το PC", null, "\uE977", true),
                New(1, "Music|Μουσική", null, "\uE8D6", true),
                New(2, "Racing game|Αγώνας ταχύτητας", "Lap 3 of 5|Γύρος 3 από 5", "\uE7FC", true),
                New(3, "Voice chat|Φωνητική κλήση", "Friends|Φίλοι", "\uE8BD", true),
                New(4, "Web browser|Browser", "A video about boats|Βίντεο με καράβια", "\uE774", true),
                New(5, "Photo editor|Φωτογραφίες", "Summer.jpg", "\uE790", false),
                New(6, "Notes|Σημειώσεις", "Shopping|Ψώνια", "\uE70B", false),
            };
        }

        static AppEntry New(int id, string name, string detail, string glyph, bool audio)
        {
            return new AppEntry { ProcessId = id, Name = L.T(name), Detail = detail == null ? null : L.T(detail), Icon = Paint.Glyph(glyph), UsesAudio = audio };
        }

        public AppEntry[] Apps { get { return apps; } }
        public bool Paused { set { } }
        public void Start() { timer = new Timer(delegate { Move(); }, null, 0, 50); }
        public void Dispose() { if (timer != null) timer.Dispose(); }

        void Move()
        {
            double t = time.Elapsed.TotalSeconds;
            apps[1].Level = (float)(0.015 + 0.55 * Math.Pow(Math.Abs(Math.Sin(t * 2.1)), 8) + 0.16 * Math.Pow(Math.Abs(Math.Sin(t * 5.3 + 1)), 5) + 0.05 * Math.Abs(Math.Sin(t * 11.7)));
            apps[2].Level = (float)(0.03 + 0.20 * Math.Abs(Math.Sin(t * 0.9) * Math.Sin(t * 13)) * Math.Abs(Math.Sin(t * 0.31)));
            apps[3].Level = Math.Sin(t * 0.8) > -0.2 ? (float)(0.22 * Math.Abs(Math.Sin(t * 5.3) * Math.Sin(t * 1.7))) : 0;
            apps[0].Level = apps.Skip(1).Max(a => a.Level);
        }
    }

    sealed class DemoRecorder : Recorder
    {
        readonly Stopwatch time = new Stopwatch();
        readonly AppEntry[] apps;
        readonly TimeSpan head;
        Timer timer;

        /// <param name="head">How long it pretends to run already.</param>
        public DemoRecorder(IEnumerable<Track> tracks, AppEntry[] apps, TimeSpan head) : base(tracks)
        {
            this.apps = apps;
            this.head = head;
        }

        public override TimeSpan Elapsed { get { return head + time.Elapsed; } }

        public override void Start()
        {
            time.Start();
            timer = new Timer(delegate
            {
                foreach (Track track in Tracks) track.NotePeak((int)(32767 * apps.Where(a => track.Roots.Contains(a.ProcessId)).Max(a => a.Level)));
            }, null, 0, 50);
        }

        public override void Stop()
        {
            time.Stop();
            timer.Dispose();
            ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (Track track in Tracks)
                {
                    track.Length = Elapsed;
                    RaiseTrackEnded(track);
                }
                RaiseEnded();
            });
        }

        public override bool WaitUntilFinished(int milliseconds) { return true; }
    }
}
