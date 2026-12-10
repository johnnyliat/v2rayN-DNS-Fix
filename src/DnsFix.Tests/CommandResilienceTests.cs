using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>Item 9 of the 0.2.1 audit: every command must survive a failure
/// in each dependency it reaches, with the operation named in the message —
/// never a bare error, never a misleading success. These tests drive the
/// real Engine against the fake system, including a READY scan fixture
/// (adapter "lo" is a real Linux NIC here, so GetInterfaceIndex resolves;
/// the TUN config is a minimal Xray tun inbound).</summary>
public sealed class CommandResilienceTests
{
    private static (Engine Engine, FakeWindowsSystem Fake, StateStore Store, string Dir, string Root) Make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-cmd-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem();
        return (new Engine(fake, store, new Settings()), fake, store, dir, Path.Combine(dir, "v2rayn"));
    }

    /// <summary>Build a READY scan: GUI + Xray child + tun config + up
    /// adapter whose gateway IP and DNS the fake route check accepts.</summary>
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
    public async Task Fix_WithReadyScan_AndListNrptRulesFailure_RefusesWithCallNamed()
    {
        var (engine, fake, _, dir, root) = Make();
        try
        {
            MakeReady(fake, root);
            fake.ThrowOnListNrptRules = new InvalidOperationException(
                "PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) failed: 无效查询");
            var (applied, msg) = await engine.FixAsync(root, dryRun: false, force: true);
            Assert.False(applied);
            Assert.Contains("PS_DnsClientNrptRule.Get", msg);
            Assert.Contains("Refusing to modify NRPT", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Fix_WithReadyScan_AndPolicyCheckFailure_RefusesWithCallNamed()
    {
        var (engine, fake, _, dir, root) = Make();
        try
        {
            MakeReady(fake, root);
            fake.ThrowOnPolicyCheck = new InvalidOperationException(
                "IsDomainJoined failed: SELECT PartOfDomain FROM Win32_ComputerSystem (root\\CIMV2) failed: 无效查询");
            var (applied, msg) = await engine.FixAsync(root, dryRun: false, force: true);
            Assert.False(applied);
            Assert.Contains("Win32_ComputerSystem", msg);
            Assert.Contains("Refusing to modify NRPT", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Detect_WithPolicyCheckFailure_SurvivesWithConflictNamed()
    {
        var (engine, fake, _, dir, _) = Make();
        try
        {
            fake.ThrowOnPolicyCheck = new InvalidOperationException(
                "GpoNrptPresent failed: reading HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows NT\\DNSClient\\DnsPolicyConfig failed: access denied");
            var snap = await engine.DetectAsync(null);
            Assert.NotNull(snap);
            Assert.Contains(snap.Conflicts, c => c.Kind == "PolicyCheck");
            Assert.Contains("GpoNrptPresent", snap.Notes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Unfix_WithListNrptRulesFailure_SurvivesWithoutThrowing()
    {
        var (engine, fake, store, dir, _) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{" + Guid.NewGuid().ToString("D") + "}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            fake.ThrowOnListNrptRules = new InvalidOperationException(
                "PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) failed: 无效查询");
            var (ok, _, msg) = await engine.UnfixAsync();
            Assert.False(ok);
            Assert.Contains("删不掉", msg);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RecoverStaleRule_WithListNrptRulesFailure_ReturnsFalseWithoutThrowing()
    {
        var (engine, fake, store, dir, _) = Make();
        try
        {
            var installId = store.GetOrCreateInstallId();
            var guid = "{" + Guid.NewGuid().ToString("D") + "}";
            store.WriteState(new InstallState(installId, guid, ["1.1.1.1"], "Smart",
                null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            File.WriteAllText(Path.Combine(dir, "dirty.flag"), "dirty");
            fake.ThrowOnListNrptRules = new InvalidOperationException(
                "PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) failed: 无效查询");
            Assert.False(engine.RecoverStaleRule(null));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Status_NeedsNoWindowsCalls_AndSurvivesPolicyFailure()
    {
        var (engine, fake, _, dir, _) = Make();
        try
        {
            fake.ThrowOnPolicyCheck = new InvalidOperationException("boom");
            fake.ThrowOnListNrptRules = new InvalidOperationException("boom");
            var status = engine.Status();
            Assert.Contains("State machine", status);
        }
        finally { Directory.Delete(dir, true); }
    }
}
