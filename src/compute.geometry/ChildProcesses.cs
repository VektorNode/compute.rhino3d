using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace compute.geometry
{
    // VEKTORNODE: SELVA FIX — end plug-in helper processes before the forced Windows exit.
    // TerminateProcess skips ProcessExit handlers, where a plug-in may end helpers it started
    // (a plug-in's Formlabs PreFormServer.exe outlived the child otherwise). Kill(true) cannot target a tree
    // that contains the caller, so each direct child's subtree is ended on its own. A local process
    // snapshot needs neither WMI nor a working COM apartment during teardown.
    static class ChildProcesses
    {
        internal static void TryKillSubtrees()
        {
            try
            {
                using var self = Process.GetCurrentProcess();
                var started = self.StartTime.ToUniversalTime();
                var beforeSnapshot = DateTime.UtcNow;
                foreach (var (id, _) in Snapshot())
                {
                    try
                    {
                        using var child = Process.GetProcessById(id);
                        // Pin the handle for the check and kill. Reject stale parent IDs
                        // and PIDs reused between the snapshot and opening the process.
                        _ = child.SafeHandle;
                        var created = child.StartTime.ToUniversalTime();
                        if (created >= started && created <= beforeSnapshot && !child.HasExited)
                            child.Kill(entireProcessTree: true);
                    }
                    catch (Exception) { } // Already gone or inaccessible. Continue with the others.
                }
            }
            catch (Exception) { } // Snapshot failure must not prevent self-termination.
        }

        internal static IEnumerable<(int Id, string Name)> Snapshot()
        {
            const uint TH32CS_SNAPPROCESS = 2;
            const int ERROR_NO_MORE_FILES = 18;
            using var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
            for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            {
                if (entry.ParentId == Environment.ProcessId)
                    yield return (entry.Id, entry.Name);
            }
            int error = Marshal.GetLastWin32Error();
            if (error != ERROR_NO_MORE_FILES)
                throw new Win32Exception(error);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ProcessEntry
        {
            public int Size, Usage, Id;
            public UIntPtr DefaultHeap;
            public int ModuleId, Threads, ParentId, Priority, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string Name;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    }
}
