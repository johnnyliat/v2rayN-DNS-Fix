using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.4.0 GUI logic tests. The window itself cannot run on this
/// Linux VM, so everything the form displays or decides lives in Core
/// (GuiPresenter / GuiServiceControl / LogBuffer) and is tested here with
/// the fake system. The form is a thin shell: it calls these methods and
/// shows what they return — no NRPT logic in the UI layer.</summary>
public sealed class GuiPresenterTests
{
    private static DetectSnapshot Snap(
        string? v2rayn = "D:\\v2rayN\\v2rayN.exe",
        TunAdapterInfo? tun = null,
        NrptRule? own = null,
        List<DnsTiming>? timings = null,
        string notes = "")
    {
        var adapters = tun is null ? new List<TunAdapterInfo>() : new List<TunAdapterInfo> { tun };
        return new DetectSnapshot(
            DateTimeOffset.UtcNow, "Microsoft Windows 10.0.26300", true, true,
            adapters, adapters, v2rayn, "xray.exe", null, [],
            TunCore.Xray, own is null ? [] : [own], own, [],
            timings ?? [], [], notes);
    }

    private static TunAdapterInfo TunUp() => new(
        "xray_tun", "xray_tun", true, ["172.18.0.1"], [], ["1.1.1.1", "8.8.8.8"], TunCore.Xray);

    private static TunAdapterInfo TunDown() => new(
        "xray_tun", "xray_tun", false, ["172.18.0.1"], [], ["1.1.1.1", "8.8.8.8"], TunCore.Xray);

    private static NrptRule OwnRule() => new(
        "{3B88A720-061A-455A-A98F-B69F55180C2E}", NrptOwnership.DisplayName, ".",
        ["1.1.1.1", "8.8.8.8"], NrptOwnership.BuildComment("f26ffcc5-a07d-44a0-b5b8-c90acf88027b"), false);

    [Fact]
    public void StatusLines_TunUp_RulePresent_BothOn()
    {
        // 0.4.7: 补丁状态 = 规则在不在, not the service. TUN up
        // and our rule present = both 开启.
        var lines = GuiPresenter.Lines(Snap(tun: TunUp(), own: OwnRule()));
        Assert.Equal("v2rayN TUN 开关状态", lines.TunName);
        Assert.Equal("开启", lines.TunValue);
        Assert.Equal("v2rayN TUN 补丁状态", lines.ServiceName);
        Assert.Equal("开启", lines.ServiceValue);
    }

    [Fact]
    public void StatusLines_TunDown_NoRule_BothOff()
    {
        var lines = GuiPresenter.Lines(Snap(tun: TunDown()));
        Assert.Equal("关闭", lines.TunValue);
        Assert.Equal("关闭", lines.ServiceValue);
    }

    [Fact]
    public void StatusLines_ServiceRunning_NoRule_IsOff()
    {
        // 0.4.7 (li: TUN off, status still 开启): the service stays
        // installed and running while TUN is off, waiting to
        // re-apply — so service Running + NO rule must read 关闭.
        // The old service-based value read 开启 here and misled him.
        var lines = GuiPresenter.Lines(Snap(tun: TunUp()));
        Assert.Equal("开启", lines.TunValue);
        Assert.Equal("关闭", lines.ServiceValue);
        Assert.Contains("已停", GuiPresenter.ServiceChangeDetail("Stopped"));
        Assert.Contains("还没装", GuiPresenter.ServiceChangeDetail("NotInstalled"));
    }

    [Fact]
    public void StatusLines_RulePresent_IsOn_RegardlessOfService()
    {
        // The rule is what affects DNS: present = 开启, and Lines
        // takes no service input at all any more, so no service
        // state can flip it.
        var lines = GuiPresenter.Lines(Snap(tun: TunDown(), own: OwnRule()));
        Assert.Equal("关闭", lines.TunValue);
        Assert.Equal("开启", lines.ServiceValue);
    }

    [Fact]
    public void StatusLines_Values_AreOnlyOnOrOff()
    {
        // No ✓/✗, no other words: the value column holds exactly
        // 开启 or 关闭.
        foreach (var own in new NrptRule?[] { null, OwnRule() })
        {
            foreach (var tun in new[] { TunUp(), TunDown() })
            {
                var lines = GuiPresenter.Lines(Snap(tun: tun, own: own));
                Assert.True(lines.TunValue is "开启" or "关闭");
                Assert.True(lines.ServiceValue is "开启" or "关闭");
                Assert.DoesNotContain("✓", lines.TunValue + lines.ServiceValue);
                Assert.DoesNotContain("✗", lines.TunValue + lines.ServiceValue);
            }
        }
    }

    [Fact]
    public void NoV2rayN_TunLine_IsOff()
    {
        var lines = GuiPresenter.Lines(Snap(v2rayn: null));
        Assert.Equal("关闭", lines.TunValue);
    }
}

