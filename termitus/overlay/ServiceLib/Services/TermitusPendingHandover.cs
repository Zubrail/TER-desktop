namespace ServiceLib.Services;

/// <summary>Restart recovery, protected like subscription credentials. Never include in diagnostics.</summary>
public sealed record TermitusPendingHandover(string Code, string BotUrl, DateTimeOffset Deadline,
    TimeSpan PollInterval, string Verifier, string OriginalSubId, string OriginalIndexId,
    string? SubscriptionUrl = null, TermitusTrialHandover? Handover = null, bool TrialAttached = false, string? TrialNote = null, string TrialIdentity = "")
{
    public override string ToString() => "TermitusPendingHandover { secrets redacted }";
    [JsonIgnore]
    public TermitusLoginSession Session => new(Code, BotUrl, Deadline, PollInterval)
        { PollVerifier = Verifier, TrialHandover = true };
}

public static class TermitusHandoverStore
{
    public static string Identity(string trialCode)
        => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(trialCode)));
    private const string FileName = "ter-pending-handover.txt";
    private static readonly object Gate = new();
    public static TermitusPendingHandover? Load()
    {
        lock (Gate)
        {
            try
            {
                var path = Utils.GetConfigPath(FileName);
                if (!File.Exists(path) || new FileInfo(path).Length > 32768) return null;
                var plain = TermitusSecretStore.Reveal(File.ReadAllText(path));
                var value = JsonSerializer.Deserialize<TermitusPendingHandover>(plain ?? "null");
                if (value == null || TermitusLogin.ToProtectedSession(new(value.Code, value.BotUrl, 300, 3, true, true),
                        DateTimeOffset.UtcNow, value.Verifier) == null
                    || value.PollInterval < TimeSpan.FromSeconds(1) || value.PollInterval > TimeSpan.FromSeconds(15)
                    || string.IsNullOrEmpty(value.OriginalSubId)
                    || (value.SubscriptionUrl != null && !TermitusLogin.IsAcceptableSubscriptionUrl(value.SubscriptionUrl))) return null;
                return value;
            }
            catch { return null; } // Leave unreadable credentials untouched; never log their contents.
        }
    }

    /// <summary>A new login must not open Telegram if its proof cannot be protected on Windows.</summary>
    public static string EncodePending(TermitusPendingHandover value, string? current, bool requireProtection)
    {
        var stored = TermitusSecretStore.Conceal(current, JsonSerializer.Serialize(value))
            ?? throw new IOException("Handover storage unavailable");
        if (requireProtection && !TermitusSecretStore.IsProtected(stored))
            throw new IOException("Handover secret protection unavailable");
        return stored;
    }

    public static void Save(TermitusPendingHandover value)
    {
        lock (Gate)
        {
            var path = Utils.GetConfigPath(FileName);
            var current = File.Exists(path) ? File.ReadAllText(path) : null;
            var stored = EncodePending(value, current, OperatingSystem.IsWindows());
            var temporary = path + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            using (var writer = new StreamWriter(stream)) { writer.Write(stored); writer.Flush(); stream.Flush(true); }
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, path, true);
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            var path = Utils.GetConfigPath(FileName);
            if (File.Exists(path)) { TermitusSecretStore.Forget(File.ReadAllText(path)); File.Delete(path); }
        }
    }
}
