using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UdonMQTT
{
    /// <summary>
    /// One-shot waitable timer with ~1 ms resolution (CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, Windows 10 1803+)
    /// that does not raise the system-wide timer rate the way timeBeginPeriod does. Waitable together with other
    /// handles via WaitHandle.WaitAny. Falls back to a normal waitable timer on older systems.
    /// </summary>
    internal sealed class HighResolutionTimer : WaitHandle
    {
        const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
        const uint TIMER_ALL_ACCESS = 0x001F0003;

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string name, uint flags, uint access);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, bool resume);

        public HighResolutionTimer()
        {
            var handle = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
            if (handle.IsInvalid)
                handle = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS);
            if (handle.IsInvalid)
                throw new InvalidOperationException("CreateWaitableTimerEx failed: " + Marshal.GetLastWin32Error());
            SafeWaitHandle = handle;
        }

        /// <summary>Arms the timer to signal once after <paramref name="milliseconds"/>.</summary>
        public void Start(int milliseconds)
        {
            long due = -10_000L * milliseconds; // relative, 100 ns units
            SetWaitableTimer(SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
        }
    }
}
