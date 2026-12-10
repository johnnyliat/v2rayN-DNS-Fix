using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.8 tests: event-driven TUN detection. li's question after
/// 0.4.7 was verified — "再次开启 tun，差不多过了 5–10 秒自动开启了，
/// 这个速度正常吗，为什么慢呢" — and "能不能不靠秒检查，靠什么服务
/// 改变自动触发呢，会不会更节省性能呢，能实现吗".
///
/// What the code actually showed (see BUILD.md §0.4.8): the worker
/// NEVER polled every 5 s — it already waited on the native
/// interface-change notification (NotifyIpInterfaceChange, the same
/// notification .NET's NetworkChange.NetworkAddressChanged is
/// delivered from on Windows), with 5 s only as the fallback timeout.
/// The real delay was (1) the first event fires while the core is
/// still starting, so its Scan is not READY yet and that wake is
/// wasted, and (2) the wake then ran FixAsync(force:false), whose
/// Smart mode re-ran a FULL diagnosis (~1 min of 11 s samples)
/// before writing anything. 0.4.8 fixes those two: a 500 ms settle
/// after an event, and a direct maintenance reconcile
/// (ServiceReconciler → ApplyDirectAsync, no re-diagnosis). The
/// fallback is now 60 s, silent when nothing changed.</summary>
public sealed class V048Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V048Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string Worker() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Worker.cs"));
    private static string Loop() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "ServiceWorkerLoop.cs"));
    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));
    private static string GuiProgram() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs"));
    private static string CoreCsproj() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "DnsFix.Core.csproj"));
    private static string GuiCsproj() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj"));

    private static (Engine Engine, FakeWindowsSystem Fake, StateStore Store, string Dir, string Root) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-048-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem();
        return (new Engine(fake, store, new Settings()), fake, store, dir, Path.Combine(dir, "v2rayn"));
    }

    private static void MakeReady(FakeWindowsSystem fake, string root)
    {
        var binConfigs = Path.Combine(root, "binConfigs");
        Directory.CreateDirectory(binConfigs);
        var cfg = Path.Combine(binConfigs, "config.json");
        File.WriteAllText(cfg, """
            {"inbounds":[{"protocol":"tun","settings":{
              "name":"lo","gateway":["172.18.0.1/30"],"dns":["1.1.1.1"]}}]}
            """);
        File.SetLastWriteTimeUtc(cfg, DateTime.UtcNow.AddMinutes(-11));
        var guiAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        fake.Processes.Add(new CoreProcessInfo(100, "v2rayN.exe",
            Path.Combine(root, "v2rayN.exe"), 0, guiAt, "v2rayN.exe"));
        fake.Processes.Add(new CoreProcessInfo(200, "xray.exe",
            Path.Combine(root, "xray.exe"), 100, guiAt.AddMinutes(1),
            $"xray.exe -c \"{cfg}\""));
        fake.Adapters.Add(new TunAdapterInfo("lo", "xray_tun", true,
            ["172.18.0.1"], [], ["1.1.1.1"], TunCore.Xray));
    }

    private static void TunOff(FakeWindowsSystem fake)
    {
        fake.Adapters.Clear();
        fake.Processes.Clear();
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition()) return true;
            await Task.Delay(100);
        }
        return condition();
    }

    // ---------- version ----------

    [Fact]
    public void Version_Is048()
    {
        Assert.Contains("<Version>0.4.8</Version>", CoreCsproj());
        Assert.Contains("<Version>0.4.8</Version>", GuiCsproj());
        Assert.Contains("v2rayN TUN DNS 修复 0.4.8", MainForm());
        Assert.Contains("v2rayN TUN DNS Fix 0.4.8", GuiProgram());
    }

    // ---------- (a) event-driven state change writes / removes the rule ----------

    [Fact]
    public async Task Reconciler_EventTunOn_WritesRule()
    {
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        TunOff(fake);
        var (offOutcome, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.NoRuleToRemove, offOutcome);
        Assert.Equal(0, fake.CreateCalls);

        MakeReady(fake, root);
        var (onOutcome, onMsg) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, onOutcome);
        Assert.Equal(1, fake.CreateCalls);
        Assert.Single(fake.Rules);
        Assert.Contains("1.1.1.1", onMsg);
    }

    [Fact]
    public async Task Reconciler_EventTunOff_RemovesRule()
    {
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        MakeReady(fake, root);
        var (appliedOutcome, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, appliedOutcome);
        Assert.Single(fake.Rules);

        TunOff(fake);
        var (offOutcome, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Removed, offOutcome);
        Assert.Equal(1, fake.DeleteCalls);
        Assert.Empty(fake.Rules);
    }

    // ---------- (b) burst events cause only ONE action ----------

    [Fact]
    public async Task Worker_BurstInterfaceEvents_WriteRuleExactlyOnce()
    {
        // One TUN toggle fires several interface notifications in a
        // burst. The worker must turn that burst into ONE rule write,
        // not one per notification — this is the debounce, proven at
        // the ACTION level (CreateCalls), not by dropping events:
        // a drop-window filter would swallow a genuine rapid toggle
        // (off then back on inside the window), so the worker
        // settles 500 ms and relies on the idempotent, change-only
        // reconcile instead. Five rapid events → one create.
        var (engine, fake, store, _, root) = Make();
        fake.SimulateInterfaceEvents = true;
        var loop = new ServiceWorkerLoop(engine, fake, store);
        using var cts = new CancellationTokenSource();
        // Task.Run: RunAsync blocks the calling thread in wake.Wait
        // until the first event, so starting it directly would
        // deadlock this test (the triggers below would never run).
        var run = Task.Run(() => loop.RunAsync(cts.Token));
        try
        {
            // Let the worker subscribe before firing: an event fired
            // before SubscribeInterfaceChange is a no-op by design.
            await Task.Delay(1000);
            MakeReady(fake, root);
            for (var i = 0; i < 5; i++) fake.TriggerInterfaceChange();
            Assert.True(await WaitUntilAsync(() => fake.Rules.Count == 1),
                "rule did not appear after the burst");
            await Task.Delay(2000);
            Assert.Equal(1, fake.CreateCalls);
            Assert.Single(fake.Rules);
        }
        finally
        {
            cts.Cancel();
            await run;
        }
    }

    [Fact]
    public async Task Reconciler_RepeatedCallsWhileApplied_WriteNothing()
    {
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        MakeReady(fake, root);
        var (first, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, first);
        for (var i = 0; i < 5; i++)
        {
            var (outcome, _) = await reconciler.ReconcileOnceAsync();
            Assert.Equal(ReconcileOutcome.AlreadyApplied, outcome);
        }
        Assert.Equal(1, fake.CreateCalls);
        Assert.Single(fake.Rules);
    }

    // ---------- (c) unrelated network change: NO action, NO log spam ----------

    [Fact]
    public async Task Reconciler_UnrelatedChange_NoActionNoWrite()
    {
        // Models a Wi-Fi switch (or any other interface event) while
        // TUN is on and the rule is already there: the reconcile
        // re-reads the real state, finds everything as it should be,
        // and writes nothing, deletes nothing, creates nothing.
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        MakeReady(fake, root);
        var (first, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, first);
        var createsBefore = fake.CreateCalls;
        var deletesBefore = fake.DeleteCalls;

        var (outcome, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.AlreadyApplied, outcome);
        Assert.Equal(createsBefore, fake.CreateCalls);
        Assert.Equal(deletesBefore, fake.DeleteCalls);
        Assert.Single(fake.Rules);
    }

    [Fact]
    public async Task Worker_UnrelatedEventWhileSteady_NoAction()
    {
        var (engine, fake, store, _, root) = Make();
        fake.SimulateInterfaceEvents = true;
        var loop = new ServiceWorkerLoop(engine, fake, store);
        using var cts = new CancellationTokenSource();
        // Task.Run: RunAsync blocks the calling thread in wake.Wait
        // until the first event, so starting it directly would
        // deadlock this test (the triggers below would never run).
        var run = Task.Run(() => loop.RunAsync(cts.Token));
        try
        {
            // Let the worker subscribe before firing: an event fired
            // before SubscribeInterfaceChange is a no-op by design.
            await Task.Delay(1000);
            MakeReady(fake, root);
            fake.TriggerInterfaceChange();
            Assert.True(await WaitUntilAsync(() => fake.Rules.Count == 1),
                "rule did not appear after TUN-on event");
            var creates = fake.CreateCalls;
            var deletes = fake.DeleteCalls;
            // Unrelated event: TUN state unchanged, rule already there.
            fake.TriggerInterfaceChange();
            await Task.Delay(2000);
            Assert.Equal(creates, fake.CreateCalls);
            Assert.Equal(deletes, fake.DeleteCalls);
            Assert.Single(fake.Rules);
        }
        finally
        {
            cts.Cancel();
            await run;
        }
    }

    // ---------- (d) the 60 s fallback reconciles a missing / stale rule ----------

    [Fact]
    public async Task Reconciler_Fallback_MissingRule_Reapplies()
    {
        // Same ReconcileOnceAsync the 60 s fallback calls (event and
        // fallback share the one reconcile — only the trigger differs):
        // TUN on, rule deleted by hand behind our back → re-applied.
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        MakeReady(fake, root);
        var (first, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, first);
        fake.Rules.Clear();
        var (outcome, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, outcome);
        Assert.Equal(2, fake.CreateCalls);
        Assert.Single(fake.Rules);
    }

    [Fact]
    public async Task Reconciler_Fallback_StaleRule_Removes()
    {
        // TUN off, rule left behind (orphan) → removed by the fallback.
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        MakeReady(fake, root);
        var (first, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, first);
        TunOff(fake);
        var (outcome, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Removed, outcome);
        Assert.Empty(fake.Rules);
    }

    // ---------- (e) no re-create when already present ----------

    [Fact]
    public async Task Reconciler_AlreadyPresent_NoRecreate()
    {
        var (engine, fake, store, _, root) = Make();
        var reconciler = new ServiceReconciler(engine, fake, store);
        MakeReady(fake, root);
        var (first, _) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.Applied, first);
        var (second, secondMsg) = await reconciler.ReconcileOnceAsync();
        Assert.Equal(ReconcileOutcome.AlreadyApplied, second);
        Assert.Contains("Already applied", secondMsg);
        Assert.Equal(1, fake.CreateCalls);
        Assert.Single(fake.Rules);
    }

    // ---------- worker shape: event-driven, 60 s fallback, 500 ms settle ----------

    [Fact]
    public void Worker_Waits60sFallback_Not5s()
    {
        var worker = Loop();
        Assert.Contains("FromSeconds(60)", worker);
        Assert.DoesNotContain("FromSeconds(5)", worker);
        Assert.Contains("FallbackInterval", worker);
    }

    [Fact]
    public void Worker_Settles500msAfterEvent()
    {
        var worker = Loop();
        Assert.Contains("Task.Delay(SettleDelay", worker);
        Assert.Contains("FromMilliseconds(500)", worker);
        Assert.Contains("SettleDelay", worker);
    }

    [Fact]
    public void Worker_StillSubscribesToInterfaceChangeEvents()
    {
        // (source assertions live on the loop file — the loop moved
        // to Core in 0.4.8 so tests can drive it; Worker.cs is a
        // thin BackgroundService shell around it.)
        _ = Worker();
        // The event mechanism is UNCHANGED by 0.4.8: the native
        // NotifyIpInterfaceChange subscription (the same notification
        // .NET's NetworkChange.NetworkAddressChanged is delivered
        // from on Windows) was already in place and already proved
        // on li's machine in 0.4.7 (TUN-off auto-remove). Swapping
        // it for the managed event would change nothing observable
        // — the delay was the settle + the re-diagnosis, not the
        // subscription — so it stays.
        var loop = Loop();
        Assert.Contains("SubscribeInterfaceChange", loop);
        Assert.Contains("ReconcileOnceAsync(stoppingToken)", loop);
        Assert.Contains("ServiceWorkerLoop", Worker());
    }

    [Fact]
    public void Worker_ReconcileIsChangeOnly_NoLogSpamOnSteadyState()
    {
        // Steady state must stay silent: the outcome line is logged
        // only when it changes (lastOutcome guard, kept from 0.3.0).
        var worker = Loop();
        Assert.Contains("lastOutcome", worker);
        Assert.Contains("if (line != lastOutcome)", worker);
    }
}
