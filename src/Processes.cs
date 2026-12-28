using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace RecKoning
{
    // Processes and windows.
    static partial class Native
    {
        public const uint ProcessQueryLimitedInformation = 0x1000;
        public const uint StillActive = 259;

        public sealed class ProcessEntry
        {
            public int Id;
            public int ParentId;
            public string FileName;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")]
        static extern bool Process32First(IntPtr snapshot, IntPtr entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")]
        static extern bool Process32Next(IntPtr snapshot, IntPtr entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
        static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")]
        public static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr handle);
        /// <summary>Time since Windows started without the time it slept, in 100 ns units.</summary>
        [DllImport("kernel32.dll")]
        public static extern bool QueryUnbiasedInterruptTime(out ulong time);

        public delegate bool WindowCallback(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")]
        public static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr window, uint relation);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
        public static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
        public static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        public static extern int GetClassName(IntPtr window, StringBuilder text, int size);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowExW")]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static int WindowProcess(IntPtr window)
        {
            uint processId;
            GetWindowThreadProcessId(window, out processId);
            return (int)processId;
        }

        public static Dictionary<int, ProcessEntry> ListProcesses()
        {
            Dictionary<int, ProcessEntry> result = new Dictionary<int, ProcessEntry>();
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == new IntPtr(-1)) return result;
            // PROCESSENTRY32W, read by hand: letting .NET copy the whole structure takes several times as long.
            int size = IntPtr.Size == 8 ? 568 : 556, parent = IntPtr.Size == 8 ? 32 : 24, name = parent + 12;
            IntPtr entry = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.WriteInt32(entry, size);
                for (bool more = Process32First(snapshot, entry); more; more = Process32Next(snapshot, entry))
                {
                    ProcessEntry process = new ProcessEntry();
                    process.Id = Marshal.ReadInt32(entry, 8);
                    process.ParentId = Marshal.ReadInt32(entry, parent);
                    process.FileName = Marshal.PtrToStringUni(IntPtr.Add(entry, name));
                    result[process.Id] = process;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(entry);
                CloseHandle(snapshot);
            }
            return result;
        }

        public static string ProcessPath(int processId)
        {
            IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
            if (process == IntPtr.Zero) return null;
            StringBuilder name = new StringBuilder(1024);
            uint size = (uint)name.Capacity;
            bool ok = QueryFullProcessImageName(process, 0, name, ref size);
            CloseHandle(process);
            return ok ? name.ToString() : null;
        }

        /// <summary>When the process started, or 0 when Windows does not tell.</summary>
        public static long StartTime(int processId)
        {
            IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
            if (process == IntPtr.Zero) return 0;
            long created, exited, kernel, user;
            bool ok = GetProcessTimes(process, out created, out exited, out kernel, out user);
            CloseHandle(process);
            return ok ? created : 0;
        }
    }
}
