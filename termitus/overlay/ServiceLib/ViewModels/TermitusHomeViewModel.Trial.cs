using ServiceLib.Services;

namespace ServiceLib.ViewModels;

/// <summary>
/// 0.6.5: «Попробовать бесплатно — 2 дня» on the first-run screen (POST /app/trial, see TermitusTrial), the trial card
/// (gift code + «Привязать к Telegram») and the prominent «Пригласить друга» row on Home (sheet with a big QR of the
/// referral link; same Friends API / state as Account 2.0).
/// </summary>
public partial class TermitusHomeViewModel
{
    // Trial
    [Reactive] public partial bool TrialAvailable { get; set; }
    [Reactive] public partial bool TrialConsent { get; set; }
    [Reactive] public partial bool IsTrialStarting { get; set; }
    [Reactive] public partial bool CanStartTrial { get; set; }
    [Reactive] public partial bool TrialRefused { get; set; }
    [Reactive] public partial string TrialRefusalText { get; set; }
    [Reactive] public partial bool HasTrial { get; set; }
    [Reactive] public partial string TrialLineText { get; set; }
    [Reactive] public partial string TrialCode { get; set; }
    [Reactive] public partial bool TrialBindBusy { get; set; }
    [Reactive] public partial string TrialBindStatus { get; set; }

    // Invite a friend
    [Reactive] public partial bool ShowInviteRow { get; set; }

    public ReactiveCommand<RxVoid, RxVoid> TrialStartCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> TrialBotCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> TrialBindCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> TrialBindCancelCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> TrialCopyCodeCmd { get; private set; } = null!;
    public ReactiveCommand<string, RxVoid> LegalOpenCmd { get; private set; } = null!;
    public ReactiveCommand<RxVoid, RxVoid> InviteOpenCmd { get; private set; } = null!;

    private int _inviteLoading;

    private void InitTrial()
    {
        TrialRefusalText = TrialLineText = TrialCode = TrialBindStatus = string.Empty;
        TrialAvailable = TermitusTrial.TrialPlatform() != null;

        TrialStartCmd = ReactiveCommand.CreateFromTask(() => Bg(StartTrialAsync));
        TrialBotCmd = ReactiveCommand.CreateFromTask(() =>
        {
            TermitusHttp.OpenUrl(TermitusTrial.BotUrl);
            return Task.CompletedTask;
        });
        // «Привязать к Telegram»: TER's normal Telegram login, with the stored trial code (the bot redeems it for that account).
        TrialBindCmd = ReactiveCommand.CreateFromTask(() => Bg(BindTrialAsync));
        TrialBindCancelCmd = ReactiveCommand.CreateFromTask(() =>
        {
            try
            {
                _loginCts?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // finished on its own
            }
            return Task.CompletedTask;
        });
        TrialCopyCodeCmd = ReactiveCommand.CreateFromTask(() =>
        {
            CopyToClipboard(TrialCode);
            return Task.CompletedTask;
        });
        LegalOpenCmd = ReactiveCommand.CreateFromTask<string>(kind =>
        {
            TermitusHttp.OpenUrl(TermitusTrial.LegalUrl(kind, Loc.En));
            return Task.CompletedTask;
        });
        InviteOpenCmd = ReactiveCommand.CreateFromTask(() => Bg(InviteOpenAsync));

        this.WhenAnyValue(x => x.TrialConsent, x => x.IsTrialStarting, x => x.IsLoginStarting, (c, s, l) => c && !s && !l)
            .Subscribe(v => CanStartTrial = v);
        LoadTrialState();
    }

    /// <summary>Settings -> card. The trial card stays after the end (it says so) until «Выйти».</summary>
    private void LoadTrialState()
    {
        var code = TermitusSettings.TrialCode;
        var info = TermitusTrial.DecodeInfo(TermitusSettings.TrialInfo);
        if (code.IsNullOrEmpty() || info == null)
        {
            HasTrial = false;
            TrialCode = TrialLineText = string.Empty;
            return;
        }
        TrialCode = code;
        TrialLineText = TermitusTrial.TrialLine(info.Value.Days, info.Value.Until, DateTimeOffset.UtcNow, Loc.En);
        HasTrial = true;
    }

