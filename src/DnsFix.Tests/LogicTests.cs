using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

public sealed class DnsCandidateTests
{
    [Fact]
    public void LiveAdapter_Wins_OverConfig_OverTemplate()
    {
        var c = DnsCandidateResolver.Resolve(["1.1.1.1"], ["8.8.8.8"], TunCore.Xray, null);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], c.Select(x => x.Address).ToList());
        Assert.Equal(DnsSource.LiveAdapter, c[0].Source);
        Assert.Equal(DnsSource.RunningCoreConfig, c[1].Source);
    }

    [Fact]
    public void NoLiveOrConfig_Xray_FallsBackToTemplate()
    {
        var c = DnsCandidateResolver.Resolve([], [], TunCore.Xray, null);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], c.Select(x => x.Address).ToList());
        Assert.All(c, x => Assert.Equal(DnsSource.TemplateDefault, x.Source));
    }

    [Fact]
    public void NoLiveOrConfig_UnknownCore_HasNoCandidate()
    {
        Assert.Empty(DnsCandidateResolver.Resolve([], [], TunCore.Unknown, null));
    }

    [Fact]
    public void SingBox_Derives_DnsAddress_FromTunAddress()
    {
        Assert.Equal("172.18.0.2", DnsCandidateResolver.DeriveSingBoxDnsAddress("172.18.0.1/30"));
        Assert.Equal("fdfe:dcba:9876::2", DnsCandidateResolver.DeriveSingBoxDnsAddress("fdfe:dcba:9876::1/126"));
    }

    [Fact]
    public void Ipv6Candidate_IsAccepted_NotRejected()
    {
        // Improvement over the C++ alpha (IPv4-only): an IPv6 TUN DNS is a
        // valid candidate. AAAA records do not need an IPv6 server, but if the
        // adapter declares one, we use it.
        var c = DnsCandidateResolver.Resolve(["fdfe:dcba:9876::2"], [], TunCore.SingBox, "fdfe:dcba:9876::1/126");
        Assert.Contains(c, x => x.Address == "fdfe:dcba:9876::2");
    }

    [Fact]
    public void Hostnames_AreNeverCandidates()
    {
        var c = DnsCandidateResolver.Resolve(["dns.example.com"], [], TunCore.Xray, null);
        Assert.DoesNotContain(c, x => x.Address == "dns.example.com");
    }
}

public sealed class StateMachineTests
{
    [Fact]
    public void HappyPath_Off_To_On()
    {
        var s = TunState.Off;
        Assert.True(StateMachine.TryTransition(ref s, TunState.Starting));
        Assert.True(StateMachine.TryTransition(ref s, TunState.Verifying));
        Assert.True(StateMachine.TryTransition(ref s, TunState.On));
        Assert.True(StateMachine.TryTransition(ref s, TunState.Stopping));
        Assert.True(StateMachine.TryTransition(ref s, TunState.Off));
    }

    [Fact]
    public void IllegalTransition_IsRejected()
    {
        var s = TunState.Off;
        Assert.False(StateMachine.TryTransition(ref s, TunState.On)); // cannot skip Starting/Verifying
        Assert.Equal(TunState.Off, s);
    }

    [Fact]
    public void StaleAdapter_IsUnknown_NotOn()
    {
        // Adapter up but core gone = leftover adapter. Must not be treated as On.
        Assert.Equal(TunState.Unknown, StateMachine.Evaluate(tunAdapterUp: true, coreProcessRunning: false, dnsEntryReachable: false, TunState.On));
    }

    [Fact]
    public void AllGone_FromOn_GoesStopping()
    {
        Assert.Equal(TunState.Stopping, StateMachine.Evaluate(false, false, false, TunState.On));
    }
}

public sealed class ScanDecisionTests
{
    [Fact]
    public void ZeroCandidates_IsWait()
    {
        var r = TunScanner.Decide([], ["no core"], null);
        Assert.Equal("WAIT", r.Verdict);
    }

    [Fact]
    public void OneCandidate_IsReady()
    {
        var c = new ScanCandidate("xray.exe", 1, "xray_tun", 5, Guid.Empty, ["1.1.1.1"], "READY|1|5|1.1.1.1|xray_tun|0");
        Assert.Equal("READY", TunScanner.Decide([c], [], null).Verdict);
    }

