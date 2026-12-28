using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace RecKoning
{
    /// <summary>A piece of sound, some 10 ms, as Windows hands it out.</summary>
    struct Packet
    {
        public LoopbackSource Source;
        public short[] Samples;
        public long Time;                                   // when it was played, in 100 ns units; 0 when not known
    }

    /// <summary>
    /// One place that sound is taken from. Either a process with its direct children, from the process loopback of
    /// Windows (Windows 10 version 2004 and later), or everything that one playback device plays.
    /// Use it on MTA threads only.
    /// </summary>
    sealed class LoopbackSource
    {
        const string LoopbackDevice = "VAD\\Process_Loopback", ProcessKey = "process ";
        const uint StreamLoopback = 0x00020000, StreamEvent = 0x00040000, StreamAutoConvert = 0x80000000, StreamGoodQuality = 0x08000000;
        const uint BufferSilent = 2, BufferTimestampError = 4;
        const long SmallestJump = Mp3Writer.SampleRate / 200;       // 5 ms
        const long BufferTime = 20000000;                           // 2 s; devices keep that much, processes do not
        const long QuietBeforeWaking = 2 * Mp3Writer.SampleRate;

        IAudioClient client;
        IAudioCaptureClient capture;
        long nextFrame = -1, lastSound = -QuietBeforeWaking;

        /// <summary>What it takes its sound from: a process, or the id of a device.</summary>
        public readonly string Key;

        /// <summary>The recordings that want this sound.</summary>
        public volatile Mixer[] Listeners = new Mixer[0];

        /// <summary>Set when sound begins after a while of silence.</summary>
        public volatile bool Woke;

        /// <summary>Set when Windows ended the capture, for example because the audio service restarted.</summary>
        public volatile bool Broken;

        public static string KeyOf(int processId) { return ProcessKey + processId; }

        public LoopbackSource(string key, EventWaitHandle packetReady)
        {
            Key = key;
            try
            {
                client = key.StartsWith(ProcessKey) ? OfProcess(uint.Parse(key.Substring(ProcessKey.Length))) : OfDevice(key);

                WaveFormatEx format = new WaveFormatEx();
                format.FormatTag = 1;
                format.Channels = Mp3Writer.Channels;
                format.SamplesPerSec = Mp3Writer.SampleRate;
                format.BitsPerSample = 16;
                format.BlockAlign = Mp3Writer.BytesPerFrame;
                format.AvgBytesPerSec = Mp3Writer.SampleRate * Mp3Writer.BytesPerFrame;
                Check(client.Initialize(0, StreamLoopback | StreamEvent | StreamAutoConvert | StreamGoodQuality, BufferTime, 0, ref format, IntPtr.Zero));
                Check(client.SetEventHandle(packetReady.SafeWaitHandle.DangerousGetHandle()));

                Guid iid = typeof(IAudioCaptureClient).GUID;
                object service;
                Check(client.GetService(ref iid, out service));
                capture = (IAudioCaptureClient)service;
                Check(client.Start());
            }
            catch
            {
                Close();
                throw;
            }
        }

        public void Close()
        {
            if (client != null) client.Stop();
            if (capture != null) Marshal.FinalReleaseComObject(capture);
            if (client != null) Marshal.FinalReleaseComObject(client);
            capture = null;
            client = null;
        }

        /// <summary>
        /// Fetches what has arrived. Windows keeps only 30 ms of the sound of a process, however much is asked for,
        /// and drops the rest: so the thread that calls this must do nothing else.
        /// </summary>
        public void Read(ConcurrentQueue<Packet> arrived)
        {
            while (!Broken)
            {
                uint frames;
                if (capture.GetNextPacketSize(out frames) < 0) { Broken = true; return; }
                if (frames == 0) return;

                IntPtr data;
                uint flags;
                ulong devicePosition, time;
                if (capture.GetBuffer(out data, out frames, out flags, out devicePosition, out time) < 0) { Broken = true; return; }

                short[] samples = new short[frames * Mp3Writer.Channels];
                if ((flags & BufferSilent) == 0) Marshal.Copy(data, samples, 0, samples.Length);
                capture.ReleaseBuffer(frames);

                bool timeKnown = time != 0 && (flags & BufferTimestampError) == 0;
                arrived.Enqueue(new Packet { Source = this, Samples = samples, Time = timeKnown ? (long)time : 0 });
            }
        }

        /// <summary>Gives a packet to the listeners, at its place on the clock.</summary>
        public void Deliver(Packet packet, Timeline clock)
        {
            // Packets normally follow each other exactly; a timestamp that jumps means time was lost in between.
            long frame = clock.FrameAt(packet.Time != 0 ? packet.Time : Timeline.Now());
            if (nextFrame < 0 || (packet.Time != 0 && Math.Abs(frame - nextFrame) > SmallestJump))
            {
                if (nextFrame >= 0) Debug.WriteLine(string.Format("{0}: {1} frames missing at {2}", Key, frame - nextFrame, frame));
                nextFrame = frame;
            }

            int highest = 0;
            foreach (short sample in packet.Samples) highest = Math.Max(highest, Math.Abs((int)sample));
            if (highest > 2)                                // silence arrives as dither of one or two steps
            {
                if (nextFrame - lastSound > QuietBeforeWaking) Woke = true;
                lastSound = nextFrame;
            }
            foreach (Mixer mixer in Listeners) mixer.Add(nextFrame, packet.Samples, highest);
            nextFrame += packet.Samples.Length / Mp3Writer.Channels;
        }

        // ----------------------------------------------------------- activation

        sealed class ActivationHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
        {
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
            public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) { Done.Set(); }
        }

        static IAudioClient OfDevice(string id)
        {
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            IMMDevice device;
            Check(enumerator.GetDevice(id, out device));
            Guid iid = typeof(IAudioClient).GUID;
            object activated;
            Check(device.Activate(ref iid, 23, IntPtr.Zero, out activated));
            return (IAudioClient)activated;
        }

        /// <summary>The keys of all playback devices in use.</summary>
        public static List<string> Devices()
        {
            List<string> keys = new List<string>();
            IMMDeviceEnumerator enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            IMMDeviceCollection devices;
            uint count;
            if (enumerator.EnumAudioEndpoints(0, 1, out devices) < 0 || devices.GetCount(out count) < 0) return keys;
            for (uint i = 0; i < count; i++)
            {
                IMMDevice device;
                string id;
                if (devices.Item(i, out device) >= 0 && device.GetId(out id) >= 0) keys.Add(id);
            }
            return keys;
        }

        static IAudioClient OfProcess(uint processId)
        {
            LoopbackActivationParams parameters = new LoopbackActivationParams();
            parameters.ActivationType = 1;
            parameters.TargetProcessId = processId;
            parameters.LoopbackMode = 0;

            int size = Marshal.SizeOf(typeof(LoopbackActivationParams));
            IntPtr memory = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(parameters, memory, false);
                PropVariantBlob blob = new PropVariantBlob();
                blob.VarType = 65;                          // VT_BLOB
                blob.BlobSize = (uint)size;
                blob.BlobData = memory;

                Guid iid = typeof(IAudioClient).GUID;
                ActivationHandler handler = new ActivationHandler();
                IActivateAudioInterfaceAsyncOperation operation;
                Check(Native.ActivateAudioInterfaceAsync(LoopbackDevice, ref iid, ref blob, handler, out operation));
                if (!handler.Done.WaitOne(5000)) throw new TimeoutException(L.T("The sound system of Windows did not answer.|Ο ήχος των Windows δεν απάντησε."));

                int result;
                object activated;
                operation.GetActivateResult(out result, out activated);
                // It holds on to the client, and Windows refuses to capture the same app again until that is gone.
                // "Final", because the completion callback received a reference to it as well.
                Marshal.FinalReleaseComObject(operation);
                Check(result);
                return (IAudioClient)activated;
            }
            finally
            {
                Marshal.FreeHGlobal(memory);
            }
        }

        static void Check(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }
    }

    /// <summary>The clock of a recording. Frame 0 is its start; every source and every file counts from there.</summary>
    sealed class Timeline
    {
        const long TicksPerSecond = 10000000;
        long origin = Now();                                // time of frame 0, in 100 ns units

        /// <summary>The clock that packet timestamps use, in 100 ns units.</summary>
        public static long Now()
        {
            return (long)(Stopwatch.GetTimestamp() * ((double)TicksPerSecond / Stopwatch.Frequency));
        }

        public long FrameAt(long time)
        {
            return (time - origin) * Mp3Writer.SampleRate / TicksPerSecond;
        }

        /// <summary>Leaves out time in which the PC slept, instead of recording hours of silence.</summary>
        public void Skip(long ticks)
        {
            origin += ticks;
        }
    }

    /// <summary>
    /// Adds the sources of one file together. Whatever no source delivered is silence,
    /// so the file is always as long as the recording.
    /// </summary>
    sealed class Mixer
    {
        const long FarthestAhead = 60 * Mp3Writer.SampleRate;

        long taken;                                         // frames already handed out
        int highest;
        int[] pending = new int[Mp3Writer.SampleRate * Mp3Writer.Channels];

        public void Add(long frame, short[] samples, int loudest)
        {
            highest = Math.Max(highest, loudest);
            int count = samples.Length / Mp3Writer.Channels;
            int skip = (int)Math.Min(count, Math.Max(0, taken - frame));        // too late, or from before the start
            if (skip > 0 && frame > 0) Debug.WriteLine(string.Format("mixer: {0} frames came {1} frames too late", skip, taken - frame));
            if (skip == count || frame - taken > FarthestAhead) return;

            int at = (int)(frame + skip - taken) * Mp3Writer.Channels;
            int length = (count - skip) * Mp3Writer.Channels;
            if (at + length > pending.Length) Array.Resize(ref pending, Math.Max(at + length, pending.Length * 2));
            for (int i = 0; i < length; i++) pending[at + i] += samples[skip * Mp3Writer.Channels + i];
        }

        /// <summary>The highest sample received since the last call.</summary>
        public int TakeHighest()
        {
            int value = highest;
            highest = 0;
            return value;
        }

        /// <summary>Hands out the mixed sound up to the given frame, as 16-bit PCM.</summary>
        public byte[] TakeUntil(long frame)
        {
            if (frame <= taken) return new byte[0];

            int length = (int)(frame - taken) * Mp3Writer.Channels;
            if (length > pending.Length) Array.Resize(ref pending, length);
            byte[] pcm = new byte[length * 2];
            for (int i = 0; i < length; i++)
            {
                int value = Math.Max(short.MinValue, Math.Min(short.MaxValue, pending[i]));
                pcm[2 * i] = (byte)value;
                pcm[2 * i + 1] = (byte)(value >> 8);
            }
            Array.Copy(pending, length, pending, 0, pending.Length - length);
            Array.Clear(pending, pending.Length - length, length);
            taken = frame;
            return pcm;
        }
    }
}
