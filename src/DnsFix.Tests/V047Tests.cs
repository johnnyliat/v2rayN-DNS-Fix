using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.7 tests: li's 0.4.6 log — Install re-ran a full Smart
/// diagnosis AFTER the service was already registered and started.
/// His log, verbatim shape:
///   检测: A_AAAA 11,306 ms, "有问题，建议安装。"
///   安装: 找 exe → 复制到 Program Files → 注册并启动服务
///   —— then, before any rule existed ——
///   Probe 1.1.1.1 / 8.8.8.8, antigravity A_AAAA 11,036 / 11,037 ms,
///   AAAA failures, Diagnosis A/AAAA/A_AAAA, "Diagnosis reproduced
///   the slow lookup; proceeding to apply NRPT."
///   —— and only then ——
///   Applied NRPT rule {3B88A720-...} -&gt; 1.1.1.1,8.8.8.8.
///   复检: A_AAAA 2 ms, "已修好。"
/// He asked: "为什么安装tun补丁的时候会直接运行一次哪个检测呢
/// 导致速度很慢安装" — why does installing run a detection once,
/// making installation so slow?
///
/// He is right. ROOT CAUSE: the GUI Install button called
/// FixAsync(force:false), and FixAsync in Smart mode runs the full
/// diagnosis (two domains x two samples x three kinds, each A_AAAA
/// sample up to ~11 s) BEFORE writing the rule. That diagnosis is
/// redundant at install time — li already clicked button 3
/// ("检测 TUN 是否有问题") and saw the problem, and Install is an
/// explicit "just install it" action. The diagnosis alone adds
/// ~1 minute to an install that should take seconds.
///
/// FUNDAMENTAL FIX (not a faster diagnosis — NO diagnosis at
/// install): a dedicated path, Engine.ApplyDirectAsync, which calls
/// FixAsync with force:true (skip the Smart gate) AND skipProbe:true
/// (skip the per-server probe). What still runs: the Scan READY
/// gate, NRPT listing + conflict/policy checks, the already-applied
/// early return, the create, and the post-create verification
/// (re-read + effective policy). What does NOT run: no
/// DiagnoseAsync (no antigravity, no A_AAAA samples), no Probe
/// lines. Install time is seconds.
/// The servers come straight from the Scan: the TUN adapter's DNS
/// as v2rayN/Xray configured it, and Scan already route-checked
/// each one through the TUN interface. The real functional check
/// is button 4 afterwards — it measures the actual A_AAAA (2 ms
/// when fixed). CLI `fix` (force:false) still probes AND
/// Smart-diagnoses, unchanged; the service worker is unchanged
/// (it still calls FixAsync force:false — after this install the
/// rule is already there, so its reconcile hits the 0.3.0
/// already-applied early return and runs no diagnosis; if the
/// service ever starts with TUN on and no rule yet, it still
/// Smart-diagnoses once and then applies — the autonomous path,
/// by design).
///
/// Honest limit, as in 0.4.3–0.4.6: this Linux VM cannot render a
/// WinForms window, so no test here has seen the rendered window
/// or timed a real install on li's machine. What the tests prove
/// is the install CODE path: it writes the rule with zero
/// diagnosis/probe lines and completes locally in seconds.
/// The install time on li's PC still needs his run to confirm.</summary>
public sealed class V047Tests
{
    private static string SrcDir()
    {
        var attr = typeof(V047Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));
    private static string GuiProgram() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Program.cs"));
    private static string Worker() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "Worker.cs"));

    [Fact]
    public void Version_Is047()
    {
        Assert.Contains("<Version>0.4.8</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "DnsFixGui.csproj")));
        Assert.Contains("<Version>0.4.8</Version>",
            File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "DnsFix.Core.csproj")));
        Assert.Contains("v2rayN TUN DNS 修复 0.4.8", MainForm());
        Assert.Contains("v2rayN TUN DNS Fix 0.4.8", GuiProgram());
    }

    private static (Engine Engine, FakeWindowsSystem Fake, StateStore Store, string Dir, string Root) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-047-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public async Task ApplyDirect_WritesRule_NoDiagnosis_NoProbe_Live()
    {
        // THE 0.4.7 fix, executed end to end on the fake: the
        // direct-apply path writes the rule with ZERO diagnosis
        // lines and ZERO probe lines, and completes locally in
        // seconds — a Smart diagnosis on li's stalled machine
        // would take ~60 s (several 11 s A_AAAA samples) and print
        // antigravity / Diagnosis lines. If either ever comes back
        // into this path, this test fails.
        var (engine, fake, store, dir, root) = Make();
        try
        {
            MakeReady(fake, root);
            var lines = new List<string>();
            engine.LiveLog += lines.Add;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (applied, msg) = await engine.ApplyDirectAsync(root);
            sw.Stop();
            Assert.True(applied, msg);
            Assert.Single(fake.Rules);
            var rule = fake.Rules[0];
            Assert.Equal(".", rule.Namespace);
            Assert.Equal(new[] { "1.1.1.1" }, rule.NameServers);
            Assert.Equal(rule.Name, store.ReadState()?.OwnRuleGuid);
            Assert.DoesNotContain(lines, l => l.Contains("Diagnosis", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains("antigravity", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains("Probe", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains("A_AAAA", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains("直接写规则"));
            Assert.Contains(lines, l => l.Contains("Applied NRPT rule"));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30),
                $"ApplyDirect took {sw.Elapsed} — a diagnosis ran inside it");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ApplyDirect_TunOff_RefusesWithoutDiagnosis()
    {
        // Direct does not mean reckless: with TUN off the Scan is
        // not READY and nothing is written — and still no diagnosis
        // runs to decide that (the scan alone refuses it).
        var (engine, fake, store, dir, _) = Make();
        try
        {
            var lines = new List<string>();
            engine.LiveLog += lines.Add;
            var (applied, msg) = await engine.ApplyDirectAsync(dir);
            Assert.False(applied, msg);
            Assert.Empty(fake.Rules);
            Assert.DoesNotContain(lines, l => l.Contains("Diagnosis", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains("antigravity", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(lines, l => l.Contains("Probe", StringComparison.OrdinalIgnoreCase));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MainForm_InstallCallsApplyDirect_NotFixAsync()
    {
        // The form's own wiring: the Install button must call the
        // direct path. If anyone puts the Smart-gated FixAsync call
        // back into OnInstallAsync, the ~1 min diagnosis comes back
        // with it — this pins the call site, not just the Engine.
        var form = MainForm();
        Assert.Contains("_engine.ApplyDirectAsync(null)", form);
        Assert.DoesNotContain("_engine.FixAsync(null, dryRun: false, force: false)", form);
    }

    [Fact]
    public void CliFix_StillCallsFixAsync_WithForceFlag()
    {
        // CLI `fix` is UNCHANGED: it still goes through FixAsync
        // with the user's --force flag, so Smart diagnosis + probe
        // still gate a plain `fix` exactly as before. The fast path
        // is GUI-Install-only; it must not leak into the CLI.
        var prog = GuiProgram();
        Assert.Contains("engine.FixAsync(v2raynDir, dryRun, force", prog);
    }

    [Fact]
    public void Worker_ReconcilesViaServiceReconciler_DirectPath()
    {
        // 0.4.8 CHANGED the worker on purpose (this test replaces the
        // 0.4.7 Worker_StillCallsFixAsyncForceFalse assertion): the
        // worker no longer reconciles through FixAsync(force:false).
        // That path re-ran a FULL Smart diagnosis (~1 min of 11 s
        // samples) on every TUN toggle before writing anything — the
        // real delay behind li's "5–10 s" after turning TUN back on.
        // The worker is a MAINTENANCE path for an installed service:
        // the diagnosis already happened before install (GUI button 3
        // / CLI `fix`), so it now reconciles through
        // ServiceReconciler, which applies directly
        // (ApplyDirectAsync: Scan gate, conflict/policy checks,
        // create, verification — no diagnosis, no probe). Smart
        // stays where it belongs: CLI `fix` (asserted above) and the
        // two GUI detection buttons, both unchanged.
        // (0.4.8: the loop moved to Core as ServiceWorkerLoop so tests
        // can drive it — Worker.cs is now a thin shell around it.)
        var loop = File.ReadAllText(Path.Combine(SrcDir(), "DnsFix.Core", "ServiceWorkerLoop.cs"));
        Assert.Contains("ServiceReconciler", loop);
        Assert.Contains("ReconcileOnceAsync(stoppingToken)", loop);
        Assert.DoesNotContain("FixAsync(null, dryRun: false, force: false, stoppingToken)", loop);
        Assert.Contains("ServiceWorkerLoop", Worker());
    }
}

/// <summary>0.4.7 tests, part 2 — the three stacked briefs after the
/// Install-fast fix: (1) 补丁状态 means the RULE is present, not
/// the service; (2) the rule was NOT auto-removed on TUN-off and
/// uninstall left it behind ("没有记录到自己的规则，不用删" while
/// {3B88A720-...} was still live in PowerShell); (3) li's hard
/// rule — "安装卸载实际状态都要有检测，不要瞎显示" — no
/// optimistic UI anywhere; (4) GUI Uninstall must clean like the
/// manual steps, including the ProgramData state/log folder; (5)
/// restore the verified 0.2.3 path instead of GUI-only shortcuts
/// (the regression test below is named after it).</summary>
public sealed class V047ScanDeleteTests
{
    private static string SrcDir()
    {
        var attr = typeof(V047Tests).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "DnsFixSrcDir");
        return attr?.Value is { } v ? Path.GetFullPath(v) : "";
    }

    private static string MainForm() => File.ReadAllText(Path.Combine(SrcDir(), "DnsFixGui", "MainForm.cs"));

    private static (Engine Engine, FakeWindowsSystem Fake, StateStore Store, string Dir, string Root) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-047b-" + Guid.NewGuid().ToString("N"));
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

    /// <summary>0.4.7: a WindowsSystem whose NRPT LISTING is blind
    /// (ListNrptRules returns [] — what li's machine does when the
    /// registry fallback misses a rule) while Get-by-GUID may still
    /// work, or may be blind too. Models the two failure modes
    /// behind the orphaned {3B88...} rule.</summary>
    private sealed class BlindListingWindowsSystem : IWindowsSystem
    {
        private readonly FakeWindowsSystem _inner;
        private readonly bool _blindList;
        private readonly bool _blindGetByGuid;
        public BlindListingWindowsSystem(FakeWindowsSystem inner, bool blindList, bool blindGetByGuid)
        {
            _inner = inner; _blindList = blindList; _blindGetByGuid = blindGetByGuid;
        }
        public bool IsWindows => _inner.IsWindows;
        public bool IsAdmin => _inner.IsAdmin;
        public bool IsDomainJoined() => _inner.IsDomainJoined();
        public bool GpoNrptPresent() => _inner.GpoNrptPresent();
        public IReadOnlyList<TunAdapterInfo> GetAdapters() => _inner.GetAdapters();
        public IReadOnlyList<CoreProcessInfo> GetProcesses(IReadOnlyList<string> names) => _inner.GetProcesses(names);
        public bool NrptListUsedRegistryFallback => _blindList || _inner.NrptListUsedRegistryFallback;
        public string? LastNrptListError => _blindList ? "ManagementException: 无效查询" : _inner.LastNrptListError;
        public bool LastGetByGuidUsedListFallback => _blindGetByGuid || _inner.LastGetByGuidUsedListFallback;
        public IReadOnlyList<NrptRule> ListNrptRules() => _blindList ? [] : _inner.ListNrptRules();
        public NrptRule? GetNrptRuleByGuid(string guid) => _blindGetByGuid ? null : _inner.GetNrptRuleByGuid(guid);
        public string CreateNrptRule(IReadOnlyList<string> servers, string comment) => _inner.CreateNrptRule(servers, comment);
        public void DeleteOwnRuleByGuid(string guid, string installId) => _inner.DeleteOwnRuleByGuid(guid, installId);
        public bool RouteMatches(string serverIp, int interfaceIndex) => _inner.RouteMatches(serverIp, interfaceIndex);
        public IDisposable? SubscribeInterfaceChange(Action onChange) => _inner.SubscribeInterfaceChange(onChange);
        public string ProgramFilesDir => _inner.ProgramFilesDir;
        public string ProgramDataDir => _inner.ProgramDataDir;
        public string ServiceName => _inner.ServiceName;
        public bool ServiceExists() => _inner.ServiceExists();
        public string ServiceStatus() => _inner.ServiceStatus();
        public string? ServiceBinaryPath() => _inner.ServiceBinaryPath();
        public void InstallService(string exePath) => _inner.InstallService(exePath);
        public void UninstallService() => _inner.UninstallService();
        public void StopService() => _inner.StopService();
        public void StartService() => _inner.StartService();
        public void SetServiceRecovery() => _inner.SetServiceRecovery();
    }

    // ---------- patch status = rule present ----------

    [Fact]
    public void PatchFlipLogLine_TunOff_IsExactAutoDeleteLine()
    {
        Assert.Equal("TUN 已关闭，规则已自动删除。",
            GuiPresenter.PatchFlipLogLine("开启", "关闭", "关闭", "Running"));
    }

    [Fact]
    public void PatchFlipLogLine_TunOn_IsExactAutoApplyLine()
    {
        Assert.Equal("TUN 已开启，规则已自动写好。",
            GuiPresenter.PatchFlipLogLine("关闭", "开启", "开启", "Running"));
    }

    [Fact]
    public void PatchFlipLogLine_GenericFlip_HasProperPunctuation()
    {
        // 0.4.6 printed "TUN 补丁：开启 → 关闭服务已停（装了，但
        // 现在没在跑）。" — missing "，" and "。" between 关闭 and
        // 服务已停. The fixed line has both, and the garbled join
        // "关闭服务" must not appear anywhere in it.
        var line = GuiPresenter.PatchFlipLogLine("开启", "关闭", "开启", "Stopped");
        Assert.Equal("TUN 补丁：开启 → 关闭，规则已不在。服务已停（装了，但现在没在跑）。", line);
        Assert.DoesNotContain("关闭服务", line);
        var line2 = GuiPresenter.PatchFlipLogLine("关闭", "开启", "关闭", "NotInstalled");
        Assert.Equal("TUN 补丁：关闭 → 开启，规则已生效。", line2);
        Assert.Null(GuiPresenter.PatchFlipLogLine("开启", "开启", "开启", "Running"));
    }

    // ---------- scan-on-delete ----------

    [Fact]
    public void FindOwnedRules_MarkerOnly_DisplayNameNeverIdentity()
    {
        // The scan finds OUR rules by Comment (Owner + InstallId)
        // and nothing else: a foreign rule sharing our DisplayName
        // is NOT ours, a rule with our comment but a non-GUID Name
        // is NOT ours, and a rule with our GUID but a tampered
        // comment is NOT ours.
        var installId = "f26ffcc5-a07d-44a0-b5b8-c90acf88027b";
        var own = new NrptRule("{3B88A720-061A-455A-A98F-B69F55180C2E}", NrptOwnership.DisplayName, ".",
            ["1.1.1.1"], NrptOwnership.BuildComment(installId), false);
        var sameLabel = new NrptRule("{11111111-1111-1111-1111-111111111111}", NrptOwnership.DisplayName, ".",
            ["1.1.1.1"], "Owner=SomebodyElse; InstallId=other", false);
        var nonGuidName = new NrptRule("not-a-guid", NrptOwnership.DisplayName, ".",
            ["1.1.1.1"], NrptOwnership.BuildComment(installId), false);
        var tampered = new NrptRule("{22222222-2222-2222-2222-222222222222}", NrptOwnership.DisplayName, ".",
            ["1.1.1.1"], "Owner=v2rayN-DNS-Fix; InstallId=tampered", false);
        var found = NrptOwnership.FindOwnedRules([own, sameLabel, nonGuidName, tampered], installId);
        Assert.Single(found);
        Assert.Equal(own.Name, found[0].Name);
    }

    [Fact]
    public async Task Unfix_ScanFindsRuleWithEmptyState_DeletesIt()
    {
        // LI'S EXACT CASE (uninstall log, 2026-12-10): the rule
        // {3B88...} was live in PowerShell, the state file had no
        // record of it, uninstall said "没有记录到自己的规则，不用
        // 删" and left it behind. The live scan must find it by
        // Comment marker and delete it even with an empty state.
        var (engine, fake, store, dir, _) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            store.WriteState(new InstallState(installId, null, [], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            var guid = "{3B88A720-061A-455A-A98F-B69F55180C2E}";
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1", "8.8.8.8"], NrptOwnership.BuildComment(installId), false));
            var lines = new List<string>();
            engine.LiveLog += lines.Add;
            var (ok, removed, msg) = await engine.UnfixAsync();
            Assert.True(ok, msg);
            Assert.Equal(1, removed);
            Assert.Contains("已删除自己的规则 1 条", msg);
            Assert.Empty(fake.Rules);
            Assert.Contains(lines, l => l.Contains(guid) && l.Contains("按备注找到的"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Unfix_ListingBlind_GetByGuidStillDeletes()
    {
        // The listing misses the rule entirely (registry fallback
        // blind), but the direct Get-by-GUID read still sees it.
        // Cleanup must delete it through that second read path —
        // not erase the record and walk away.
        var (_, fake, store, dir, _) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{3B88A720-061A-455A-A98F-B69F55180C2E}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1"], NrptOwnership.BuildComment(installId), false));
            var blind = new BlindListingWindowsSystem(fake, blindList: true, blindGetByGuid: false);
            var engine = new Engine(blind, store, new Settings());
            var (ok, removed, _) = await engine.UnfixAsync();
            Assert.True(ok);
            Assert.Equal(1, removed);
            Assert.Empty(fake.Rules);
            Assert.Null(store.ReadState()?.OwnRuleGuid);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Unfix_FullyBlindListing_KeepsRecord_AndWarns()
    {
        // Both reads are blind (listing misses the rule AND
        // Get-by-GUID fell back to the same listing). The old code
        // ERASED the record here (own is null → SaveStateAfterRemoval)
        // and orphaned the rule forever. The new code must KEEP the
        // record and warn — a later healthy listing can still find
        // and delete the rule, and the uninstaller can see the kept
        // record and refuse to claim "clean".
        var (_, fake, store, dir, _) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{3B88A720-061A-455A-A98F-B69F55180C2E}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1"], NrptOwnership.BuildComment(installId), false));
            var blind = new BlindListingWindowsSystem(fake, blindList: true, blindGetByGuid: true);
            var engine = new Engine(blind, store, new Settings());
            var lines = new List<string>();
            engine.LiveLog += lines.Add;
            var (ok, removed, msg) = await engine.UnfixAsync();
            Assert.True(ok, msg);
            Assert.Equal(0, removed);
            Assert.Single(fake.Rules);
            Assert.Equal(guid, store.ReadState()?.OwnRuleGuid);
            Assert.Contains("记录没清", msg);
            Assert.Contains(lines, l => l.Contains("没敢清记录"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RecoverStaleRule_TunOff_RemovesRuleByScan_EmptyState()
    {
        // The service worker's TUN-off path, with the 0.4.6 damage
        // already done (state lost the GUID, rule still live): the
        // worker must still remove exactly that rule by marker scan.
        var (engine, fake, store, dir, root) = Make();
        try
        {
            MakeReady(fake, root);
            var (applied, _) = await engine.ApplyDirectAsync(root);
            Assert.True(applied);
            Assert.Single(fake.Rules);
            var installId = store.GetOrCreateInstallId();
            store.WriteState(new InstallState(installId, null, [], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            TunOff(fake);
            Assert.True(engine.RecoverStaleRule(null));
            Assert.Empty(fake.Rules);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---------- 0.2.3 regression (brief 5) ----------

    [Fact]
    public async Task V023Regression_GuiInstall_TunOn_RulePresent_TunOff_RuleGone_UninstallClean()
    {
        // v0.2.3 WAS fully verified on li's real machine (11:35–
        // 11:36): service Running, rule auto-appeared with TUN on,
        // auto-removed with TUN off, uninstall deleted service +
        // rule — ONE code path, end to end (CLI install → service
        // worker writes the rule and records the GUID → worker
        // removes it on TUN-off → Uninstall reads the state and
        // deletes it). The GUI versions broke it by adding NEW
        // paths that bypassed it (GUI Install wrote the rule via
        // FixAsync, the service never knew about it). 0.4.7
        // restores the verified path: the GUI install writes through
        // the same Engine (which records the GUID in the same shared
        // state.json), the worker removes by scan even with an empty
        // state, and uninstall scans the live list. This test drives
        // that whole flow with the same Engine / ServiceInstaller /
        // Uninstall code the CLI uses — no GUI duplicate.
        var (engine, fake, store, dir, root) = Make();
        try
        {
            // GUI Install → TUN on → rule present, GUID recorded.
            MakeReady(fake, root);
            var (applied, msg) = await engine.ApplyDirectAsync(root);
            Assert.True(applied, msg);
            Assert.Single(fake.Rules);
            var ruleGuid = fake.Rules[0].Name;
            Assert.Equal(ruleGuid, store.ReadState()?.OwnRuleGuid);

            // TUN off → worker removes exactly that rule.
            TunOff(fake);
            Assert.True(engine.RecoverStaleRule(null));
            Assert.Empty(fake.Rules);

            // TUN on again → install writes it again.
            MakeReady(fake, root);
            (applied, _) = await engine.ApplyDirectAsync(root);
            Assert.True(applied);
            Assert.Single(fake.Rules);

            // 0.4.6 damage: the record is lost, the rule is live.
            var installId = store.GetOrCreateInstallId();
            store.WriteState(new InstallState(installId, null, [], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

            // TUN off again → worker STILL removes it (marker scan).
            TunOff(fake);
            Assert.True(engine.RecoverStaleRule(null));
            Assert.Empty(fake.Rules);

            // Uninstall → service gone, state gone, summary true.
            fake.ServiceInstalled = true;
            fake.ServiceRunning = true;
            var (ok, summary) = await GuiServiceControl.UninstallAsync(fake, engine, store);
            Assert.True(ok, summary);
            Assert.Contains("已卸载干净", summary);
            Assert.DoesNotContain("规则已删", summary); // already gone on TUN-off; must not claim a deletion
            Assert.Empty(fake.Rules);
            Assert.False(fake.ServiceExists());
            Assert.False(Directory.Exists(dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // ---------- GUI uninstall cleans like the manual steps (brief 6) ----------

    [Fact]
    public async Task GuiUninstall_RulePresent_EmptyState_CleansEverything_SummaryOnce()
    {
        // Brief 6 test: GUI Uninstall with a rule present but an
        // EMPTY state → rule gone, service gone, BOTH folders gone,
        // summary printed ONCE and true.
        var dataDir = Path.Combine(Path.GetTempPath(), "dnsfix-047u-data-" + Guid.NewGuid().ToString("N"));
        var pfDir = Path.Combine(Path.GetTempPath(), "dnsfix-047u-pf-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dataDir);
        var fake = new FakeWindowsSystem { ProgramFilesDir = pfDir };
        try
        {
            var installDir = Path.Combine(pfDir, ServiceInstaller.InstallDirName);
            Directory.CreateDirectory(installDir);
            File.WriteAllText(Path.Combine(installDir, "DnsFix.exe"), "fake exe");
            var installId = store.GetOrCreateInstallId();
            store.WriteState(new InstallState(installId, null, [], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            var guid = "{3B88A720-061A-455A-A98F-B69F55180C2E}";
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1", "8.8.8.8"], NrptOwnership.BuildComment(installId), false));
            fake.ServiceInstalled = true;
            fake.ServiceRunning = true;
            var engine = new Engine(fake, store, new Settings());
            var lines = new List<string>();
            // The real GUI gets BOTH channels: step lines through
            // the log callback AND Engine lines through LiveLog
            // (MainForm subscribes to it). The GUID line comes from
            // Engine.Log, so the test must subscribe too.
            engine.LiveLog += lines.Add;
            var (ok, msg) = await GuiServiceControl.UninstallAsync(fake, engine, store, log: lines.Add);
            Assert.True(ok, msg);
            // The exact canonical summary, once: returned, never logged.
            Assert.Equal("已卸载干净：服务已删，规则已删，安装文件夹已删，状态已清。", msg);
            Assert.Equal(0, lines.Count(l => l.Contains("已卸载干净")));
            // Every step verified by re-reading, not claimed.
            Assert.Empty(fake.Rules);
            Assert.False(fake.ServiceExists());
            Assert.False(fake.ServiceRunning);
            Assert.False(Directory.Exists(installDir));
            Assert.False(Directory.Exists(dataDir));
            // Live lines for each step, with real values.
            Assert.Contains(lines, l => l.Contains("正在停止服务"));
            Assert.Contains(lines, l => l.Contains("服务已停（已确认）"));
            Assert.Contains(lines, l => l.Contains(guid));
            Assert.Contains(lines, l => l.Contains("正在删除服务"));
            Assert.Contains(lines, l => l.Contains("服务已删（已确认）"));
            Assert.Contains(lines, l => l.Contains("正在删除安装文件夹"));
            Assert.Contains(lines, l => l.Contains("正在删除状态文件夹"));
        }
        finally
        {
            if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);
            if (Directory.Exists(pfDir)) Directory.Delete(pfDir, true);
        }
    }

    [Fact]
    public async Task GuiUninstall_DeleteFails_AbortsBeforeServiceDelete_NoFalseClaim()
    {
        // Brief 4 test: uninstall with the rule still present after
        // the delete attempt → status stays 开启 (rule present) and
        // the summary does NOT claim deletion; the service is NOT
        // deleted (orphan protection).
        var (engine, fake, store, dir, _) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{3B88A720-061A-455A-A98F-B69F55180C2E}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1"], NrptOwnership.BuildComment(installId), false));
            fake.ServiceInstalled = true;
            fake.ServiceRunning = true;
            fake.FailDeleteOwnRule = true;
            var (ok, msg) = await GuiServiceControl.UninstallAsync(fake, engine, store);
            Assert.False(ok);
            Assert.Contains("删不掉", msg);
            Assert.DoesNotContain("已卸载干净", msg);
            Assert.DoesNotContain("规则已删", msg);
            Assert.Single(fake.Rules);
            Assert.True(fake.ServiceExists());
            // And the status a refresh would show is still 开启:
            // the rule is present, whatever the service is doing.
            var snap = await engine.DetectAsync(null, default, includeTimings: false);
            Assert.Equal("开启", GuiPresenter.Lines(snap).ServiceValue);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // ---------- no optimistic UI (brief 4) ----------

    [Fact]
    public async Task Install_RuleWriteFails_StatusStaysOff()
    {
        // Brief 4 test: install with the rule write failing → the
        // status stays 关闭. The failure is reported, never a false
        // "已修复".
        var (engine, fake, store, dir, root) = Make();
        try
        {
            MakeReady(fake, root);
            fake.ThrowOnCreateNrptRule = new InvalidOperationException("simulated CIM Add failure");
            var (applied, msg) = await engine.ApplyDirectAsync(root);
            Assert.False(applied, msg);
            Assert.Empty(fake.Rules);
            Assert.Null(store.ReadState()?.OwnRuleGuid);
            var snap = await engine.DetectAsync(null, default, includeTimings: false);
            Assert.Null(snap.OwnRule);
            Assert.Equal("关闭", GuiPresenter.Lines(snap).ServiceValue);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MainForm_InstallVerifiesBothLive_NoOptimisticFlag()
    {
        // li: "安装卸载实际状态都要有检测，不要瞎显示". After
        // Install the form re-reads the REAL state — service
        // actually Running AND rule actually present in a fresh
        // listing — before printing "已修复", and logs the real
        // failure ("服务没在跑" / "复查没找到规则") otherwise. And
        // it never sets _serviceInstalled=true from Install's
        // return: the flag comes only from RefreshAsync's live
        // ServiceStatus().
        var form = MainForm();
        Assert.Contains("snap2.OwnRule is null", form);
        Assert.Contains("svc2 != \"Running\"", form);
        Assert.Contains("服务没在跑", form);
        Assert.Contains("复查没找到规则", form);
        Assert.DoesNotContain("_serviceInstalled = true;", form);
    }

    [Fact]
    public void RefreshAsync_ReadsLiveState_NotCachedFlag()
    {
        // The refresh re-reads live NRPT + live service state on
        // every run and derives the status from the snapshot — no
        // cached flag, no service-status argument any more.
        var form = MainForm();
        Assert.Contains("GuiPresenter.Lines(snap)", form);
        Assert.Contains("_engine.DetectAsync(null, default, includeTimings: false)", form);
        Assert.DoesNotContain("GuiPresenter.Lines(snap, serviceStatus)", form);
        Assert.Contains("PatchFlipLogLine(", form);
        Assert.Contains("_suppressPatchFlipLog = true;", form);
        Assert.DoesNotContain("ServiceValue}{GuiPresenter.ServiceChangeDetail", form);
    }
}
