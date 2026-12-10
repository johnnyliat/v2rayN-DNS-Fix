using DnsFix.Core;
using Microsoft.Extensions.Hosting;

namespace DnsFixGui;

/// <summary>
/// Windows Service worker (V0.3 shape, shipped in V0.2 so the same binary can
/// run as a service). Reconciles ONLY on: service start, a network-interface
/// event, or a state change. There is deliberately no 30 s idle cleanup timer
/// (the C++ alpha re-ran cleanup every 30 s while idle; that is wasted work
/// and extra CIM traffic for a state that cannot change while idle).
/// </summary>
public sealed class Worker : BackgroundService
{
    private readonly Engine _engine;
    private readonly IWindowsSystem _sys;
    private readonly StateStore _store;

    public Worker(Engine engine, IWindowsSystem sys, StateStore store)
    {
        _engine = engine;
        _sys = sys;
        _store = store;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // 0.2.3: yield FIRST. On .NET 8, BackgroundService.StartAsync runs
        // ExecuteAsync synchronously until its first real await, so any slow
        // synchronous work at the top of this method (RecoverStaleRule does a
        // full Scan: WMI process query + CIM NRPT listing + config reads)
        // delays the host reporting Started to the SCM — and the SCM only
        // waits ~30 s before failing the start with 1053. The 30-60 s Smart
        // diagnosis in the loop below cannot block start (it runs after the
        // first await), but the synchronous prefix could, so it must not run
        // on the start path. `await Task.Yield()` is the documented
        // pre-.NET 10 workaround for exactly this; .NET 10 runs the whole
        // ExecuteAsync on a background thread, but this binary targets .NET 8.
        await Task.Yield();
        // Crash recovery on start: a dirty flag or an own rule with no TUN
        // running means a previous run died mid-mutation — clean it up first.
        // Guarded: a throwing recovery must not fault ExecuteAsync before
        // the loop starts (that would fail the service start too).
        try { _engine.RecoverStaleRule(null); }
        catch (Exception ex) { _store.AppendLog("Service start recovery failed (continuing): " + ex.Message); }

        using var wake = new ManualResetEventSlim(false);
        using var sub = _sys.SubscribeInterfaceChange(() => wake.Set());
        _store.AppendLog("Service started. Waiting on network-interface events + 5 s fallback check.");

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
                var scan = _engine.Scan(null);
                var state = _store.ReadState();
                if (scan.Verdict == "READY" && state?.Mode != "DetectOnly")
                {
                    var (applied, msg) = await _engine.FixAsync(null, dryRun: false, force: false, stoppingToken);
                    var outcome = $"READY applied={applied} {msg}";
                    if (outcome != lastOutcome)
                    {
                        _store.AppendLog("Service reconcile " + outcome);
                        lastOutcome = outcome;
                    }
                }
                else if (scan.Verdict != "READY")
                {
                    _engine.RecoverStaleRule(null);
                }
            }
            catch (Exception ex)
            {
                _store.AppendLog("Service reconcile error: " + ex.Message);
            }
            wake.Reset();
            // Event-driven wait with a 5 s fallback so a missed notification
            // cannot leave a stale rule in place for long.
            wake.Wait(TimeSpan.FromSeconds(5), stoppingToken);
        }

        // Service is stopping: remove our rule promptly (no 5–10 s delay).
        _engine.RecoverStaleRule(null);
    }
}
