using System.Collections.ObjectModel;
using ServiceLib.Services;

namespace ServiceLib.ViewModels;

public sealed record TermitusEnrollmentRow(int Id, string Name, string Cost, string AllowText, bool CanApprove);

public partial class TermitusHomeViewModel
{
    [Reactive] public partial bool AcctStrictAdmission { get; set; }
    [Reactive] public partial bool AcctEnrollmentLoading { get; set; }
    [Reactive] public partial bool AcctEnrollmentError { get; set; }
    [Reactive] public partial bool AcctEnrollmentBusy { get; set; }
    [Reactive] public partial bool AcctEnrollmentEmpty { get; set; }
    [Reactive] public partial bool AcctCanConfirmPrimary { get; set; }
    [Reactive] public partial bool AcctSheetEnrollment { get; set; }
    [Reactive] public partial string AcctEnrollmentConfirmText { get; set; } = string.Empty;
    [Reactive] public partial string EnrollmentStatus { get; set; } = string.Empty;
    [Reactive] public partial bool HasEnrollmentStatus { get; set; }
    [Reactive] public partial bool EnrollmentCanRetry { get; set; }
    public ObservableCollection<TermitusEnrollmentRow> AcctEnrollmentRequests { get; } = [];
    public ReactiveCommand<int, RxVoid> AcctEnrollmentAllowCmd { get; private set; } = null!;
    public ReactiveCommand<int, RxVoid> AcctEnrollmentDenyCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> AcctConfirmPrimaryCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> EnrollmentRetryCmd { get; private set; } = null!;

    private string? _enrollmentOwnerId, _enrollmentOwnerUrl, _enrollmentRetryUrl, _enrollmentRetryIndex;
    private int _enrollmentEpoch;
    private int _enrollmentDecisionRunning;
    private IReadOnlyList<TermitusEnrollmentRequest> _enrollmentRequests = [];
    private sealed record EnrollmentDecision(string SubId, string Url, int Epoch, TermitusEnrollmentRequest Request, bool Approve);
    private EnrollmentDecision? _enrollmentDecision;

    private void InitEnrollment()
    {
        InitEnrollmentAutomation();
        AcctEnrollmentAllowCmd = ReactiveCommand.CreateFromTask<int>(id => Bg(() => AskEnrollmentAsync(id, true)));
        AcctEnrollmentDenyCmd = ReactiveCommand.CreateFromTask<int>(id => Bg(() => AskEnrollmentAsync(id, false)));
        AcctConfirmPrimaryCmd = ReactiveCommand.CreateFromTask(() => Bg(ConfirmExistingPrimaryAsync));
        EnrollmentRetryCmd = ReactiveCommand.CreateFromTask(() => Bg(async () =>
        {
            if (_busy || !EnrollmentCanRetry || _enrollmentRetryUrl == null || _config.IndexId != _enrollmentRetryIndex) return;
            await ImportUrlAsync(_enrollmentRetryUrl);
        }));
    }

    private void ResetEnrollmentRequests()
    {
        Interlocked.Increment(ref _enrollmentEpoch);
        _enrollmentOwnerId = _enrollmentOwnerUrl = null;
        _enrollmentRequests = [];
        _enrollmentDecision = null;
        OnUi(() =>
        {
            AcctStrictAdmission = AcctEnrollmentLoading = AcctEnrollmentBusy = AcctEnrollmentError = AcctEnrollmentEmpty = AcctCanConfirmPrimary = false;
            AcctEnrollmentRequests.Clear();
            if (_acctSheet is Acct2Sheet.EnrollmentApprove or Acct2Sheet.EnrollmentDeny)
            {
                AcctSheetBusy = false;
                CloseAcctSheet();
            }
        });
    }

    private void BindEnrollmentOwner(SubItem sub)
    {
        if (_enrollmentOwnerId == sub.Id && _enrollmentOwnerUrl == sub.Url) return;
        ResetEnrollmentRequests();
        _enrollmentOwnerId = sub.Id;
        _enrollmentOwnerUrl = sub.Url;
    }

    private async Task<bool> OwnsEnrollmentAsync(SubItem sub, int epoch)
    {
        var current = await CurrentSubAsync();
        return epoch == Volatile.Read(ref _enrollmentEpoch) && current != null && current.Id == sub.Id && current.Url == sub.Url
            && _enrollmentOwnerId == sub.Id && _enrollmentOwnerUrl == sub.Url;
    }

    private int _enrollmentListRunning;
    private async Task LoadEnrollmentRequestsAsync(SubItem sub, string? devicesJson, bool pendingOnly = false)
    {
        if (Interlocked.CompareExchange(ref _enrollmentListRunning, 1, 0) != 0) return;
        try { await LoadEnrollmentRequestsCoreAsync(sub, devicesJson, pendingOnly); }
        finally { Volatile.Write(ref _enrollmentListRunning, 0); }
    }