    private void ClearTrialState()
    {
        TermitusSettings.TrialCode = string.Empty;
        TermitusSettings.TrialInfo = string.Empty;
        OnUi(() =>
        {
            HasTrial = false;
            TrialCode = TrialLineText = string.Empty;
            TrialRefused = false;
            TrialConsent = false;
            ShowInviteRow = false;
        });
    }

    /// <summary>What happens to the stored trial after the login answer: attached / unusable code = done with it; "error" keeps it for another try.</summary>
    public static bool ShouldClearTrial(bool attached, string? note) => attached || note is "code_unavailable" or "cooldown";

    /// <summary>The one line the user sees after the bind login.</summary>
    public static string BindResultLine(TermitusLocale loc, bool attached, string? note)
        => attached ? loc.TrialBindDone : note != null ? loc.TrialBindNote(note) : loc.TrialBindLoggedIn;

    private async Task BindTrialAsync()
    {
        var code = TermitusSettings.TrialCode;
        if (code.IsNullOrEmpty() || _busy || _loginCts != null || TrialBindBusy)
        {
            return;
        }
        using var cts = new CancellationTokenSource();
        _loginCts = cts;
        OnUi(() =>
        {
            TrialBindBusy = true;
            TrialBindStatus = Loc.TrialBindStarting;
        });
        try
        {
            var pending = TermitusHandoverStore.Load();
            if (pending != null && pending.TrialIdentity != TermitusHandoverStore.Identity(code))
            {
                TermitusHandoverStore.Clear();
                pending = null;
            }
            if (pending == null)
            {
                var original = await CurrentSubAsync();
                if (original == null) return;
                var start = await TermitusLogin.StartAsync(cts.Token, code, trialHandover: true);
                if (start.Session is not { TrialHandover: true } session)
                {
                    OnUi(() => TrialBindStatus = start.Kind == TermitusLoginStartKind.Offline ? Loc.LoginOffline : Loc.LoginUnavailable);
                    return; // Old servers remain live; never open a bot that cannot negotiate grace.
                }
                pending = new(session.Code, session.BotUrl, session.Deadline, session.PollInterval,
                    session.PollVerifier!, original.Id, _config.IndexId, TrialIdentity: TermitusHandoverStore.Identity(code));
                TermitusHandoverStore.Save(pending); // Persistence must succeed before Telegram opens.
            }
            // A pending operation belongs to an existing local trial, never a later account.
            if (!(await AppManager.Instance.SubItems()).Any(s => s.Id == pending.OriginalSubId))
            {
                OnUi(() => TrialBindStatus = Loc.LoginFailed);
                return;
            }
            if (pending.SubscriptionUrl == null)
            {
                // Local countdown expiry is not evidence that an approved login
                // vanished. Recover once with the ORIGINAL proof after restart;
                // never silently mint another device on an ambiguous timeout.
                var localExpired = pending.Session.IsExpired(DateTimeOffset.UtcNow);
                TermitusPollOutcome outcome;
                if (localExpired)
                    outcome = await TermitusLogin.PollAsync(pending.Session, cts.Token);
                else
                {
                    TermitusHttp.OpenUrl(pending.BotUrl);
                    OnUi(() => TrialBindStatus = Loc.TrialBindWaiting);
                    outcome = await TermitusLogin.WaitForConfirmationAsync(pending.Session,
                        ct => TermitusLogin.PollAsync(pending.Session, ct), Task.Delay,
                        () => DateTimeOffset.UtcNow, cts.Token);
                }
                if (localExpired && outcome.Kind is (TermitusPollKind.Expired or TermitusPollKind.Declined or TermitusPollKind.Used))
                    TermitusHandoverStore.Clear();
                if (outcome.Kind != TermitusPollKind.Ok || outcome.SubscriptionUrl == null
                    || (outcome.TrialAttached && outcome.TrialHandover?.State is not ("pending" or "completed")))
                {
                    OnUi(() => TrialBindStatus = Loc.LoginFailed);
                    return;
                }
                cts.Token.ThrowIfCancellationRequested();
                pending = pending with { SubscriptionUrl = outcome.SubscriptionUrl, Handover = outcome.TrialHandover,
                    TrialAttached = outcome.TrialAttached, TrialNote = outcome.TrialNote };
                TermitusHandoverStore.Save(pending);
            }
            _main.StatusBarViewModel.ShowHideWindowRequested.Publish(true);
            OnUi(() => TrialBindStatus = Loc.Importing);
            // No old subscription is removed, even after success. Grace/expiry is server-owned.
            SetBusy(true);
            var target = await TermitusTargetImport.StageAsync(_config, pending.SubscriptionUrl!, _connected,
                TermitusLogin.EmptySubscriptionRetries, wait => Task.Delay(wait, cts.Token), reuseStagedTarget: true);
            cts.Token.ThrowIfCancellationRequested();
            if (target.Count == 0)
            {
                OnUi(() => TrialBindStatus = Loc.ImportNoServers);
                return;
            }
            // Existing real-delay tests use a separate test core; the old live
            // tunnel remains up while we choose a replacement that answers.
            await TestAllAsync();
            cts.Token.ThrowIfCancellationRequested();
            var chosen = target.Where(p => _delays.TryGetValue(p.IndexId, out var ms) && ms > 0)
                .OrderBy(p => _delays[p.IndexId]).FirstOrDefault();
            if (chosen == null)
            {
                OnUi(() => TrialBindStatus = Loc.NoServerResponds);
                return;
            }
            var oldIndex = pending.OriginalIndexId.IsNotEmpty()
                && await AppManager.Instance.GetProfileItem(pending.OriginalIndexId) != null
                ? pending.OriginalIndexId : _config.IndexId;
            var wasConnected = _connected;
            try
            {
                await ConfigHandler.SetDefaultServerIndex(_config, chosen.IndexId);
                // A negotiated handover must prove the NEW core can pass traffic before ACK.
                // An idle client requires the ordinary explicit Connect action. Do not
                // use its global auto-picker here: it could select the old trial again.
                if (!wasConnected)
                {
                    OnUi(() => TrialBindStatus = Loc.TapToConnect);
                    return;
                }
                await _main.Reload();
                await Task.Delay(500, cts.Token);
                var core = CoreManager.Instance;
                var running = core.TermitusCoreRunFor(chosen.IndexId);
                if (!_connected || _config.IndexId != chosen.IndexId || running == null
                    || !await ProbeTunnelAsync() || !_connected || _config.IndexId != chosen.IndexId
                    || !core.TermitusCoreRunMatches(chosen.IndexId, running.Value))
                    throw new InvalidOperationException("Replacement tunnel unavailable");
            }
            catch
            {
                await ConfigHandler.SetDefaultServerIndex(_config, oldIndex);
                if (wasConnected && _connected) await _main.Reload();
                else await DisconnectAsync();
                throw;
            }
            await CompleteApprovedHandoverAsync(pending, cts.Token);
        }
        catch (OperationCanceledException) { OnUi(() => TrialBindStatus = string.Empty); }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: trial handover failed ({ex.GetType().Name})");
            OnUi(() => TrialBindStatus = Loc.LoginFailed);
        }
        finally
        {
            _loginCts = null;
            SetBusy(false);
            OnUi(() => TrialBindBusy = false);
            await RefreshStateAsync();
        }
    }

    // Only the ordinary explicit Connect path calls this. It never imports, opens
    // Telegram, creates a new login, or restarts a core.
    private async Task ResumeApprovedHandoverAfterConnectAsync()
    {
        if (_loginCts != null || TrialBindBusy) return;
        var pending = TermitusHandoverStore.Load();
        if (pending?.SubscriptionUrl == null || (pending.TrialAttached && pending.Handover?.State is not ("pending" or "completed"))
            || string.IsNullOrEmpty(TermitusSettings.TrialCode)
            || pending.TrialIdentity != TermitusHandoverStore.Identity(TermitusSettings.TrialCode)) return;
        var subs = await AppManager.Instance.SubItems();
        if (!subs.Any(s => s.Id == pending.OriginalSubId)) return;
        var target = subs.FirstOrDefault(s => s.Url == pending.SubscriptionUrl);
        var selected = await AppManager.Instance.GetProfileItem(_config.IndexId);
        if (!TermitusHandoverResume.Eligible(pending, TermitusSettings.TrialCode,
                subs.Any(s => s.Id == pending.OriginalSubId), target?.Id, target?.Url, selected?.Subid)) return;
        var core = CoreManager.Instance;
        var id = selected.IndexId;
        var run = core.TermitusCoreRunFor(id);
        if (!_connected || run == null) return;
        using var cts = new CancellationTokenSource();
        _loginCts = cts;
        SetBusy(true);
        OnUi(() => TrialBindBusy = true);
        try
        {
            if (!await ProbeTunnelAsync() || !_connected || _config.IndexId != id
                || !core.TermitusCoreRunMatches(id, run.Value)) return;
            // Re-read durable approval and ownership after the network probe.
            var current = TermitusHandoverStore.Load();
            var now = await AppManager.Instance.GetProfileItem(id);
            var owner = (await AppManager.Instance.SubItems()).FirstOrDefault(s => s.Id == target.Id);
            if (current != pending || !TermitusHandoverResume.Eligible(current, TermitusSettings.TrialCode,
                (await AppManager.Instance.SubItems()).Any(s => s.Id == pending.OriginalSubId),
                owner?.Id, owner?.Url, now?.Subid) || !_connected || _config.IndexId != id
                || !core.TermitusCoreRunMatches(id, run.Value)) return;
            await CompleteApprovedHandoverAsync(pending, cts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: pending handover resume failed ({ex.GetType().Name})");
            OnUi(() => TrialBindStatus = Loc.LoginOffline);
        }
        finally
        {
            _loginCts = null;
            SetBusy(false);
            OnUi(() => TrialBindBusy = false);
        }
    }

    private async Task CompleteApprovedHandoverAsync(TermitusPendingHandover pending, CancellationToken token)
    {
            // Errors / lost ACK responses preserve proof, replacement, and cached old profiles.
            var id = _config.IndexId;
            var core = CoreManager.Instance;
            var generation = core.TermitusCoreRunFor(id);
            var acknowledgement = await TermitusHandoverResume.AcknowledgeCurrentAsync(
                () => pending.TrialAttached ? TermitusLogin.AcknowledgeAsync(pending.Session, token)
                    : Task.FromResult(TermitusHandoverAck.Completed), async () =>
                {
                    var subs = await AppManager.Instance.SubItems();
                    var owner = subs.FirstOrDefault(s => s.Url == pending.SubscriptionUrl);
                    var profile = await AppManager.Instance.GetProfileItem(id);
                    return TermitusHandoverStore.Load() == pending
                        && TermitusHandoverResume.Eligible(pending, TermitusSettings.TrialCode,
                            subs.Any(s => s.Id == pending.OriginalSubId), owner?.Id, owner?.Url, profile?.Subid)
                        && _connected && _config.IndexId == id && generation != null
                        && core.TermitusCoreRunMatches(id, generation.Value);
                });
            if (acknowledgement == null) return; // stale response cannot clear another account's state
            if (acknowledgement == TermitusHandoverAck.Retry)
            {
                OnUi(() => TrialBindStatus = Loc.LoginOffline);
                return;
            }
            // Aborted means the collection deadline passed. Guest credentials
            // survive only until their original expiry; never claim ACK succeeded.
            TermitusHandoverStore.Clear();
            if (ShouldClearTrial(pending.TrialAttached, pending.TrialNote)) ClearTrialState();
            await TermitusAccount.ClearCacheAsync();
            Acct2Reset();
            _renewUrl = _topupUrl = null;
            await RefreshStateAsync();
            _ = RefreshAccountAsync(manual: false);
            if (acknowledgement == TermitusHandoverAck.Aborted)
                OnUi(() => TrialBindStatus = Loc.LoginExpired);
            else
            {
                NoticeManager.Instance.Enqueue(BindResultLine(Loc, pending.TrialAttached, pending.TrialNote));
                OnUi(() => TrialBindStatus = string.Empty);
            }
    }

    private async Task StartTrialAsync()
    {
        if (_busy || _loginCts != null || IsTrialStarting)
        {
            return;
        }
        if (!TrialConsent)
        {
            OnUi(() => FirstRunStatus = Loc.TrialNeedConsent);
            return;
        }
        OnUi(() =>
        {
            IsTrialStarting = true;
            TrialRefused = false;
            FirstRunStatus = string.Empty;
        });
        TermitusTrialOutcome o;
        try
        {
            o = await TermitusTrial.StartAsync(CancellationToken.None); // one attempt, never retried automatically
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: trial failed ({ex.GetType().Name})");
            o = new(TermitusTrialKind.Failed);
        }
        finally
        {
            OnUi(() => IsTrialStarting = false);
        }

        switch (o.Kind)
        {
            case TermitusTrialKind.Ok when o.SubscriptionUrl != null && o.Code != null:
                var now = DateTimeOffset.UtcNow;
                var until = o.ExpiresAt ?? now.AddDays(o.Days);
                TermitusSettings.TrialCode = o.Code;
                TermitusSettings.TrialInfo = TermitusTrial.EncodeInfo(o.Days, until);
                OnUi(LoadTrialState);
                SetFirstRunMode(link: false, waiting: true);
                OnUi(() =>
                {
                    LoginWaitingTitle = Loc.Importing;
                    LoginCountdown = string.Empty;
                    IsLoginImporting = true;
                });
                var ok = await ImportUrlAsync(o.SubscriptionUrl, fromLogin: true);
                OnUi(() => IsLoginImporting = false);
                if (!ok)
                {
                    SetFirstRunMode(link: false);
                }
                else
                {
                    var line = TermitusTrial.TrialLine(o.Days, until, now, Loc.En);
                    NoticeManager.Instance.Enqueue(line);
                }
                break;

            case TermitusTrialKind.Refused:
                var text = Loc.TrialRefusalText(o.Reason ?? "ip", o.Detail);
                OnUi(() =>
                {
                    TrialRefusalText = text;
                    TrialRefused = true;
                });
                break;

            case TermitusTrialKind.Offline:
                OnUi(() => FirstRunStatus = Loc.TrialOffline);
                break;

            case TermitusTrialKind.NoConsent:
                OnUi(() => FirstRunStatus = Loc.TrialNeedConsent);
                break;

            case TermitusTrialKind.NotConfigured:
                OnUi(() => FirstRunStatus = Loc.TrialNotConfigured);
                break;

            default:
                OnUi(() => FirstRunStatus = Loc.TrialFailed);
                break;
        }
    }

    // ---- Invite a friend ----

    /// <summary>One cheap GET of the referral data so the Home row can appear without opening «Аккаунт». Same parser / state as Account 2.0.</summary>
    private async Task InviteLoadAsync()
    {
        if (Interlocked.Exchange(ref _inviteLoading, 1) == 1)
        {
            return;
        }
        try
        {
            var sub = await CurrentSubAsync();
            if (sub == null)
            {
                OnUi(() => ShowInviteRow = false);
                return;
            }
            int? port = _connected ? AppManager.Instance.GetLocalPort(EInboundProtocol.socks) : null;
            var res = await TermitusAccountApi.GetReferralsAsync(sub, port, CancellationToken.None);
            var refs = res.Kind == TermitusAcctKind.Ok ? TermitusAccountApi.ParseReferrals(res.Body) : null;
            if (refs != null)
            {
                ApplyReferrals(refs);
            }
            OnUi(() => ShowInviteRow = refs != null && RefHasLink);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: invite load failed ({ex.GetType().Name})");
        }
        finally
        {
            Volatile.Write(ref _inviteLoading, 0);
        }
    }

    private async Task InviteOpenAsync()
    {
        if (!RefHasLink)
        {
            await InviteLoadAsync();
        }
        if (!RefHasLink)
        {
            NoticeManager.Instance.Enqueue(Loc.InviteNoLink);
            return;
        }
        byte[]? png = null;
        try
        {
            png = QRCodeUtils.GenQRCode(RefLink);
        }
        catch (Exception ex)
        {
            Logging.SaveLog($"{_tag}: friend QR failed ({ex.GetType().Name})");
        }
        OnUi(() =>
        {
            OpenAcctSheet(Acct2Sheet.Friend, Loc.InviteSheetTitle, Loc.InviteSheetScan);
            AcctQrPng = png;
        });
    }

    /// <summary>Test tour: trial + invite state in one line (no code / link values).</summary>
    public string DebugTrialState()
        => $"available={TrialAvailable} consent={TrialConsent} starting={IsTrialStarting} canStart={CanStartTrial} refused={TrialRefused} refusal='{TrialRefusalText}' "
            + $"bind={TrialBindBusy}/'{TrialBindStatus}' hasTrial={HasTrial} line='{TrialLineText}' code={(TrialCode.Length > 0 ? "yes" : "no")} inviteRow={ShowInviteRow} friendSheet={AcctSheetFriend} qr={(AcctQrPng?.Length ?? 0)}b rule='{RefRule}' status='{FirstRunStatus}'";
}
