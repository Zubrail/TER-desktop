// Also embedded verbatim in the per-user NSIS preflight; keep C#5 syntax for Windows PowerShell5.1.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace TerInstall
{
#if NET5_0_OR_GREATER
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
#endif
    public static class ProcessIdentity
    {
        [DllImport("kernel32.dll", SetLastError=true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError=true)] private static extern bool GetTokenInformation(IntPtr token, int type, IntPtr data, int length, out int needed);

        public static string BlockingCurrentUserProcess()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var self = Process.GetCurrentProcess())
            {
            var sid = identity.User.Value;
            foreach (var name in new[] { "TER", "v2rayN" })
            foreach (var process in Process.GetProcessesByName(name))
            using (process)
            {
                if (process.Id == self.Id) continue;
                var handle = OpenProcess(0x1000, false, process.Id); // query-only, never terminate/inject
                if (handle == IntPtr.Zero)
                {
                    try { if (process.HasExited) continue; if (process.SessionId == self.SessionId) throw new IOException("Cannot inspect running TER process"); }
                    catch (InvalidOperationException) { continue; }
                    continue; // unrelated inaccessible sessions are not assumed to be this user
                }
                try
                {
                    var buffer = new StringBuilder(32768); int length = buffer.Capacity;
                    var hasPath = QueryFullProcessImageName(handle, 0, buffer, ref length);
                    var path = hasPath ? buffer.ToString() : null;
                    string owner = null;
                    IntPtr token;
                    if (OpenProcessToken(handle, 8, out token))
                    {
                        try
                        {
                            int needed; GetTokenInformation(token, 1, IntPtr.Zero, 0, out needed);
                            var data = Marshal.AllocHGlobal(needed);
                            try { if (GetTokenInformation(token, 1, data, needed, out needed)) owner = new SecurityIdentifier(Marshal.ReadIntPtr(data)).Value; }
                            finally { Marshal.FreeHGlobal(data); }
                        }
                        finally { CloseHandle(token); }
                    }
                    if (owner != sid)
                    {
                        if (owner == null && (process.SessionId == self.SessionId || (path != null && path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))))
                            throw new IOException("Cannot inspect current-user TER process owner");
                        continue;
                    }
                    if (!hasPath) throw new IOException("Cannot inspect current-user TER image path");
                    var product = FileVersionInfo.GetVersionInfo(path).ProductName;
                    if (String.Equals(product, "v2rayN", StringComparison.OrdinalIgnoreCase) || String.Equals(product, "TER", StringComparison.OrdinalIgnoreCase)) return path;
                }
                finally { CloseHandle(handle); }
            }
            return null;
            }
        }
    }
}
