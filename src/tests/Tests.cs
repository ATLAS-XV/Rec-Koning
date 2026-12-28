// Records tones that other processes play, opens the MP3 files again, and measures what is in them.
// Tests.exe [part of a device's name]   The tones are at -50 dB, so they are hardly heard. Takes about 20 seconds.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace RecKoning
{
    static class Tests
    {
        const double Loud = 0.003, Level = -50.5;           // a tone of that loudness, in dB
        static string device = "default", folder;
        static int failed, passed;

        [MTAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0) device = args[0];
            L.Choose("en");
            folder = Path.Combine(Path.GetTempPath(), "rec-koning-tests-" + Process.GetCurrentProcess().Id);
            Directory.CreateDirectory(folder);

            Action[] tests = { OnlyTheChosen, NoHoles, SeveralAtOnce, AllInOneFile, TheWholePc, DeepInside, StartsLater, MiddleStartsLater, ParentAndChild, AgainAndAgain, OneCloses, NoFolder };
            // Side by side, but not too many: starting many players at once keeps Windows busy for seconds.
            Semaphore few = new Semaphore(3, 3);
            Thread[] threads = tests.Select(delegate(Action test)
            {
                Thread t = new Thread(delegate()
                {
                    few.WaitOne();
                    try { test(); }
                    catch (Exception ex) { Check(test.Method.Name, false, ex.ToString()); }
                    few.Release();
                });
                t.SetApartmentState(ApartmentState.MTA);
                t.Start();
                return t;
            }).ToArray();
            foreach (Thread t in threads) t.Join();

            Directory.Delete(folder, true);
            Console.WriteLine("{0} passed, {1} failed", passed, failed);
            return failed == 0 ? 0 : 1;
        }

        // ----------------------------------------------------------------- tests

        static void OnlyTheChosen()
        {
            using (Player a = new Player(Args(440)), b = new Player(Args(1000)))
            {
                Track t = New("only", a.Id);
                Record(1.5, t);
                Expect("only the chosen app gets in", t, new[] { 440 }, new[] { 1000 });
                Check("the file is as long as the recording", Math.Abs(t.Length.TotalSeconds - Decode(t).Length / 96000.0) < 0.1, t.Length + "");
            }
        }

        // Windows keeps only 30 ms for us: a hole here means that the sound was fetched too late.
        static void NoHoles()
        {
            using (Player a = new Player(Args(480)))
            {
                Track t = New("steady", a.Id);
                Recorder r = new Recorder(new[] { t });
                r.Start();
                for (int i = 0; i < 4; i++)
                    using (new Player(Args(1040 + 20 * i))) Thread.Sleep(300);      // others come and go meanwhile
                Finish(r);

                short[] pcm = Decode(t);
                int holes = 0, slices = 0;
                for (int at = 4800; at + 480 < pcm.Length / 2 - 4800; at += 480, slices++)
                    if (Enumerable.Range(at, 480).Max(i => Math.Abs((int)pcm[2 * i])) < 32768 * Loud / 2) holes++;
                Check("no holes while other programs start and stop", holes == 0 && slices > 100, holes + " of " + slices + " slices of 10 ms");
            }
        }

        static void SeveralAtOnce()
        {
            using (Player a = new Player(Args(500)), b = new Player(Args(1100)), c = new Player(Args(1700)))
            {
                Track x = New("first", a.Id), y = New("second", b.Id);
                Record(1.5, x, y);
                Expect("two apps, two files: the first", x, new[] { 500 }, new[] { 1100, 1700 });
                Expect("two apps, two files: the second", y, new[] { 1100 }, new[] { 500, 1700 });
            }
        }

        static void AllInOneFile()
        {
            using (Player a = new Player(Args(540)), b = new Player(Args(1140)), c = new Player(Args(1740)))
            {
                Track t = New("together", a.Id, b.Id);
                Record(1.5, t);
                Expect("two apps in one file", t, new[] { 540, 1140 }, new[] { 1740 });
            }
        }

        static void TheWholePc()
        {
            using (Player a = new Player(Args(2310)), b = new Player(Args(3170)))
            {
                Track pc = New("pc", Track.Everything), one = New("one of it", a.Id);
                Record(1.5, pc, one);
                // Whatever else the PC plays is in there too, so only the tones are looked at.
                Expect("the whole PC has every app", pc, new[] { 2310, 3170 }, new int[0], 3);
                Expect("one app next to the whole PC", one, new[] { 2310 }, new[] { 3170 });
            }
        }

        static void DeepInside()
        {
            using (Player a = new Player(Args(600) + " " + Args(1200) + " " + Args(1800) + " " + Args(2400)))
            {
                Track t = New("deep", a.Id);
                Record(1.5, t);
                Expect("an app inside an app inside an app, each heard once", t, new[] { 600, 1200, 1800, 2400 }, new int[0]);
            }
        }

        static void StartsLater()
        {
            using (Player a = new Player("0 12 0 x 0 0 12 0 x 1 " + Args(640), false))
            {
                Track t = New("later", a.Id);
                Recorder r = new Recorder(new[] { t });
                r.Start();
                a.WaitForSound();
                Thread.Sleep(1500);
                Finish(r);
                Expect("a helper that starts during the recording", t, new[] { 640 }, new int[0]);
            }
        }

        // The one in the middle is captured for the sake of its child. When it begins to sound itself,
        // its sound also comes with its parent, and must not stay in there twice.
        static void MiddleStartsLater()
        {
            using (Player a = new Player(Args(660) + " " + string.Format(CultureInfo.InvariantCulture, "1260 10 {0} {1} 1.5 ", Loud, device) + "0 10 0 x 0", false))
            {
                Thread.Sleep(1000);
                Track t = New("middle", a.Id);
                Recorder r = new Recorder(new[] { t });
                r.Start();
                a.WaitForSound();
                Thread.Sleep(2000);
                Finish(r);
                Expect("a helper with a helper starts later, heard once", t, new[] { 660, 1260 }, new int[0]);
            }
        }

        static void ParentAndChild()
        {
            using (Player a = new Player(Args(700) + " " + Args(1300)))
            {
                int child = Native.ListProcesses().Values.First(p => p.ParentId == a.Id && p.FileName == "Tone.exe").Id;
                Track t = New("family", a.Id, child);
                Record(1.5, t);
                Expect("a launcher and its game in one file, neither twice", t, new[] { 700, 1300 }, new int[0]);
            }
        }

        static void AgainAndAgain()
        {
            using (Player a = new Player(Args(740)))
            {
                List<bool> heard = new List<bool>();
                for (int i = 0; i < 4; i++)
                {
                    Track t = New("again " + i, a.Id);
                    Record(0.4, t);
                    heard.Add(t.Heard);
                }
                Check("the same app four times in a row", heard.All(h => h), string.Join(" ", heard));
            }
        }

        static void OneCloses()
        {
            using (Player a = new Player(Args(800)), b = new Player(Args(1400)))
            {
                Track x = New("closes", a.Id), y = New("stays", b.Id);
                Recorder r = new Recorder(new[] { x, y });
                r.Start();
                Thread.Sleep(1000);
                a.Kill();
                Thread.Sleep(1500);
                Finish(r);
                Check("an app that closes ends its own file", x.Outcome == Outcome.AppClosed && x.Length.TotalSeconds < 1.8, x.Outcome + " " + x.Length);
                Check("and the other goes on", y.Outcome == Outcome.Saved && y.Length.TotalSeconds > 2.3, y.Outcome + " " + y.Length);
                Expect("the one that goes on is whole", y, new[] { 1400 }, new[] { 800 });
            }
        }

        static void NoFolder()
        {
            using (Player a = new Player(Args(840)))
            {
                Track good = New("good", a.Id), bad = new Track("bad", Path.Combine(folder, "missing", "x.mp3"), a.Id);
                bool threw = false;
                try { new Recorder(new[] { good, bad }).Start(); }
                catch (Exception) { threw = true; }
                Check("a recording that cannot start says so and leaves nothing", threw && !File.Exists(good.FilePath), threw + "");
            }
        }

        // --------------------------------------------------------------- helpers

        static string Args(int hz) { return string.Format(CultureInfo.InvariantCulture, "{0} 14 {1} {2} 0", hz, Loud, device); }
        static Track New(string name, params int[] roots) { return new Track(name, Path.Combine(folder, name + ".mp3"), roots); }

        static void Record(double seconds, params Track[] tracks)
        {
            Recorder r = new Recorder(tracks);
            r.Start();
            Thread.Sleep((int)(1000 * seconds));
            Finish(r);
        }

        static void Finish(Recorder r)
        {
            r.Stop();
            if (!r.WaitUntilFinished(5000)) throw new TimeoutException("the files were not finished");
        }

        static void Expect(string what, Track track, int[] present, int[] absent, double tolerance = 1)
        {
            short[] pcm = Decode(track);
            int from = Math.Max(0, pcm.Length / 2 - 48000 - 4800);      // one second near the end
            string levels = string.Join(", ", present.Concat(absent).Select(hz => hz + " Hz " + Db(pcm, from, hz).ToString("F1", CultureInfo.InvariantCulture)));
            Check(what, present.All(hz => Math.Abs(Db(pcm, from, hz) - Level) < tolerance) && absent.All(hz => Db(pcm, from, hz) < Level - 30), levels);
        }

        static void Check(string what, bool good, string detail)
        {
            lock (folder)
            {
                if (good) passed++; else failed++;
                Console.WriteLine("{0}  {1}  ({2})", good ? "ok  " : "FAIL", what, detail);
            }
        }

        /// <summary>
        /// How loud one frequency is in the left channel for most of a second, in dB. The middle one of ten looks: when
        /// a helper of the same app opens a sound, Windows leaves out some 40 ms, and that is not what is measured here.
        /// </summary>
        static double Db(short[] pcm, int from, double hz)
        {
            return Enumerable.Range(0, 10).Select(i => DbNow(pcm, from + i * 4800, hz)).OrderBy(d => d).ElementAt(5);
        }

        static double DbNow(short[] pcm, int from, double hz)
        {
            double re = 0, im = 0;
            const int n = 4800;
            for (int i = 0; i < n; i++)
            {
                double v = pcm[2 * (from + i)] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n)), angle = 2 * Math.PI * hz * i / 48000;
                re += v * Math.Cos(angle);
                im += v * Math.Sin(angle);
            }
            return 20 * Math.Log10(4 * Math.Sqrt(re * re + im * im) / n / 32768 + 1e-9);
        }

        sealed class Player : IDisposable
        {
            readonly Process process;
            readonly List<int> family = new List<int>();
            readonly CountdownEvent sounds;

            public Player(string args, bool wait = true)
            {
                // Its output has one line for each tone of the chain.
                sounds = new CountdownEvent(args.Split(' ').Count(a => a == Loud.ToString(CultureInfo.InvariantCulture)));
                string exe = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "Tone.exe");
                process = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
                process.OutputDataReceived += (s, e) => { if (e.Data != null && e.Data.StartsWith("playing") && !sounds.IsSet) sounds.Signal(); };
                process.BeginOutputReadLine();
                if (wait) WaitForSound();
            }

            public int Id { get { return process.Id; } }

            public void WaitForSound()
            {
                if (!sounds.Wait(12000)) throw new TimeoutException("a tone did not start");
                Thread.Sleep(200);
            }

            public void Kill()
            {
                Dictionary<int, Native.ProcessEntry> all = Native.ListProcesses();
                family.Add(Id);
                for (int i = 0; i < family.Count; i++) family.AddRange(all.Values.Where(p => p.ParentId == family[i] && p.FileName == "Tone.exe").Select(p => p.Id));
                foreach (int id in family)
                    try { Process.GetProcessById(id).Kill(); }
                    catch (Exception) { }                   // it has ended already
                family.Clear();
            }

            public void Dispose() { Kill(); }
        }

        // -------------------------------------------- reading an MP3 file again

        [DllImport("mfreadwrite.dll", PreserveSig = false, CharSet = CharSet.Unicode)]
        static extern void MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int SetCurrentMediaType(IntPtr self, uint stream, IntPtr reserved, [MarshalAs(UnmanagedType.Interface)] IMFMediaType type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate int ReadSample(IntPtr self, uint stream, uint control, out uint actual, out uint flags, out long time, [MarshalAs(UnmanagedType.Interface)] out IMFSample sample);

        static T Method<T>(IntPtr self, int slot) where T : class
        {
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), slot * IntPtr.Size), typeof(T));
        }

        static short[] Decode(Track track)
        {
            const uint firstAudio = 0xFFFFFFFD;
            Guid major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
            Guid sub = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"), pcm = new Guid("00000001-0000-0010-8000-00AA00389B71");

            Native.MFStartup(0x00020070, 0);
            IntPtr reader;
            MFCreateSourceReaderFromURL(track.FilePath, IntPtr.Zero, out reader);
            IMFMediaType type;
            Native.MFCreateMediaType(out type);
            type.SetGUID(ref major, ref audio);
            type.SetGUID(ref sub, ref pcm);
            Marshal.ThrowExceptionForHR(Method<SetCurrentMediaType>(reader, 7)(reader, firstAudio, IntPtr.Zero, type));

            ReadSample read = Method<ReadSample>(reader, 9);
            List<short> all = new List<short>();
            while (true)
            {
                uint actual, flags;
                long time;
                IMFSample sample;
                Marshal.ThrowExceptionForHR(read(reader, firstAudio, 0, out actual, out flags, out time, out sample));
                if (sample != null)
                {
                    IMFMediaBuffer buffer;
                    sample.ConvertToContiguousBuffer(out buffer);
                    IntPtr data;
                    uint most, length;
                    buffer.Lock(out data, out most, out length);
                    short[] part = new short[length / 2];
                    Marshal.Copy(data, part, 0, part.Length);
                    buffer.Unlock();
                    all.AddRange(part);
                    Marshal.ReleaseComObject(buffer);
                    Marshal.ReleaseComObject(sample);
                }
                if ((flags & 2) != 0) break;                // the end
            }
            Marshal.Release(reader);
            Native.MFShutdown();
            return all.ToArray();
        }
    }
}
