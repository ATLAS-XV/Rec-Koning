// A program that plays one tone, for the tests. It can start another one first, so that a test gets a chain of processes.
// Tone.exe <hz> <seconds> <loudness 0..1, 0 = opens no device> <part of the device's name, or default> <seconds to wait> [the same for its child]
using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

static class Tone
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort Align, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct Header { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Caps { public ushort Maker, Product; public uint Version; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Reserved; public uint Support; }

    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr wave, int device, ref Format format, IntPtr callback, IntPtr instance, uint flags);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr wave, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr wave, IntPtr header, int size);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr wave);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr wave);
    [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern int waveOutGetDevCapsW(IntPtr device, out Caps caps, int size);

    static double Number(string s) { return double.Parse(s, CultureInfo.InvariantCulture); }

    static int Device(string name)
    {
        for (int i = 0; name != "default" && i < waveOutGetNumDevs(); i++)
        {
            Caps caps;
            waveOutGetDevCapsW((IntPtr)i, out caps, Marshal.SizeOf(typeof(Caps)));
            if (caps.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0) return i;
        }
        return -1;
    }

    static void Main(string[] a)
    {
        double hz = Number(a[0]), seconds = Number(a[1]), loudness = Number(a[2]);
        Thread.Sleep((int)(1000 * Number(a[4])));
        if (a.Length > 5)
        {
            Process child = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, string.Join(" ", a.Skip(5))) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            child.OutputDataReceived += (s, e) => { if (e.Data != null) Console.WriteLine(e.Data); };     // pass on that it plays
            child.BeginOutputReadLine();
        }
        if (loudness == 0) { Thread.Sleep((int)(1000 * seconds)); return; }

        const int rate = 48000;
        short[] pcm = new short[2 * (int)(rate * seconds)];
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(32767 * loudness * Math.Sin(2 * Math.PI * hz * (i / 2) / rate));
        GCHandle pinned = GCHandle.Alloc(pcm, GCHandleType.Pinned);

        Format format = new Format { Tag = 1, Channels = 2, Rate = rate, BytesPerSecond = rate * 4, Align = 4, Bits = 16 };
        IntPtr wave;
        if (waveOutOpen(out wave, Device(a[3]), ref format, IntPtr.Zero, IntPtr.Zero, 0) != 0) return;
        int size = Marshal.SizeOf(typeof(Header));
        IntPtr header = Marshal.AllocHGlobal(size);
        Marshal.StructureToPtr(new Header { Data = pinned.AddrOfPinnedObject(), Length = (uint)(pcm.Length * 2) }, header, false);
        waveOutPrepareHeader(wave, header, size);
        waveOutWrite(wave, header, size);
        Console.WriteLine("playing " + a[0]);
        Thread.Sleep((int)(1000 * seconds));
        waveOutReset(wave);
        waveOutClose(wave);
    }
}
