using DnsFix.Core;
using Microsoft.Extensions.Hosting;

namespace DnsFixGui;

/// <summary>
/// Windows Service worker — a thin BackgroundService shell around
/// DnsFix.Core.ServiceWorkerLoop, where the whole loop lives. The
/// loop is in Core (not here) so tests can DRIVE it without a service
/// host: the test project references Core only, and a loop that lived
/// in the GUI project could only ever be asserted by source-reading,
/// never executed. 0.4.8 moved it for exactly that reason; the
/// behaviour is unchanged, see ServiceWorkerLoop for the design
/// (event-driven, 500 ms settle, 60 s fallback, direct maintenance
/// reconcile with no re-diagnosis).
/// Not sealed on purpose (0.4.8): tests used to drive ExecuteAsync
/// through a subclass; that is no longer needed now the loop is in
/// Core, but subclasses remain possible.
/// </summary>
public class Worker : BackgroundService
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
        // synchronous work before it (the loop's start recovery does a
        // full Scan: WMI process query + CIM NRPT listing + config reads)
        // delays the host reporting Started to the SCM — and the SCM only
        // waits ~30 s before failing the start with 1053. `await
        // Task.Yield()` is the documented pre-.NET 10 workaround for
        // exactly this; .NET 10 runs the whole ExecuteAsync on its own
        // background thread, but this binary targets .NET 8. The yield
        // must stay in THIS method (not in the loop): it is the
        // StartAsync call itself that runs synchronously, and the loop
        // starts only in the continuation after the yield.
        await Task.Yield();
        await new ServiceWorkerLoop(_engine, _sys, _store).RunAsync(stoppingToken);
    }
}
