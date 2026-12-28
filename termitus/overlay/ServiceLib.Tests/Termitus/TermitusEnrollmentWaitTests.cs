using System.Net;
using System.Net.Http;
using ServiceLib.Services;
using TUnit.Core;

namespace ServiceLib.Tests.Termitus;

public class TermitusEnrollmentWaitTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static TermitusEnrollmentState Pending(DateTimeOffset expires, TimeSpan? retry = null, int id = 123)
        => new(TermitusEnrollmentKind.Pending, id, expires, retry);

    [Test]
    public async Task PendingRetryAfter_IsAtLeastFiveSeconds_AndOriginalIDAndBudgetAreRetained()
    {
        var now = Start; var calls = 0; var waits = new List<TimeSpan>();
        var result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddMinutes(10)), _ =>
        {
            calls++;
            return Task.FromResult(calls switch
            {
                1 => new TermitusEnrollmentAttempt(false, Pending(Start.AddMinutes(20), TimeSpan.FromSeconds(8))),
                2 => new(false, new(TermitusEnrollmentKind.Preparing)),
                _ => new(true)
            });
        }, () => true, (wait, _) => { waits.Add(wait); now += wait; return Task.CompletedTask; }, () => now, default);
        await Assert.That(result).IsEqualTo(TermitusEnrollmentWaitOutcome.Imported);
        await Assert.That(calls).IsEqualTo(3);
        await Assert.That(waits.SequenceEqual(new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(8) })).IsTrue();
    }

    [Test]
    public async Task RepeatedPendingCannotExtendOriginalExpiry_AndNeverPollsAtOrAfterExpiry()
    {
        var now = Start; var calls = 0;
        var result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddSeconds(12)), _ =>
        { calls++; return Task.FromResult(new TermitusEnrollmentAttempt(false, Pending(Start.AddHours(1)))); }, () => true,
            (wait, _) => { now += wait; return Task.CompletedTask; }, () => now, default);
        await Assert.That(result).IsEqualTo(TermitusEnrollmentWaitOutcome.Expired);
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(now).IsEqualTo(Start.AddSeconds(12));
    }

    [Test]
    public async Task DeadlineIsAtMostTenMinutes_EvenIfServerOffersMore()
    {
        var now = Start; var calls = 0;
        var result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddDays(1), TimeSpan.FromHours(1)), _ =>
        { calls++; return Task.FromResult(new TermitusEnrollmentAttempt(false)); }, () => true,
            (wait, _) => { now += wait; return Task.CompletedTask; }, () => now, default);
        await Assert.That(result).IsEqualTo(TermitusEnrollmentWaitOutcome.Expired);
        await Assert.That(calls).IsEqualTo(0);
        await Assert.That(now).IsEqualTo(Start.AddMinutes(10));
    }

    [Test]
    public async Task CancelDuringWait_AndActorChangeDuringHTTP_CannotCompleteOrRetry()
    {
        var now = Start; var calls = 0; using var cts = new CancellationTokenSource();
        var result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddMinutes(10)), _ =>
        { calls++; return Task.FromResult(new TermitusEnrollmentAttempt(true)); }, () => true,
            (_, _) => { cts.Cancel(); return Task.CompletedTask; }, () => now, cts.Token);
        await Assert.That(result).IsEqualTo(TermitusEnrollmentWaitOutcome.Cancelled);
        await Assert.That(calls).IsEqualTo(0);
        var owner = true;
        result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddMinutes(10)), _ =>
        { calls++; owner = false; return Task.FromResult(new TermitusEnrollmentAttempt(true)); }, () => owner,
            (wait, _) => { now += wait; return Task.CompletedTask; }, () => now, default);
        await Assert.That(result).IsEqualTo(TermitusEnrollmentWaitOutcome.Cancelled);
        await Assert.That(calls).IsEqualTo(1);
    }

    [Test]
    public async Task DeniedExpiredAnd429AreTerminal_NoAutomaticFreshRequestOrPayment()
    {
        foreach (var state in new[] { TermitusEnrollmentKind.Denied, TermitusEnrollmentKind.Expired, TermitusEnrollmentKind.Limit, TermitusEnrollmentKind.Required, TermitusEnrollmentKind.Invalid })
        {
            var now = Start; var calls = 0;
            var result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddMinutes(10)), _ =>
            { calls++; return Task.FromResult(new TermitusEnrollmentAttempt(false, new(state))); }, () => true,
                (wait, _) => { now += wait; return Task.CompletedTask; }, () => now, default);
            await Assert.That(result).IsEqualTo(TermitusEnrollmentWaitOutcome.Terminal);
            await Assert.That(calls).IsEqualTo(1);
        }
    }

    [Test]
    public async Task ChangedRequestIDAndLateReplyCannotBecomeSuccess()
    {
        foreach (var late in new[] { false, true })
        {
            var now = Start;
            var result = await TermitusEnrollmentWait.WaitAsync(Pending(Start.AddSeconds(10)), _ =>
            { if (late) now += TimeSpan.FromSeconds(20); return Task.FromResult(late ? new TermitusEnrollmentAttempt(true) : new(false, Pending(Start.AddMinutes(10), id: 124))); }, () => true,
                (wait, _) => { now += wait; return Task.CompletedTask; }, () => now, default);
            await Assert.That(result).IsEqualTo(late ? TermitusEnrollmentWaitOutcome.Expired : TermitusEnrollmentWaitOutcome.Terminal);
        }
    }

    [Test]
    public async Task PendingWaitRequiresTrusted200Handoff_BeforeAnyProfileOrCacheSuccess()
    {
        const string url = "https://termitus.online/subscription/synthetic";
        using var capture = TermitusEnrollment.BeginCapture(url, requireDeviceHandoff: true);
        using var missing = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("synthetic profiles") };
        var refused = false;
        try { await TermitusEnrollment.ThrowIfBlockedAsync(url, missing); } catch (TermitusEnrollmentException) { refused = true; }
        await Assert.That(refused).IsTrue();
        await Assert.That(capture.State!.Kind).IsEqualTo(TermitusEnrollmentKind.Invalid);
        using var valid = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("synthetic profiles") };
        valid.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, "https://termitus.online/subscription/synthetic-device");
        await TermitusEnrollment.ThrowIfBlockedAsync(url, valid);
        await Assert.That(capture.Handoff).IsNotNull();
    }

    [Test]
    public async Task HTTPRetryAfterHeaderIsPreservedButNeverBelowFiveSeconds()
    {
        foreach (var seconds in new[] { 1, 5, 13 })
        {
            using var response = new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("""{"code":"enrollment_pending","request_id":123,"expires_at":"2026-12-28T12:10:00+00:00"}""") };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds));
            var state = await TermitusEnrollment.ReadAsync("https://termitus.online/subscription/synthetic", response);
            await Assert.That(state!.RetryAfter).IsEqualTo(TimeSpan.FromSeconds(Math.Max(5, seconds)));
        }
    }
    [Test]
    public async Task PendingWaitRejectsOtherSuccessfulHTTPStatuses_EvenWithBodyOrDeviceHeader()
    {
        const string url = "https://termitus.online/subscription/synthetic";
        foreach (var status in new[] { HttpStatusCode.Created, HttpStatusCode.PartialContent, HttpStatusCode.NoContent, (HttpStatusCode)299 })
        foreach (var withHeader in new[] { false, true })
        {
            using var capture = TermitusEnrollment.BeginCapture(url, requireDeviceHandoff: true);
            using var response = new HttpResponseMessage(status)
            {
                Content = new StringContent("vless://11111111-2222-4333-8444-555555555555@192.0.2.1:443?security=tls&type=tcp#synthetic")
            };
            if (withHeader) response.Headers.Add(TermitusDeviceFeedHandoff.HeaderName, "https://termitus.online/subscription/synthetic-device");
            var refused = false;
            try { await TermitusEnrollment.ThrowIfBlockedAsync(url, response); } catch (TermitusEnrollmentException) { refused = true; }
            await Assert.That(refused).IsTrue();
            await Assert.That(capture.State!.Kind).IsEqualTo(TermitusEnrollmentKind.Invalid);
            await Assert.That(capture.Handoff).IsNull();
        }
    }

}
