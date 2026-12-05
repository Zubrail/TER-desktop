namespace ServiceLib.Services;

/// <summary>One send attempt and its explicit retries share an opaque operation ID.
/// Only a digest of the account URL and exact payload is kept; never log either.</summary>
public sealed class TermitusSupportRequestIdentity
{
    public string? RequestId { get; private set; }
    public string? Fingerprint { get; private set; }

    public string For(string accountUrl, string text)
    {
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(accountUrl + "\0" + text)));
        if (Fingerprint != digest || RequestId == null)
        {
            RequestId = Guid.NewGuid().ToString("N");
            Fingerprint = digest;
        }
        return RequestId;
    }

    public void Restore(string? requestId, string? fingerprint)
    {
        Clear();
        if (Guid.TryParseExact(requestId, "N", out _) && fingerprint?.Length == 64
            && fingerprint.All(Uri.IsHexDigit))
        {
            RequestId = requestId;
            Fingerprint = fingerprint;
        }
    }

    public void Clear() { RequestId = null; Fingerprint = null; }
}
