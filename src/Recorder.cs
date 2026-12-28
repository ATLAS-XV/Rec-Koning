using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace RecKoning
{
    enum Outcome { Saved, AppClosed, Failed }

    /// <summary>One file of a recording: the sound of one application, of several together, or of the whole PC.</summary>
    class Track
    {
        public readonly string Name;
        public readonly string FilePath;
        public readonly int[] Roots;

        readonly BlockingCollection<byte[]> queue = new BlockingCollection<byte[]>();
        readonly ProcessTree tree;
        readonly Stopwatch sinceDevices = new Stopwatch();
        List<string> devices;
        IntPtr[] processes = new IntPtr[0];
        Mp3Writer writer;
        volatile Exception writeError;
        volatile bool heard;
        int peak;

        public Track(string name, string filePath, params int[] roots)
        {
            Name = name;
            FilePath = filePath;
            Roots = roots;
            tree = new ProcessTree(roots);
        }

        /// <summary>In place of a process: everything the PC plays, on every device.</summary>
        public const int Everything = 0;

        public bool WholePc { get { return Roots.Length == 1 && Roots[0] == Everything; } }

        /// <summary>False as long as the file holds nothing but silence.</summary>
        public bool Heard { get { return heard; } }

        /// <summary>Known when the track has ended.</summary>
        public Outcome Outcome { get; private set; }
        public Exception Error { get { return writeError; } }
        public TimeSpan Length { get; internal set; }

        /// <summary>Highest level (0..1) since the last call.</summary>
        public float TakePeak()
        {
            return Interlocked.Exchange(ref peak, 0) / 32768f;
        }

        public void NotePeak(int highest)
        {
            if (highest <= 2) return;                       // silence arrives as dither of one or two steps
            heard = true;
            if (highest > Thread.VolatileRead(ref peak)) Interlocked.Exchange(ref peak, highest);
        }

        // ---------------------------------------------- used by the recorder

        internal readonly Mixer Mixer = new Mixer();
        internal bool WriteFailed { get { return writeError != null; } }

        internal void FindProcesses()
        {
            if (WholePc) return;
            processes = Roots.Select(delegate(int id)
            {
                IntPtr process = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, (uint)id);
                if (process == IntPtr.Zero && Marshal.GetLastWin32Error() == 87)    // no such process
                    throw new InvalidOperationException(L.F("{0} has closed. Choose it again from the list.|Έχει κλείσει: {0}. Διάλεξέ το ξανά από τη λίστα.", Name));
                return process;
            }).ToArray();
        }

        internal bool AllClosed()
        {
            return !WholePc && processes.All(HasExited);
        }

        static bool HasExited(IntPtr process)
        {
            uint code;
            return process != IntPtr.Zero && Native.GetExitCodeProcess(process, out code) && code != Native.StillActive;
        }

        /// <summary>
        /// The keys of the sources it needs now. The whole PC comes from its devices and not from "all processes":
        /// that way Windows leaves out some 40 ms each time any program opens or closes a sound.
        /// </summary>
        internal IEnumerable<string> Sources()
        {
            if (!WholePc) return tree.CaptureTargets().Select(LoopbackSource.KeyOf);
            if (devices == null || sinceDevices.ElapsedMilliseconds > 1000)
            {
                devices = LoopbackSource.Devices();
                sinceDevices.Restart();
            }
            return devices;
        }

        internal void SourceWoke() { tree.Woke(); }

        internal void OpenFile()
        {
            writer = new Mp3Writer(FilePath);
        }

        /// <summary>The recording never began: leaves nothing behind.</summary>
        internal void Abandon()
        {
            CloseProcesses();
            if (writer == null) return;
            writer.Dispose();
            try { File.Delete(FilePath); }
            catch (Exception) { }                           // the original error is the one worth showing
        }

        internal void TakeUntil(long frame)
        {
            byte[] pcm = Mixer.TakeUntil(frame);
            if (pcm.Length > 0) queue.Add(pcm);
            NotePeak(Mixer.TakeHighest());
        }

        internal void Fail(Exception error)
        {
            writeError = error;
            End(0, false);
        }

        internal void End(long frame, bool closed)
        {
            Length = TimeSpan.FromSeconds((double)frame / Mp3Writer.SampleRate);
            Outcome = closed ? Outcome.AppClosed : Outcome.Saved;
            queue.CompleteAdding();
            CloseProcesses();
        }

        void CloseProcesses()
        {
            foreach (IntPtr process in processes) if (process != IntPtr.Zero) Native.CloseHandle(process);
            processes = new IntPtr[0];
        }

        internal void WriteFile()
        {
            foreach (byte[] pcm in queue.GetConsumingEnumerable())
            {
                if (writeError != null) continue;
                try { writer.Write(pcm); }
                catch (Exception ex) { writeError = ex; }   // disk full, drive removed: the recorder ends this track
            }
            try { writer.Finish(); }
            catch (Exception ex) { if (writeError == null) writeError = ex; }
            writer.Dispose();
            if (writeError != null) Outcome = Outcome.Failed;
        }
    }

    /// <summary>
    /// Records one or more tracks at the same time. One thread does nothing but fetch sound from Windows, one mixes it,
    /// one follows the processes of the applications, and one for each track writes its file.
    /// </summary>
    class Recorder
    {
        // How long the mixers wait for sound that arrives late, as it does when the PC is very busy.
        const long MixDelay = 2 * Mp3Writer.SampleRate;
        const int FollowEvery = 200;

        public readonly Track[] Tracks;

        readonly ConcurrentQueue<Packet> arrived = new ConcurrentQueue<Packet>();
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        readonly ManualResetEvent finished = new ManualResetEvent(false);
        readonly ManualResetEvent stopFollowing = new ManualResetEvent(false);
        readonly ManualResetEvent stopAsked = new ManualResetEvent(false);
        readonly AutoResetEvent packetReady = new AutoResetEvent(false);

        Timeline clock;
        Thread reader;
        volatile LoopbackSource[] sources = new LoopbackSource[0];
        volatile Track[] active;
        volatile bool stopReading;
        int readRounds;
        Exception startError, openError;
        int writing;
        long framesElapsed;

        public Recorder(IEnumerable<Track> tracks)
        {
            Tracks = tracks.ToArray();
            active = Tracks;
        }

        /// <summary>Raised on a worker thread when the file of a track is complete.</summary>
        public event Action<Track> TrackEnded;

        /// <summary>Raised on a worker thread when the last file is complete.</summary>
        public event Action Ended;

        public virtual TimeSpan Elapsed
        {
            get { return TimeSpan.FromSeconds((double)Interlocked.Read(ref framesElapsed) / Mp3Writer.SampleRate); }
        }

        /// <summary>Returns when the recording runs; throws if any part of it could not start.</summary>
        public virtual void Start()
        {
            NewThread(Capture, "Capture").Start();
            ready.WaitOne();
            if (startError != null) throw startError;
        }

        public virtual void Stop()
        {
            stopAsked.Set();
        }

        public virtual bool WaitUntilFinished(int milliseconds)
        {
            return finished.WaitOne(milliseconds);
        }

        protected void RaiseTrackEnded(Track track) { if (TrackEnded != null) TrackEnded(track); }
        protected void RaiseEnded() { if (Ended != null) Ended(); }

        static Thread NewThread(ThreadStart work, string name)
        {
            Thread thread = new Thread(work);
            thread.SetApartmentState(ApartmentState.MTA);
            thread.IsBackground = true;
            thread.Name = name;
            return thread;
        }

        // ------------------------------------------------------------- fetching

        // Nothing here may take time: 30 ms late and sound is lost. No opening, closing, mixing or waiting for others.
        void Read()
        {
            uint taskIndex = 0;
            IntPtr boost = Native.AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
            if (boost != IntPtr.Zero) Native.AvSetMmThreadPriority(boost, 2);       // the most a program can ask for
            while (!stopReading)
            {
                packetReady.WaitOne(10);
                foreach (LoopbackSource source in sources) source.Read(arrived);
                Interlocked.Increment(ref readRounds);
            }
            if (boost != IntPtr.Zero) Native.AvRevertMmThreadCharacteristics(boost);
        }

        // Once a new list of sources is in place, the fetching thread can be in the middle of the old one.
        void WaitForReader()
        {
            int round = Thread.VolatileRead(ref readRounds);
            while (reader.IsAlive && Thread.VolatileRead(ref readRounds) - round < 2) Thread.Sleep(2);
        }

        // --------------------------------------------------------------- mixing

        void Capture()
        {
            GCLatencyMode usual = GCSettings.LatencyMode;
            reader = NewThread(Read, "Read");
            try
            {
                foreach (Track track in Tracks) track.FindProcesses();
                FollowProcesses();
                foreach (Track track in Tracks)
                {
                    if (!sources.Any(s => s.Listeners.Contains(track.Mixer))) throw openError ?? new InvalidOperationException(L.T("No playback device is in use.|Δεν υπάρχει ενεργή συσκευή ήχου."));
                    track.OpenFile();
                }
                GCSettings.LatencyMode = GCLatencyMode.SustainedLowLatency;         // no long pauses of all threads
                reader.Start();
                Thread.Sleep(60);                           // a new source is silent for its first moments
                clock = new Timeline();
            }
            catch (Exception ex)
            {
                startError = ex;
                CloseSources();
                foreach (Track track in Tracks) track.Abandon();
                finished.Set();
                ready.Set();
                return;
            }

            writing = Tracks.Length;
            foreach (Track track in Tracks)
            {
                Track mine = track;
                Thread writer = NewThread(delegate { Write(mine); }, "Writer");
                writer.IsBackground = false;                // never lose the end of a file
                writer.Start();
            }
            Thread following = NewThread(Follow, "Follow");
            following.Start();
            ready.Set();

            Native.SetThreadExecutionState(0x80000001);     // keep the PC awake
            try
            {
                Mix();
            }
            catch (Exception ex)
            {
                foreach (Track track in active) track.Fail(ex);     // what was collected so far is still written
            }
            finally
            {
                stopFollowing.Set();
                following.Join();
                CloseSources();
                Native.SetThreadExecutionState(0x80000000);
                GCSettings.LatencyMode = usual;
            }
        }

        void Mix()
        {
            long lastNow = Timeline.Now();
            ulong lastAwake;
            Native.QueryUnbiasedInterruptTime(out lastAwake);

            while (active.Length > 0)
            {
                bool stopping = stopAsked.WaitOne(20);

                long now = Timeline.Now();
                ulong awake;
                Native.QueryUnbiasedInterruptTime(out awake);
                long slept = (now - lastNow) - (long)(awake - lastAwake);
                if (slept > 10000000) clock.Skip(slept);
                lastNow = now;
                lastAwake = awake;

                long end = clock.FrameAt(now);
                if (stopping) Thread.Sleep(60);             // the last packets are still on their way
                Packet packet;
                while (arrived.TryDequeue(out packet)) packet.Source.Deliver(packet, clock);

                foreach (Track track in active)
                {
                    bool closed = track.AllClosed();
                    bool over = stopping || closed || track.WriteFailed;
                    track.TakeUntil(over ? end : end - MixDelay);
                    if (!over) continue;
                    active = active.Where(t => t != track).ToArray();
                    track.End(end, closed);
                }
                Interlocked.Exchange(ref framesElapsed, end);
            }
        }

        void CloseSources()
        {
            stopReading = true;
            if (reader.IsAlive) reader.Join();
            foreach (LoopbackSource source in sources) source.Close();
            sources = new LoopbackSource[0];
        }

        // ------------------------------------------ following the applications

        void Follow()
        {
            while (!stopFollowing.WaitOne(FollowEvery))
            {
                try { FollowProcesses(); }
                catch (Exception ex) { Debug.WriteLine(ex); }       // processes come and go; the next look comes soon
            }
        }

        // Applications start and end helper processes all the time. Keeps one source for each that needs it,
        // and opens again those that Windows broke off; the time lost stays silent in the file.
        // Two tracks can want the same process: they share its source, because Windows gives it out only once.
        void FollowProcesses()
        {
            foreach (LoopbackSource source in sources.Where(s => s.Woke))
            {
                source.Woke = false;
                foreach (Track track in active.Where(t => source.Listeners.Contains(t.Mixer))) track.SourceWoke();
            }

            Dictionary<string, List<Mixer>> wanted = new Dictionary<string, List<Mixer>>();
            foreach (Track track in active)
                foreach (string key in track.Sources())
                {
                    List<Mixer> listeners;
                    if (!wanted.TryGetValue(key, out listeners)) wanted[key] = listeners = new List<Mixer>();
                    listeners.Add(track.Mixer);
                }

            List<LoopbackSource> next = new List<LoopbackSource>(), gone = new List<LoopbackSource>();
            foreach (LoopbackSource source in sources)
            {
                List<Mixer> listeners;
                if (source.Broken || !wanted.TryGetValue(source.Key, out listeners)) { gone.Add(source); continue; }
                if (!source.Listeners.SequenceEqual(listeners)) source.Listeners = listeners.ToArray();
                next.Add(source);
            }

            bool changed = gone.Count > 0;
            foreach (KeyValuePair<string, List<Mixer>> want in wanted)
            {
                // A broken source must be closed first, or Windows refuses a new one for the same process: next time.
                if (next.Any(s => s.Key == want.Key) || gone.Any(s => s.Key == want.Key)) continue;
                try
                {
                    LoopbackSource source = new LoopbackSource(want.Key, packetReady);
                    source.Listeners = want.Value.ToArray();
                    next.Add(source);
                    changed = true;
                }
                catch (Exception ex) { openError = ex; }            // it has just ended, or is not ours to read
            }

            if (!changed) return;
            sources = next.ToArray();
            if (gone.Count == 0) return;
            WaitForReader();
            foreach (LoopbackSource source in gone) source.Close();
        }

        // -------------------------------------------------------------- writing

        void Write(Track track)
        {
            track.WriteFile();
            bool last = Interlocked.Decrement(ref writing) == 0;
            if (last) finished.Set();
            RaiseTrackEnded(track);
            if (last) RaiseEnded();
        }
    }
}
