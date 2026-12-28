using System;
using System.Runtime.InteropServices;

namespace RecKoning
{
    /// <summary>
    /// Encodes 48 kHz stereo 16-bit PCM to an .mp3 file with the encoder built into Windows.
    /// Create, use and dispose it on MTA threads only.
    /// </summary>
    sealed class Mp3Writer : IDisposable
    {
        public const int SampleRate = 48000;
        public const int Channels = 2;
        public const int BytesPerFrame = Channels * 2;
        const uint TargetBytesPerSecond = 40000;    // 320 kbps, the most MP3 allows

        static Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static Guid SubType = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static Guid AudioChannels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        static Guid AudioSampleRate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        static Guid AudioBytesPerSecond = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        static Guid AudioBlockAlign = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
        static Guid AudioBitsPerSample = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        static Guid MediaAudio = new Guid("73647561-0000-0010-8000-00AA00389B71");
        static Guid FormatPcm = new Guid("00000001-0000-0010-8000-00AA00389B71");
        static Guid FormatMp3 = new Guid("00000055-0000-0010-8000-00AA00389B71");

        IMFSinkWriter writer;
        readonly uint stream;
        long framesWritten;
        bool released;

        public Mp3Writer(string path)
        {
            Native.MFStartup(0x00020070, 0);
            try
            {
                Native.MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out writer);

                IMFMediaType mp3 = PickMp3Type();
                writer.AddStream(mp3, out stream);
                Marshal.ReleaseComObject(mp3);

                IMFMediaType pcm;
                Native.MFCreateMediaType(out pcm);
                pcm.SetGUID(ref MajorType, ref MediaAudio);
                pcm.SetGUID(ref SubType, ref FormatPcm);
                pcm.SetUINT32(ref AudioChannels, Channels);
                pcm.SetUINT32(ref AudioSampleRate, SampleRate);
                pcm.SetUINT32(ref AudioBitsPerSample, 16);
                pcm.SetUINT32(ref AudioBlockAlign, BytesPerFrame);
                pcm.SetUINT32(ref AudioBytesPerSecond, SampleRate * BytesPerFrame);
                writer.SetInputMediaType(stream, pcm, IntPtr.Zero);
                Marshal.ReleaseComObject(pcm);

                writer.BeginWriting();
            }
            catch
            {
                Release();
                throw;
            }
        }

        // The MP3 encoder only accepts the exact types it lists itself, so take the
        // 48 kHz stereo one whose bitrate is closest to the target.
        static IMFMediaType PickMp3Type()
        {
            IMFCollection types;
            Native.MFTranscodeGetAudioOutputAvailableTypes(ref FormatMp3, 0x3F, IntPtr.Zero, out types);
            uint count;
            types.GetElementCount(out count);

            IMFMediaType best = null;
            long bestDistance = long.MaxValue;
            for (uint i = 0; i < count; i++)
            {
                object element;
                types.GetElement(i, out element);
                IMFMediaType type = (IMFMediaType)element;
                uint rate, channels, bytes;
                bool usable = type.GetUINT32(ref AudioSampleRate, out rate) >= 0 && rate == SampleRate
                    && type.GetUINT32(ref AudioChannels, out channels) >= 0 && channels == Channels
                    && type.GetUINT32(ref AudioBytesPerSecond, out bytes) >= 0;
                if (!usable) continue;
                type.GetUINT32(ref AudioBytesPerSecond, out bytes);
                long distance = Math.Abs((long)bytes - TargetBytesPerSecond);
                if (distance < bestDistance)
                {
                    best = type;
                    bestDistance = distance;
                }
            }
            Marshal.ReleaseComObject(types);
            if (best == null) throw new NotSupportedException(L.T("This Windows has no MP3 encoder.|Αυτά τα Windows δεν έχουν κωδικοποιητή MP3."));
            return best;
        }

        public void Write(byte[] pcm)
        {
            if (pcm.Length == 0) return;

            IMFMediaBuffer buffer = null;
            IMFSample sample = null;
            try
            {
                Native.MFCreateMemoryBuffer((uint)pcm.Length, out buffer);
                IntPtr data;
                uint max, current;
                buffer.Lock(out data, out max, out current);
                Marshal.Copy(pcm, 0, data, pcm.Length);
                buffer.Unlock();
                buffer.SetCurrentLength((uint)pcm.Length);

                int frames = pcm.Length / BytesPerFrame;
                long start = FramesToTicks(framesWritten);
                Native.MFCreateSample(out sample);
                sample.AddBuffer(buffer);
                sample.SetSampleTime(start);
                sample.SetSampleDuration(FramesToTicks(framesWritten + frames) - start);
                writer.WriteSample(stream, sample);
                framesWritten += frames;
            }
            finally
            {
                if (sample != null) Marshal.ReleaseComObject(sample);
                if (buffer != null) Marshal.ReleaseComObject(buffer);
            }
        }

        static long FramesToTicks(long frames)
        {
            return frames * 10000000L / SampleRate;
        }

        /// <summary>Flushes the encoder and completes the file.</summary>
        public void Finish()
        {
            writer.FinalizeFile();
        }

        public void Dispose()
        {
            Release();
        }

        void Release()
        {
            if (released) return;
            released = true;
            if (writer != null) Marshal.ReleaseComObject(writer);
            writer = null;
            Native.MFShutdown();
        }
    }
}
