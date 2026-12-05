namespace ServiceLib.Services;

/// <summary>Presentation of existing connection owners; no networking or new lifecycle.</summary>
public enum TermitusConnectionState { Off, Connecting, On, Disconnecting, Error, NoConnection, NoAccess }

public static class TermitusConnectionPresentation
{
    public static TermitusConnectionState Resolve(bool requested, bool engineAlive, bool connecting,
        bool disconnecting, bool noConnection, bool noAccess, bool error)
    {
        if (disconnecting) return TermitusConnectionState.Disconnecting;
        if (noAccess) return TermitusConnectionState.NoAccess;
        if (noConnection) return TermitusConnectionState.NoConnection;
        if (error) return TermitusConnectionState.Error;
        if (connecting || requested && !engineAlive) return TermitusConnectionState.Connecting;
        return requested && engineAlive ? TermitusConnectionState.On : TermitusConnectionState.Off;
    }
}
