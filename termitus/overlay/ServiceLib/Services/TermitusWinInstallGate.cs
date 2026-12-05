using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ServiceLib.Services;

/// <summary>Per-user, cross-session serialization of Windows program replacement.</summary>
public static class TermitusWinInstallGate
{
    private static Mutex? _appPresence;
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string Sid
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? throw new IOException("Windows user identity unavailable");
        }
    }
    public static string GateName(string sid) => @"Global\TER-Installer-" + sid;
    private static string PresenceName(string sid) => @"Global\TER-App-" + sid;

    public static IDisposable? TryEnterNamed(string name, int waitMilliseconds = 0)
    {
        var mutex = new Mutex(false, name);
        try
        {
            bool entered;
            try { entered = mutex.WaitOne(waitMilliseconds); }
            catch (AbandonedMutexException) { entered = true; }
            if (entered) return new Lease(mutex);
            mutex.Dispose();
            return null;
        }
        catch { mutex.Dispose(); throw; }
    }

    public static IDisposable? TryEnterUpdate()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var sid = Sid;
        var lease = TryEnterNamed(GateName(sid));
        if (lease == null) return null;
        try
        {
            if (Mutex.TryOpenExisting(PresenceName(sid), out var running))
            {
                running.Dispose(); lease.Dispose(); return null;
            }
            if (TerInstall.ProcessIdentity.BlockingCurrentUserProcess() != null)
            {
                lease.Dispose(); return null;
            }
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    public static Mutex? TryCreatePresenceNamed(string name, bool allowExisting)
    {
        var presence = new Mutex(false, name, out var created);
        if (created || allowExisting) return presence;
        presence.Dispose();
        return null;
    }

    public static bool RegisterApp(bool restartAsAdministrator = false)
    {
        if (!OperatingSystem.IsWindows() || TermitusTestHooks.IsTestInstance) return true;
        try
        {
            var sid = Sid;
            using var lease = TryEnterNamed(GateName(sid), 5000);
            if (lease == null) throw new IOException("TER installation in progress");
            // Presence is created while holding the same gate the installer owns.
            // Keep the handle alive for the process; no background watcher exists.
            if (_appPresence == null)
            {
                var presence = TryCreatePresenceNamed(PresenceName(sid), restartAsAdministrator);
                if (presence == null)
                {
                    MessageBoxW(IntPtr.Zero, "TER is already running from another folder. Close that copy before opening this one.", "TER", 0x30);
                    return false;
                }
                _appPresence = presence;
            }
            return true;
        }
        catch
        {
            MessageBoxW(IntPtr.Zero, "TER is being installed or updated. Close the installer and open TER again.", "TER", 0x30);
            return false;
        }
    }

    private sealed class Lease(Mutex mutex) : IDisposable
    {
        private Mutex? _mutex = mutex;
        public void Dispose()
        {
            var owned = Interlocked.Exchange(ref _mutex, null);
            if (owned == null) return;
            try { owned.ReleaseMutex(); } finally { owned.Dispose(); }
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint flags);
}
