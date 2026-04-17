using System;
using System.Runtime.InteropServices;
using System.Text;

namespace UdonMQTT
{
    public static class FileInUseChecker
    {
        // ---- Restart Manager interop ----
        private const int CCH_RM_MAX_APP_NAME = 255;
        private const int CCH_RM_MAX_SVC_NAME = 63;

        [StructLayout(LayoutKind.Sequential)]
        private struct RM_UNIQUE_PROCESS
        {
            public int dwProcessId;
            public System.Runtime.InteropServices.ComTypes.FILETIME ProcessStartTime;
        }

        private enum RM_APP_TYPE
        {
            RmUnknownApp = 0, RmMainWindow = 1, RmOtherWindow = 2, RmService = 3,
            RmExplorer = 4, RmConsole = 5, RmCritical = 1000
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RM_PROCESS_INFO
        {
            public RM_UNIQUE_PROCESS Process;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_APP_NAME + 1)]
            public string strAppName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCH_RM_MAX_SVC_NAME + 1)]
            public string strServiceShortName;

            public RM_APP_TYPE ApplicationType;
            public uint AppStatus;
            public uint TSSessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bRestartable;
        }

        [Flags]
        private enum RM_REBOOT_REASON : uint
        {
            None = 0x0
        }

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint pSessionHandle, int dwSessionFlags, StringBuilder strSessionKey);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(
            uint dwSessionHandle,
            uint nFiles, string[] rgsFilenames,
            uint nApplications, IntPtr rgApplications,
            uint nServices, string[] rgsServiceNames);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmGetList(
            uint dwSessionHandle,
            out uint pnProcInfoNeeded,
            ref uint pnProcInfo,
            [In, Out] RM_PROCESS_INFO[] rgAffectedApps,
            out RM_REBOOT_REASON lpdwRebootReasons);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint dwSessionHandle);

        /// <summary>
        /// Returns true if one or more processes are using the file. Provides their PIDs and names.
        /// Does not open the file.
        /// </summary>
        public static bool TryGetLockingProcesses(string path, out (int Pid, string Name)[] holders)
        {
            holders = Array.Empty<(int, string)>();

            uint handle;
            var key = new StringBuilder(64);
            int rc = RmStartSession(out handle, 0, key);
            if (rc != 0) return false; // could throw if you prefer

            try
            {
                string[] resources = new[] { path };
                rc = RmRegisterResources(handle, (uint)resources.Length, resources, 0, IntPtr.Zero, 0, null);
                if (rc != 0) return false;

                uint needed;
                uint count = 0;
                RM_REBOOT_REASON reason;

                // First call to get the array size
                rc = RmGetList(handle, out needed, ref count, null, out reason);
                const int ERROR_MORE_DATA = 234;

                if (rc == ERROR_MORE_DATA && needed > 0)
                {
                    var infos = new RM_PROCESS_INFO[needed];
                    count = needed;
                    rc = RmGetList(handle, out needed, ref count, infos, out reason);
                    if (rc == 0)
                    {
                        var arr = new (int, string)[count];
                        for (int i = 0; i < count; i++)
                            arr[i] = (infos[i].Process.dwProcessId,
                                    string.IsNullOrWhiteSpace(infos[i].strAppName) ? "(unknown)" : infos[i].strAppName);
                        holders = arr;
                        return holders.Length > 0;
                    }
                }
                else if (rc == 0)
                {
                    // No processes
                    return false;
                }

                return false;
            }
            finally
            {
                RmEndSession(handle);
            }
        }
    }
}