    private async Task LoadEnrollmentRequestsCoreAsync(SubItem sub, string? devicesJson, bool pendingOnly)
    {
        var current = await CurrentSubAsync();
        if (current == null || current.Id != sub.Id || current.Url != sub.Url) return;
        if (!pendingOnly) BindEnrollmentOwner(sub);
        var epoch = _enrollmentEpoch;
        var strict = pendingOnly ? AcctStrictAdmission : TermitusAccountApi.ParseStrictAdmission(devicesJson) == true;
        if (!await OwnsEnrollmentAsync(sub, epoch)) return;
        OnUi(() =>
        {
            if (_enrollmentEpoch != epoch) return;
            AcctStrictAdmission = strict;
            if (!pendingOnly) AcctCanConfirmPrimary = TermitusAccountApi.ExistingManagerProof(sub.Url, devicesJson) != null;
            AcctEnrollmentLoading = strict;
            AcctEnrollmentEmpty = false;
            AcctEnrollmentError = false;
        });
        if (!strict)
        {
            _enrollmentRequests = [];
            OnUi(AcctEnrollmentRequests.Clear);
            return;
        }
        int? port = _connected ? AppManager.Instance.GetLocalPort(EInboundProtocol.socks) : null;
        try
        {
            var response = await TermitusAccountApi.GetEnrollmentRequestsAsync(sub, port, CancellationToken.None);
            if (!await OwnsEnrollmentAsync(sub, epoch)) return;
            if (response.Kind == TermitusAcctKind.NotManager)
            {
                ResetEnrollmentRequests();
                OnUi(() => { Acct2Manager = false; Acct2Guest = true; });
                return;
            }
            var parsed = response.Kind == TermitusAcctKind.Ok ? TermitusAccountApi.ParseEnrollmentRequests(response.Body) : null;
            if (parsed is not { StrictAdmission: true })
            {
                OnUi(() => { if (_enrollmentEpoch == epoch) AcctEnrollmentError = true; });
                return;
            }
            var requests = parsed.Requests.Where(r => r.State == "pending").ToArray();
            var now = DateTimeOffset.UtcNow;
            var rows = requests.Select(r => new TermitusEnrollmentRow(r.Id, r.DeviceName,
                r.SuggestedCost == 0 ? Loc.EnrollmentIncluded : Loc.EnrollmentCost50,
                r.SuggestedCost == 0 ? Loc.EnrollmentAllowFree : Loc.EnrollmentAllow50,
                r.CanApprove && r.ExpiresAt > now)).ToArray();
            OnUi(() =>
            {
                if (_enrollmentEpoch != epoch) return;
                _enrollmentRequests = requests;
                TermitusCollections.SyncReplace(AcctEnrollmentRequests, rows, r => r.Id);
                AcctEnrollmentEmpty = rows.Length == 0;
                AcctEnrollmentError = false;
            });
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: enrollment list failed ({ex.GetType().Name})");
            if (await OwnsEnrollmentAsync(sub, epoch)) OnUi(() => AcctEnrollmentError = true);
        }
        finally
        {
            OnUi(() => { if (_enrollmentEpoch == epoch) AcctEnrollmentLoading = false; });
        }
    }

    private async Task AskEnrollmentAsync(int id, bool approve)
    {
        if (!Acct2Manager || !AcctStrictAdmission || AcctEnrollmentBusy || AcctEnrollmentLoading || AcctEnrollmentError) return;
        var request = _enrollmentRequests.FirstOrDefault(r => r.Id == id && r.State == "pending");
        if (request == null || request.ExpiresAt <= DateTimeOffset.UtcNow || approve && !request.CanApprove) return;
        var sub = await CurrentSubAsync();
        var epoch = _enrollmentEpoch;
        if (sub == null || !await OwnsEnrollmentAsync(sub, epoch)) return;
        _enrollmentDecision = new(sub.Id, sub.Url, epoch, request, approve);
        OnUi(() =>
        {
            AcctEnrollmentConfirmText = approve ? request.SuggestedCost == 0 ? Loc.EnrollmentAllowFree : Loc.EnrollmentAllow50 : Loc.EnrollmentDeny;
            OpenAcctSheet(approve ? Acct2Sheet.EnrollmentApprove : Acct2Sheet.EnrollmentDeny, Loc.EnrollmentRequestsTitle,
                Loc.EnrollmentDecisionBody(request.DeviceName, approve, request.SuggestedCost));
        });
    }

