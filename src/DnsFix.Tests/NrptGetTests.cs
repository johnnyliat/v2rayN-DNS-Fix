using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.2.1 tests for the NRPT Get-method rewrite.
/// The real CIM calls cannot run on Linux (RequireWindows), so these test
/// the pure parsing the CIM path now depends on, plus the detect resilience
/// that v0.2.0 lacked: a ListNrptRules failure must not lose the scan result.
/// The CIM Get call itself (list-all with Name unset, Get-by-Name with
/// Name = string[], ReturnValue handling) still needs li's Windows machine.
/// </summary>
public sealed class NrptParsingTests
{
    [Fact]
    public void ParseCmdletOutput_Null_IsEmpty()
    {
        Assert.Empty(NrptParsing.ParseCmdletOutput(null));
    }

    [Fact]
    public void ParseRuleFields_ArrayNamespaceAndServers()
    {
        var r = NrptParsing.ParseRuleFields("{11111111-1111-1111-1111-111111111111}",
            new[] { "." }, new[] { "1.1.1.1", "8.8.8.8" }, "v2rayN TUN DNS Fix",
            "Owner=v2rayN-DNS-Fix; InstallId=x", false);
        Assert.NotNull(r);
        Assert.Equal(".", r!.Namespace);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], r.NameServers);
    }

    [Fact]
    public void ParseRuleFields_SingleStringNamespace_IsAccepted()
    {
        var r = NrptParsing.ParseRuleFields("{11111111-1111-1111-1111-111111111111}",
            ".", "1.1.1.1", null, null, false);
        Assert.NotNull(r);
        Assert.Equal(".", r!.Namespace);
        Assert.Equal(["1.1.1.1"], r.NameServers);
    }

    [Fact]
    public void ParseRuleFields_MultiNamespaceContainingDot_ReportsDot()
    {
        // Conflict detection keys on "." — a rule covering "." must not hide
        // behind a joined multi-namespace string.
        var r = NrptParsing.ParseRuleFields("{11111111-1111-1111-1111-111111111111}",
            new[] { "corp.example", "." }, new[] { "10.0.0.1" }, null, null, true);
        Assert.NotNull(r);
        Assert.Equal(".", r!.Namespace);
        Assert.True(r.FromGroupPolicy);
    }

    [Fact]
    public void ParseRuleFields_NoName_IsNull()
    {
        Assert.Null(NrptParsing.ParseRuleFields(null, new[] { "." }, new[] { "1.1.1.1" }, null, null, false));
        Assert.Null(NrptParsing.ParseRuleFields("  ", new[] { "." }, new[] { "1.1.1.1" }, null, null, false));
    }

    [Fact]
    public void ParseGenericDnsServers_SemicolonString_Splits()
    {
        Assert.Equal(["1.1.1.1", "8.8.8.8"],
            NrptParsing.ParseGenericDnsServers("1.1.1.1; 8.8.8.8"));
        Assert.Equal(["1.1.1.1"],
            NrptParsing.ParseGenericDnsServers("1.1.1.1;"));
        Assert.Empty(NrptParsing.ParseGenericDnsServers(null));
        Assert.Empty(NrptParsing.ParseGenericDnsServers(""));
    }

    [Fact]
    public void ParseRegistryRule_LocalRule()
    {
        var r = NrptParsing.ParseRegistryRule("{22222222-2222-2222-2222-222222222222}",
            new[] { "." }, "1.1.1.1;8.8.8.8", "v2rayN TUN DNS Fix",
            "Owner=v2rayN-DNS-Fix; InstallId=x", false);
        Assert.NotNull(r);
        Assert.Equal("{22222222-2222-2222-2222-222222222222}", r!.Name);
        Assert.Equal(".", r.Namespace);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], r.NameServers);
        Assert.False(r.FromGroupPolicy);
    }

    [Fact]
    public void ParseRegistryRule_GpoRule_IsMarked()
    {
        var r = NrptParsing.ParseRegistryRule("{33333333-3333-3333-3333-333333333333}",
            new[] { ".corp.example" }, "10.0.0.1", null, null, true);
        Assert.NotNull(r);
        Assert.True(r!.FromGroupPolicy);
        Assert.Equal(".corp.example", r.Namespace);
    }

    [Fact]
    public void ParseRegistryRule_NoNamespace_IsSkipped()
    {
        Assert.Null(NrptParsing.ParseRegistryRule("{44444444-4444-4444-4444-444444444444}",
            null, "1.1.1.1", null, null, false));
        Assert.Null(NrptParsing.ParseRegistryRule("{44444444-4444-4444-4444-444444444444}",
            Array.Empty<string>(), "1.1.1.1", null, null, false));
    }
}

public sealed class DetectResilienceTests
{
    [Fact]
    public async Task Detect_Survives_ListNrptRulesFailure()
    {
        // v0.2.0 regression: on li's machine detect crashed with a bare
        // "ERROR: 无效查询" and the scan result was lost. Now detect must
        // return a snapshot, keep rules empty, and NAME the failing call.
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-nrpt-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem
        {
            // Any exception type proves the point: detect catches Exception
            // generically. InvalidOperationException avoids a CA1416
            // (ManagementException is Windows-only) in the net8.0 test build;
            // the message preserved in the snapshot is what li will read.
            ThrowOnListNrptRules = new InvalidOperationException("无效查询"),
        };
        try
        {
            var engine = new Engine(fake, store, new Settings());
            var snap = await engine.DetectAsync(null);
            Assert.NotNull(snap);
            Assert.Empty(snap.NrptRules);
            Assert.Contains("PS_DnsClientNrptRule.Get", snap.Notes);
            Assert.Contains("无效查询", snap.Notes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Detect_WithWorkingList_StillReportsRules()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-nrpt-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem();
        fake.Rules.Add(new NrptRule("{55555555-5555-5555-5555-555555555555}",
            "Other", ".", ["10.0.0.1"], "someone else", false));
        try
        {
            var engine = new Engine(fake, store, new Settings());
            var snap = await engine.DetectAsync(null);
            Assert.Single(snap.NrptRules);
            Assert.DoesNotContain("NRPT list unavailable", snap.Notes);
        }
        finally { Directory.Delete(dir, true); }
    }
}
