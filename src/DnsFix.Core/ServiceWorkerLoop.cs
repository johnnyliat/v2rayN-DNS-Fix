namespace DnsFix.Core;

/// <summary>0.4.8: the service worker's loop, moved out of DnsFixGui's
/// Worker.cs so it can be DRIVEN in tests without a service host (the
/// test project references Core only — the GUI is tested by
/// source-reading, so a loop that lives in the GUI project could only
/// ever be asserted, never executed). Worker.cs is now a thin
/// BackgroundService shell around this class; everything that decides
/// lives here.
///
/// Event-driven, NOT a polling loop: it waits on the native
/// interface-change notification (IWindowsSystem.SubscribeInterfaceChange
/// → iphlpapi NotifyIpInterfaceChange, AF_UNSPEC — the same
/// notification .NET's NetworkChange.NetworkAddressChanged is
/// delivered from on Windows, subscribed to directly so there is
/// exactly one subscription and no extra managed-event threadpool
/// hop; the 0.4.7 binary already proved this path on li's machine,
/// where TUN-off auto-removed the rule).
///
/// Why 0.4.8 exists — li, after 0.4.7 was verified: after turning TUN
/// back on, the rule took 5–10 s to reappear, "能不能不靠秒检查，靠
/// 什么服务改变自动触发呢". The worker NEVER polled every 5 s: it
/// always waited on the event, with 5 s only as the fallback timeout.
/// The real delay was twofold:
/// (1) the first event fires while the core is still starting, so its
/// Scan is not READY yet and that wake is wasted — the apply then
/// waited for the next wake (the 5 s fallback);
/// (2) that wake ran FixAsync(force:false), whose Smart mode re-ran a
/// FULL diagnosis (~1 min of 11 s samples when the stall reproduces)
/// before writing anything.
/// So 0.4.8: on an event, wait 500 ms for the burst to settle (one
/// toggle fires several notifications), then reconcile ONCE through
/// ServiceReconciler — which applies the rule DIRECTLY (no
/// re-diagnosis; it already happened before install) and acts only
/// on a real state change. The fallback is now 60 s, silent when
/// nothing changed: it exists only to heal a missed event, sleep/wake,
/// or a service start while TUN is already on. Idle CPU is ~0: one
/// Scan + one NRPT listing per minute, no network, no writes, no log
/// lines when steady. There is deliberately no 30 s idle cleanup
/// timer (the C++ alpha re-ran cleanup every 30 s while idle; that is
/// wasted work and extra CIM traffic for a state that cannot change
/// while idle).</summary>
public sealed class ServiceWorkerLoop
{
    /// <summary>0.4.8: fallback reconcile interval. Long on purpose:
    /// events do the work; this only heals a missed notification.</summary>
    public static readonly TimeSpan FallbackInterval = TimeSpan.FromSeconds(60);

    /// <summary>0.4.8: settle delay after an interface-change event.
    /// One TUN toggle fires several notifications over ~1 s; waiting
    /// this long lets Scan see the settled state on the first
    /// reconcile instead of wasting the wake on a half-started core.</summary>
    public static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(500);

    private readonly Engine _engine;
    private readonly IWindowsSystem _sys;
    private readonly StateStore _store;
    private readonly ServiceReconciler _reconciler;

    public ServiceWorkerLoop(Engine engine, IWindowsSystem sys, StateStore store)
    {
        _engine = engine;
        _sys = sys;
        _store = store;
        _reconciler = new ServiceReconciler(engine, sys, store);
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        // Crash recovery on start: a dirty flag or an own rule with no TUN
        // running means a previous run died mid-mutation — clean it up first.
        // Guarded: a throwing recovery must not fault the loop before it
        // starts (that would fail the service start too).
        try { _engine.RecoverStaleRule(null); }
        catch (Exception ex) { _store.AppendLog("Service start recovery failed (continuing): " + ex.Message); }

        using var wake = new ManualResetEventSlim(false);
        using var sub = _sys.SubscribeInterfaceChange(() => wake.Set());
        _store.AppendLog("Service started. Waiting on network-interface events + 60 s fallback check.");

        // 0.3.0 long-term fix (final review): log a reconcile outcome only
        // when it CHANGES. Before this, every loop wrote one line per 5 s
        // (~17,000 lines/day) — the 512 KiB rotation would churn every few
        // hours and the useful history would be lost. A steady state
        // (rule applied, nothing changed) is silent by design.
        string? lastOutcome = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Event-driven wait with a 60 s fallback so a missed
                // notification cannot leave a stale rule in place for long.
                var signaled = wake.Wait(FallbackInterval, stoppingToken);
                if (signaled)
                {
                    // Debounce = this settle delay. One TUN toggle fires
                    // several notifications over ~1 s; waiting 500 ms
                    // lets Scan see the settled state on the first
                    // reconcile instead of wasting the wake on a
                    // half-started core. Notifications that arrive
                    // during the settle just re-set the event; the
                    // next pass reconciles again, and the reconcile
                    // itself is idempotent and change-only (a second
                    // pass with the rule already applied writes
                    // nothing, deletes nothing, logs nothing) — so a
                    // burst costs at most one extra no-op reconcile,
                    // never a duplicate action.
                    // Deliberately NOT a drop-window filter: dropping
                    // every event inside N ms of the last one would
                    // swallow a genuine rapid toggle (TUN off then
                    // back on within the window), and the ON would
                    // then wait for the 60 s fallback. The settle +
                    // idempotent reconcile cannot lose a toggle: any
                    // missed state is caught by the next wake or the
                    // 60 s fallback.
                    try { await Task.Delay(SettleDelay, stoppingToken); }
                    catch (OperationCanceledException) { break; }
                    wake.Reset();
                }
                var (outcome, msg) = await _reconciler.ReconcileOnceAsync(stoppingToken);
                var line = $"Service reconcile {outcome} {msg}";
                if (line != lastOutcome)
                {
                    _store.AppendLog(line);
                    lastOutcome = line;
                }
            }
            catch (Exception ex)
            {
                _store.AppendLog("Service reconcile error: " + ex.Message);
            }
        }

        // Service is stopping: remove our rule promptly (no 5–10 s delay).
        _engine.RecoverStaleRule(null);
    }
}