    private async Task DecideEnrollmentAsync()
    {
        var decision = _enrollmentDecision;
        if (decision == null || AcctEnrollmentBusy || !Acct2Manager || !AcctStrictAdmission) return;
        var sub = await CurrentSubAsync();
        if (sub == null || sub.Id != decision.SubId || sub.Url != decision.Url || !await OwnsEnrollmentAsync(sub, decision.Epoch)) return;
        if (decision.Request.ExpiresAt <= DateTimeOffset.UtcNow) { SheetError(Loc.EnrollmentExpired); return; }
        if (Interlocked.CompareExchange(ref _enrollmentDecisionRunning, 1, 0) != 0) return;
        int? port = _connected ? AppManager.Instance.GetLocalPort(EInboundProtocol.socks) : null;
        try
        {
            OnUi(() => AcctEnrollmentBusy = true);
            SheetBusy();
            var response = decision.Approve
                ? await TermitusAccountApi.ApproveEnrollmentAsync(sub, decision.Request.Id, decision.Request.SuggestedCost, decision.Request.DeviceName, port, CancellationToken.None)
                : await TermitusAccountApi.DenyEnrollmentAsync(sub, decision.Request.Id, port, CancellationToken.None);
            if (!await OwnsEnrollmentAsync(sub, decision.Epoch)) return;
            if (response.Kind == TermitusAcctKind.NotManager)
            {
                ResetEnrollmentRequests();
                OnUi(() => { Acct2Manager = false; Acct2Guest = true; });
                return;
            }
            var confirmed = response.Kind == TermitusAcctKind.Ok
                && TermitusAccountApi.EnrollmentDecisionConfirmed(response.Body, decision.Request.Id, decision.Approve);
            var message = confirmed ? decision.Approve ? Loc.EnrollmentApproved : Loc.EnrollmentDenied
                : TermitusAccountApi.EnrollmentReason(response.Body) switch
                {
                    "enrollment_price_changed" => Loc.EnrollmentPriceChanged,
                    "device_limit_reached" => Loc.DeviceLimitReached,
                    "enrollment_expired" or "enrollment_denied" => Loc.EnrollmentExpired,
                    _ => Loc.EnrollmentDecisionUnknown
                };
            OnUi(() =>
            {
                if (_enrollmentEpoch != decision.Epoch) return;
                AcctSheetBusy = false;
                CloseAcctSheet();
                NoticeManager.Instance.Enqueue(message);
            });
            // Read-only refresh resolves lost acknowledgements. Never repeat a POST automatically.
            var devices = await TermitusAccountApi.GetDevicesAsync(sub, port, CancellationToken.None);
            if (await OwnsEnrollmentAsync(sub, decision.Epoch) && devices.Kind == TermitusAcctKind.Ok)
                await LoadEnrollmentRequestsAsync(sub, devices.Body);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: enrollment decision failed ({ex.GetType().Name})");
            if (await OwnsEnrollmentAsync(sub, decision.Epoch)) SheetError(Loc.EnrollmentDecisionUnknown);
        }
        finally
        {
            Volatile.Write(ref _enrollmentDecisionRunning, 0);
            OnUi(() => { if (_enrollmentEpoch == decision.Epoch) { AcctEnrollmentBusy = false; AcctSheetBusy = false; } });
        }
    }

    private async Task ConfirmExistingPrimaryAsync()
    {
        if (_busy || !Acct2Manager || !AcctCanConfirmPrimary) return;
        var sub = await CurrentSubAsync();
        var epoch = _enrollmentEpoch;
        if (sub == null || !await OwnsEnrollmentAsync(sub, epoch)) return;
        int? port = _connected ? AppManager.Instance.GetLocalPort(EInboundProtocol.socks) : null;
        var devices = await TermitusAccountApi.GetDevicesAsync(sub, port, CancellationToken.None);
        if (!await OwnsEnrollmentAsync(sub, epoch) || devices.Kind != TermitusAcctKind.Ok) return;
        var token = TermitusAccountApi.ExistingManagerProof(sub.Url, devices.Body);
        if (token == null) return; // No guest, base, stale or foreign proof becomes a fresh primary.
        await LoginWithTelegramAsync(token);
    }

    private void ShowEnrollment(TermitusEnrollmentState state, string url, string ownerIndex)
    {
        if (_config.IndexId != ownerIndex) return;
        _enrollmentRetryUrl = url;
        _enrollmentRetryIndex = ownerIndex;
        OnUi(() =>
        {
            EnrollmentStatus = state.Message(Loc.En) + (EnrollmentWaiting ? " " + Loc.EnrollmentWaitingAutomatically : string.Empty);
            HasEnrollmentStatus = true;
            EnrollmentCanRetry = !EnrollmentWaiting && state.Kind is (TermitusEnrollmentKind.Pending or TermitusEnrollmentKind.Limit or TermitusEnrollmentKind.Preparing);
            FirstRunStatus = EnrollmentStatus;
        });
    }
}
