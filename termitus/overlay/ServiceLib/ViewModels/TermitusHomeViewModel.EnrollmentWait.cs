using ServiceLib.Services;

namespace ServiceLib.ViewModels;

public partial class TermitusHomeViewModel
{
    [Reactive] public partial bool EnrollmentWaiting { get; set; }
    [Reactive] public partial string SubscriptionActionText { get; set; } = string.Empty;
    public ReactiveCommand<RxVoid, RxVoid> EnrollmentCancelCmd { get; private set; } = null!;
    private CancellationTokenSource? _enrollmentPendingCts;
    private Task? _enrollmentPendingTask;
    private long _enrollmentIntentVersion;

    private void InitEnrollmentAutomation()
    {
        this.WhenAnyValue(x => x.SubscriptionInput).Subscribe(input =>
            SubscriptionActionText = TermitusClientIdentity.IsFeed(input?.Trim()) ? Loc.Connect : Loc.ImportButton);
        EnrollmentCancelCmd = ReactiveCommand.Create(CancelEnrollmentPending);
    }

    private void CancelEnrollmentPending()
    {
        Interlocked.Increment(ref _enrollmentIntentVersion);
        var pending = _enrollmentPendingCts != null;
        try { _enrollmentPendingCts?.Cancel(); } catch (ObjectDisposedException) { }
        OnUi(() =>
        {
            EnrollmentWaiting = false;
            if (pending) { EnrollmentStatus = Loc.EnrollmentWaitCancelled; FirstRunStatus = EnrollmentStatus; EnrollmentCanRetry = false; }
        });
    }

    private async Task StartEnrollmentConnectAsync(string url)
    {
        CancelEnrollmentPending();
        var version = Interlocked.Read(ref _enrollmentIntentVersion);
        var previous = _enrollmentPendingTask;
        if (previous != null) await previous; // The old HTTP import must finish; never overlap import writers.
        if (version != Interlocked.Read(ref _enrollmentIntentVersion) || _busy) return;
        var cts = new CancellationTokenSource();
        _enrollmentPendingCts = cts;
        _enrollmentPendingTask = RunEnrollmentConnectAsync(url, version, cts);
    }

    private async Task RunEnrollmentConnectAsync(string url, long version, CancellationTokenSource cts)
    {
        var epoch = Volatile.Read(ref _enrollmentEpoch);
        DateTimeOffset? deadline = null;
        bool SameIntent() => ReferenceEquals(_enrollmentPendingCts, cts) && !cts.IsCancellationRequested && !_loggingOut
            && Interlocked.Read(ref _enrollmentIntentVersion) == version && Volatile.Read(ref _enrollmentEpoch) == epoch;
        bool Owns() => SameIntent() && (deadline == null || DateTimeOffset.UtcNow < deadline);
        try
        {
            var original = await CurrentSubAsync();
            var originalIndex = _config.IndexId;
            async Task<TermitusEnrollmentAttempt> Import(bool requireHandoff, CancellationToken token)
            {
                if (!Owns() || token.IsCancellationRequested) return new(false);
                using var capture = TermitusEnrollment.BeginCapture(url, isCurrentOwner: Owns, requireDeviceHandoff: requireHandoff);
                var imported = await ImportUrlAsync(url, enrollmentOwner: Owns, preserveRunning: true);
                if (deadline != null && capture.State is { Kind: TermitusEnrollmentKind.Pending, ExpiresAt: { } earlier } && earlier < deadline)
                    deadline = earlier;
                return new(imported, capture.State);
            }
            var first = await Import(false, cts.Token);
            if (!Owns()) return;
            var imported = first.Imported;
            if (!imported && first.State is { Kind: TermitusEnrollmentKind.Pending } pending)
            {
                deadline = pending.ExpiresAt is { } expires && expires < DateTimeOffset.UtcNow.AddMinutes(10) ? expires : DateTimeOffset.UtcNow.AddMinutes(10);
                // A first empty group can be created by normal import; it is not a new account proof.
                var pendingOwner = await CurrentSubAsync();
                if (original != null && (pendingOwner?.Id != original.Id || pendingOwner.Url != original.Url)) return;
                if (original == null && pendingOwner != null && !TermitusDeviceFeedHandoff.SameSource(pendingOwner.Url, url)) return;
                OnUi(() => { EnrollmentWaiting = true; EnrollmentCanRetry = false; EnrollmentStatus = pending.Message(Loc.En) + " " + Loc.EnrollmentWaitingAutomatically; FirstRunStatus = EnrollmentStatus; });
                var outcome = await TermitusEnrollmentWait.WaitAsync(pending, async token =>
                {
                    var current = await CurrentSubAsync();
                    if (!Owns() || _config.IndexId != originalIndex || current?.Id != pendingOwner?.Id || current?.Url != pendingOwner?.Url)
                    { cts.Cancel(); return new(false); }
                    return await Import(true, token);
                }, Owns, Task.Delay, () => DateTimeOffset.UtcNow, cts.Token);
                imported = outcome == TermitusEnrollmentWaitOutcome.Imported;
                if (!imported && SameIntent() && (outcome == TermitusEnrollmentWaitOutcome.Expired || DateTimeOffset.UtcNow >= deadline))
                    OnUi(() => { EnrollmentStatus = new TermitusEnrollmentState(TermitusEnrollmentKind.Expired).Message(Loc.En); FirstRunStatus = EnrollmentStatus; EnrollmentCanRetry = false; });
            }
            if (!imported || !Owns() || _busy || IsServerRefreshing) return;
            // This is the original explicit Connect intent, never a timer-driven toggle of a working VPN.
            if (!_connected) await ConnectAsync();
            else if (_noConn || _interrupted) await ManualReconnectAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Logging.SaveLog($"{_tag}: enrollment wait failed ({ex.GetType().Name})"); }
        finally
        {
            if (ReferenceEquals(_enrollmentPendingCts, cts))
            {
                _enrollmentPendingCts = null;
                OnUi(() => EnrollmentWaiting = false);
            }
            cts.Dispose();
        }
    }

    private async Task EnrollmentAccountTickAsync()
    {
        if (!ShowAccount || !UiActive || !Acct2Manager || !AcctStrictAdmission || AcctEnrollmentBusy || _busy
            || Volatile.Read(ref _acct2Running) != 0) return;
        var sub = await CurrentSubAsync();
        var epoch = Volatile.Read(ref _enrollmentEpoch);
        if (sub != null && await OwnsEnrollmentAsync(sub, epoch)) await LoadEnrollmentRequestsAsync(sub, null, pendingOnly: true);
    }
}
