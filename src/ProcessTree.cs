using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace RecKoning
{
    /// <summary>
    /// Works out which processes to capture so that a whole application is heard, each sound once.
    ///
    /// Capturing a process gives its own sound and that of its direct children, but on Windows 10 not
    /// of its grandchildren. Programs built on WebView2 play exactly there: app, browser, audio helper.
    /// So the processes further down that have children of their own are captured as well.
    /// </summary>
    sealed class ProcessTree
    {
        const int FullLookEvery = 2000;

        readonly int[] roots;
        readonly Stopwatch sinceFullLook = new Stopwatch();
        HashSet<int> lastFamily = new HashSet<int>();
        HashSet<int> lastTargets;
        volatile bool lookAgain;

        /// <summary>More than one root when several applications go into the same file.</summary>
        public ProcessTree(params int[] roots)
        {
            // The oldest first: a process is always younger than the one that started it.
            this.roots = roots.OrderBy(r => Native.StartTime(r)).ToArray();
        }

        /// <summary>
        /// Cheap enough to call often: asking for windows and audio sessions is the slow part,
        /// and it is only needed when a process has come or gone, or once in a while.
        /// </summary>
        public HashSet<int> CaptureTargets()
        {
            Dictionary<int, Native.ProcessEntry> processes = Native.ListProcesses();
            Dictionary<int, List<int>> children = new Dictionary<int, List<int>>();
            foreach (Native.ProcessEntry process in processes.Values)
            {
                if (process.Id == process.ParentId || process.FileName == "conhost.exe") continue;
                List<int> list;
                if (!children.TryGetValue(process.ParentId, out list)) children[process.ParentId] = list = new List<int>();
                list.Add(process.Id);
            }

            HashSet<int> family = new HashSet<int>();
            foreach (int root in roots) if (processes.ContainsKey(root)) Collect(root, children, family);
            if (!lookAgain && lastTargets != null && sinceFullLook.ElapsedMilliseconds < FullLookEvery && family.SetEquals(lastFamily)) return lastTargets;

            lookAgain = false;
            HashSet<int> targets = new HashSet<int>();
            HashSet<int> withSound = AppScanner.ProcessesWithSound();
            Dictionary<int, string> titles = AppScanner.WindowTitles();
            foreach (int root in roots)
            {
                Native.ProcessEntry process;
                if (!processes.TryGetValue(root, out process)) continue;
                // One chosen application can be the child of another, as a game is of its launcher.
                if (targets.Contains(process.ParentId)) CoverBelow(root, processes, children, withSound, titles, targets);
                else Cover(root, processes, children, withSound, titles, targets);
            }
            lastFamily = family;
            lastTargets = targets;
            sinceFullLook.Restart();
            return targets;
        }

        /// <summary>
        /// A captured process began to sound. If it is one below another, its own sound may now come twice:
        /// the next call finds out which processes play, instead of waiting for the next full look.
        /// </summary>
        public void Woke()
        {
            lookAgain = true;
        }

        static void Collect(int process, Dictionary<int, List<int>> children, HashSet<int> family)
        {
            List<int> below;
            if (!family.Add(process) || !children.TryGetValue(process, out below)) return;
            foreach (int child in below) Collect(child, children, family);
        }

        static void Cover(int target, Dictionary<int, Native.ProcessEntry> processes, Dictionary<int, List<int>> children,
            HashSet<int> withSound, Dictionary<int, string> titles, HashSet<int> targets)
        {
            if (!targets.Add(target)) return;
            foreach (int child in Members(target, processes, children, titles))
                CoverBelow(child, processes, children, withSound, titles, targets);
        }

        // For a process whose own sound already comes with its parent. If it has any, capturing the process
        // too would record it twice, so its children are captured one by one instead.
        static void CoverBelow(int child, Dictionary<int, Native.ProcessEntry> processes, Dictionary<int, List<int>> children,
            HashSet<int> withSound, Dictionary<int, string> titles, HashSet<int> targets)
        {
            List<int> below = Members(child, processes, children, titles);
            if (below.Count == 0) return;
            if (!withSound.Contains(child)) Cover(child, processes, children, withSound, titles, targets);
            else foreach (int grandchild in below) Cover(grandchild, processes, children, withSound, titles, targets);
        }

        // The children that are part of the application. One with a window of its own is another program it opened.
        static List<int> Members(int parent, Dictionary<int, Native.ProcessEntry> processes, Dictionary<int, List<int>> children, Dictionary<int, string> titles)
        {
            List<int> result = new List<int>(), all;
            if (!children.TryGetValue(parent, out all)) return result;

            Native.ProcessEntry parentEntry;
            processes.TryGetValue(parent, out parentEntry);
            long parentStart = Native.StartTime(parent);
            foreach (int child in all)
            {
                bool sameProgram = parentEntry != null && string.Equals(processes[child].FileName, parentEntry.FileName, StringComparison.OrdinalIgnoreCase);
                if (titles.ContainsKey(child) && !sameProgram) continue;
                long start = Native.StartTime(child);
                if (start != 0 && start < parentStart) continue;        // the number was reused, not really its child
                result.Add(child);
            }
            return result;
        }
    }
}