    [Fact]
    public void TwoCandidates_IsAmbiguous()
    {
        var a = new ScanCandidate("xray.exe", 1, "xray_tun", 5, Guid.Empty, ["1.1.1.1"], "READY|1|5|1.1.1.1|xray_tun|0");
        var b = new ScanCandidate("sing-box.exe", 2, "singbox_tun", 6, Guid.Empty, ["172.18.0.2"], "READY|2|6|172.18.0.2|singbox_tun|0");
        Assert.Equal("AMBIGUOUS", TunScanner.Decide([a, b], [], null).Verdict);
    }

    [Fact]
    public void AliasRegex_RejectsBadNames()
    {
        Assert.False(TunScanner.IsValidAlias("xray tun"));   // space
        Assert.False(TunScanner.IsValidAlias(""));            // empty
        Assert.True(TunScanner.IsValidAlias("xray_tun"));
        Assert.True(TunScanner.IsValidAlias("singbox_tun"));
    }

    [Fact]
    public void ConfigArg_ExtractsQuotedAbsolutePath()
    {
        var arg = TunScanner.ExtractConfigArg(@"xray.exe run -c ""C:\v2rayN\binConfigs\config.json""");
        Assert.Equal(@"C:\v2rayN\binConfigs\config.json", arg);
    }
}

public sealed class CoreConfigReaderTests
{
    [Fact]
    public void XrayTunDns_IsRead_AndNothingElseIsKept()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
                {"inbounds":[
                  {"protocol":"tun","settings":{"name":"xray_tun","gateway":["172.18.0.1/30"],"dns":["1.1.1.1","8.8.8.8"]}},
                  {"protocol":"vmess","settings":{"address":"secret.example.com","password":"must-not-be-read"}}
                ]}
                """);
            var (core, dns, gw, name) = CoreConfigReader.ReadTunInfo(path);
            Assert.Equal(TunCore.Xray, core);
            Assert.Equal(["1.1.1.1", "8.8.8.8"], dns);
            Assert.Equal("172.18.0.1/30", gw);
            Assert.Equal("xray_tun", name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SingBoxTun_IsRead()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
                {"inbounds":[{"type":"tun","interface_name":"singbox_tun","address":["172.18.0.1/30","fdfe:dcba:9876::1/126"] }]}
                """);
            var (core, dns, addr, name) = CoreConfigReader.ReadTunInfo(path);
            Assert.Equal(TunCore.SingBox, core);
            Assert.Equal("172.18.0.1/30", addr);
            Assert.Equal("singbox_tun", name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NoTunInbound_IsUnknown()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """{"inbounds":[{"protocol":"socks","settings":{}}]}""");
            var (core, _, _, _) = CoreConfigReader.ReadTunInfo(path);
            Assert.Equal(TunCore.Unknown, core);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public sealed class DnsStatsTests
{
    [Fact]
    public void P50_P95_TimeoutRate_AreComputed()
    {
        var samples = new List<DnsTiming>
        {
            new("a.com", "A_AAAA", 100, true, null),
            new("a.com", "A_AAAA", 200, true, null),
            new("a.com", "A_AAAA", 11000, true, null),
            new("a.com", "A", 1, true, null),
        };
        var s = DnsStats.Compute(samples, "A_AAAA", 3000);
        Assert.Equal(3, s.Samples);
        Assert.Equal(1, s.Timeouts);
        Assert.Equal(11000, s.MaxMs);
        Assert.Equal(100, s.MinMs);
    }
}

public sealed class EngineFakeTests
{
    private static (Engine Engine, FakeWindowsSystem Fake, string Dir) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-eng-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem();
        return (new Engine(fake, store, new Settings()), fake, dir);
    }

    [Fact]
    public async Task Fix_WithNoTun_Refuses()
    {
        var (engine, _, dir) = Make();
        try
        {
            var (applied, msg) = await engine.FixAsync(null, dryRun: false, force: true);
            Assert.False(applied);
            Assert.Contains("WAIT", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Unfix_WithNoRecordedRule_ReportsNothingToDo()
    {
        var (engine, _, dir) = Make();
        try
        {
            // 0.4.7: no install record at all is "nothing to do",
            // not a failure — UnfixAsync returns Ok=true with 0
            // removed (the old code returned false here, which the
            // CLI treated as "rule could not be removed").
            var (ok, removed, msg) = await engine.UnfixAsync();
            Assert.True(ok);
            Assert.Equal(0, removed);
            Assert.Contains("没有安装记录", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RecoverStaleRule_WithNoRule_IsNoop()
    {
        var (engine, _, dir) = Make();
        try { Assert.True(engine.RecoverStaleRule(null)); }
        finally { Directory.Delete(dir, true); }
    }
}