public sealed class GuiServiceControlTests
{
    private static (FakeWindowsSystem Fake, StateStore Store, string Dir) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-gui-" + Guid.NewGuid().ToString("N"));
        return (new FakeWindowsSystem(), new StateStore(dir), dir);
    }

    [Fact]
    public void StartService_NotInstalled_SaysInstallFirst()
    {
        var (fake, _, dir) = Make();
        try
        {
            var (ok, msg) = GuiServiceControl.StartService(fake);
            Assert.False(ok);
            Assert.Contains("还没装", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void StartService_AlreadyRunning_SaysSo()
    {
        var (fake, _, dir) = Make();
        try
        {
            fake.ServiceInstalled = true;
            fake.ServiceRunning = true;
            var (ok, msg) = GuiServiceControl.StartService(fake);
            Assert.True(ok);
            Assert.Contains("已经在跑", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PausePreview_NoInstallId_IsEmptyAndSafe()
    {
        var (fake, store, dir) = Make();
        try
        {
            fake.Rules.Add(new NrptRule("{11111111-1111-1111-1111-111111111111}",
                "Someone Else", ".", ["9.9.9.9"], "Owner=Other; InstallId=z", false));
            Assert.Empty(GuiServiceControl.PausePreview(fake, store));
            var (removed, _) = GuiServiceControl.PauseAndRecover(fake, store);
            Assert.Equal(0, removed);
            Assert.Single(fake.Rules); // foreign rule untouched
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void PauseApply_RemovesOnlyOwnRule()
    {
        var (fake, store, dir) = Make();
        try
        {
            var id = store.GetOrCreateInstallId();
            fake.Rules.Add(new NrptRule("{22222222-2222-2222-2222-222222222222}",
                "v2rayN TUN DNS Fix", ".", ["1.1.1.1", "8.8.8.8"],
                NrptOwnership.BuildComment(id), false));
            fake.Rules.Add(new NrptRule("{33333333-3333-3333-3333-333333333333}",
                "Someone Else", ".", ["9.9.9.9"], "Owner=Other; InstallId=z", false));
            var preview = GuiServiceControl.PausePreview(fake, store);
            Assert.Single(preview);
            var (removed, msg) = GuiServiceControl.PauseAndRecover(fake, store);
            Assert.Equal(1, removed);
            Assert.Contains("1 条", msg);
            Assert.Single(fake.Rules); // only the foreign rule remains
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ReadLogTail_MissingLog_IsNotAnError()
    {
        var (_, store, dir) = Make();
        try
        {
            var lines = GuiServiceControl.ReadLogTail(store, 50);
            Assert.Single(lines);
            Assert.Contains("暂无日志", lines[0]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ReadLogTail_ReturnsLastLinesOnly()
    {
        var (_, store, dir) = Make();
        try
        {
            File.WriteAllLines(store.LogPath,
                Enumerable.Range(1, 60).Select(i => $"line {i}"));
            var lines = GuiServiceControl.ReadLogTail(store, 50);
            Assert.Equal(50, lines.Count);
            Assert.Equal("line 11", lines[0]);
            Assert.Equal("line 60", lines[^1]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Detect_LightRefresh_HasNoTimings()
    {
        // 0.3.0 final review: the GUI 5 s timer must not re-run DNS
        // timings (a sample can take ~11 s when the stall reproduces).
        var (fake, store, dir) = Make();
        try
        {
            var engine = new Engine(fake, store, new Settings());
            var snap = await engine.DetectAsync(null, default, includeTimings: false);
            Assert.Empty(snap.Timings);
        }
        finally { Directory.Delete(dir, true); }
    }
}

/// <summary>0.3.0 final-review tests: FixAsync must return early when our
/// rule is already applied (no probe, no Smart diagnosis) — otherwise the
/// service re-diagnoses every 5 s forever. Fixture copied from
/// CommandResilienceTests (READY scan: GUI + Xray child + tun config).</summary>
public sealed class FixEarlyReturnTests
{
    private static (Engine Engine, FakeWindowsSystem Fake, StateStore Store, string Dir, string Root) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-early-" + Guid.NewGuid().ToString("N"));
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
    public async Task Fix_RuleAlreadyApplied_ReturnsEarlyWithoutDiagnosis()
    {
        var (engine, fake, store, dir, root) = Make();
        try
        {
            MakeReady(fake, root);
            var installId = store.GetOrCreateInstallId();
            var guid = "{" + Guid.NewGuid().ToString("D") + "}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".",
                ["1.1.1.1"], NrptOwnership.BuildComment(installId), false));
            // force:false = Smart mode. Before the 0.3.0 early return this
            // would run the full diagnosis (real DNS lookups on this VM);
            // now it must return from the already-applied check instead,
            // and must not create a second rule.
            var (applied, msg) = await engine.FixAsync(root, dryRun: false, force: false);
            Assert.True(applied);
            Assert.Contains("Already applied", msg);
            Assert.Single(fake.Rules);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Uninstall_NoServiceNoRule_Succeeds()
    {
        var (_, fake, store, dir, _) = Make();
        try
        {
            var engine = new Engine(fake, store, new Settings());
            var (ok, msg) = await GuiServiceControl.UninstallAsync(fake, engine, store);
            Assert.True(ok);
            Assert.Contains("已卸载", msg);
            // 0.4.7: nothing was ever installed, so the rule could
            // not be verified by marker scan — the summary must say
            // so instead of claiming "规则已删".
            Assert.Contains("规则没法确认", msg);
            Assert.DoesNotContain("规则已删", msg);
        }
        // 0.4.7: UninstallAsync deletes the ProgramData dir itself
        // (the temp dir here), so the cleanup must not assume it
        // still exists.
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
