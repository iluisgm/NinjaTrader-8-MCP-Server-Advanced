using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>Optional kill-on-close containment for OUR child and its descendants; never opens a foreign PID.</summary>
    internal sealed class JobObject : IDisposable
    {
        private IntPtr handle;
        public bool Assigned { get; private set; }
        [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
        {
            public long ProcessTime, JobTime; public uint Flags; public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcesses; public UIntPtr Affinity; public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] private struct Limits
        {
            public BasicLimits Basic; public IoCounters Io; public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref Limits info, uint length);
        [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr value);
        public JobObject(Process process)
        {
            try
            {
                handle = CreateJobObject(IntPtr.Zero, null);
                var limits = new Limits { Basic = new BasicLimits { Flags = 0x00002000 } };
                Assigned = handle != IntPtr.Zero && SetInformationJobObject(handle, 9, ref limits, (uint)Marshal.SizeOf(typeof(Limits))) && AssignProcessToJobObject(handle, process.Handle);
                if (!Assigned) Dispose();
            }
            catch { Dispose(); }
        }
        public void Dispose() { var value = Interlocked.Exchange(ref handle, IntPtr.Zero); if (value != IntPtr.Zero) CloseHandle(value); }
    }
}
