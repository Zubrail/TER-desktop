# TER Future desktop candidate — 27 November 2026

Candidate branch: `feature/ter-future-desktop-20261127`, based on released Mac 0.6.9 source `34118bb`. Original unfinished `ter-future-069-integration` remains intact. Local candidate for 0.7.0, not a published release.

## Preserved behavior and actual changes

Existing Avalonia/ReactiveUI and single connection/account/payment/update owners remain. All 85 distinct baseline HomeView commands remain in the view or extracted connection component. This structural check does not prove every action at runtime.

Prior Future edits supply centralized yellow/graphite tokens, opaque native shell, static vector globe and connection panel, seven presentation states and bounded server search. Globe is decorative, not real server availability. No new framework, visual timer or network service. Advanced settings, manual locations, routes, account sheets, payments and support remain.

Review found an actual regression: RefreshStateAsync lost the only calls that start/stop existing live metrics and session duration. Restored these, gated on requested connection, observed live engine and uninterrupted state. Process presence does not prove Internet/call quality. Disconnect updates presentation and proceeds to core cleanup without waiting on account/network refresh; finally refreshes actual state. Existing cancellation/core/updater mechanisms remain. The existing guard also refreshes presentation when its observed engine state changes: otherwise a slow startup could leave the new panel stuck on Connecting until some unrelated UI refresh. No new polling loop was added.

## Validation and remaining gates

- Overlay applied to independent copy-on-write upstream.
- Five relevant XML/AXAML files parse; 85 previous commands retained; whitespace check passes.
- 27Nov serial Debug desktop compilation passed (10.80s); all 433 ServiceLib tests passed (6.209s, none skipped).
- An isolated native macOS Debug tour completed in12.7s with8screenshots: first-run, home/servers, and640×520 home/servers/settings/account/support. Original settings headings clipped beside toggles; after scoped wrapping/route badge wrapping, 28Nov compile10.44s passed and the repeated8-shot tour passed11.9s. Screenshots were inspected, including the corrected complete startup/all-traffic labels. Fixture pings/servers are synthetic, not fleet evidence.
- Native Windows UI/updater, performance comparison, packaged core pins and final release signatures remain pending until recorded below.
- No VM started, installed app replaced, system proxy/TUN action, release manifest or production publication changed.
- Android AVD is stopped; Windows test VM resource configuration is temporarily4GiB/2CPU with its original8GiB/4CPU config backed up. Never run both VMs concurrently. No Windows VM has started yet at this checkpoint.

## Reproduce and rollback

Existing apply-changes.sh, .NET10 and normal packaging scripts. Build serially (-m:1, shared compiler disabled): earlier parallel build failed MSB4166 under resource pressure. Runtime tours require audited Debug-only TER_TEST_INSTANCE/NO_OPEN in separate portable directory with synthetic data. Release ignores these hooks; do not assume isolation. Windows needs native VM acceptance after resource coordination. Existing installed/released version remains rollback; never reset/delete prior worktrees.

## 7 December 2026 — bounded Auto health candidate (unreleased)

Existing GuardTick, rather than UI visibility, drives a30s monotonic Auto-only active-core observation. Two fixed independent HTTPS204 controls must both fail twice, with a5s confirmation gap, before using existing bounded Recover/retest rules. One available endpoint, idle throughput or healthy latency changes cannot trigger this new recovery. Normal/manual routes and all selectable profiles remain; no quality-ranking or bandwidth-based switching was added.

`TermitusAutoTunnelHealth` owns only cadence/confirmation/cancellable in-flight identity. `TermitusHomeViewModel.AutoHealth` binds this to actual selected core generation and existing session/account/network/busy gates. Existing live/startup/guard probes share a local semaphore. Disconnect clears requested-connected state before its asynchronous stop, and pending Auto results/recovery revalidate identity after awaits. See LESSONS7December for tests, initial fixture failures and exact native limitations. Existing release remains rollback; this source was not packaged, installed or published.


### 8 December — optional idle Auto pressure source candidate

New isolated source combines caption-truth and steady-health candidates without changing installed builds. Optional authenticated /auto-hints binds fresh backend pressure to exact public XHTTP/TLS paths; it can choose a confirmed normal candidate over an elevated RTT baseline only at explicit idle Auto Connect/retest. Unknown is not free, manual/approved handover/live sessions remain authoritative. No new polling loop, service, normal-pressure sharding or seamless live-core switching is implemented. See LESSONS 8 December for contract and exact host checks; native Mac/Windows release acceptance remains open.
