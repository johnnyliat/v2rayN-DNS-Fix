using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>0.2.2 tests. Two fixes only, both proven here without Windows:
/// (1) the default Smart/detect probe domains are now antigravity-first —
///     accounts.google.com / chatgpt.com are cache-fast on li's machine
///     (0-16 ms) so Smart said NOT REPRODUCED while antigravity was 11 s
///     slow; li decreed antigravity.google. the standard test domain.
/// (2) a CIM Get failure that forces the registry fallback is no longer
///     swallowed — detect must print the actual cause via
///     IWindowsSystem.LastNrptListError.
/// The CIM Get call itself is still not fixed (no documented reason for
/// the failure was found); only its error is now surfaced.</summary>
public sealed class DefaultDiagnoseDomainsTests
{
    [Fact]
    public void DefaultDomains_AreAntigravityFirst_WithTrailingDot()
    {
        // Exact list, exact order, exact spelling: the trailing dot is how
        // li's test script writes the domain, and Smart must probe the
        // same name the script does. Exactly two domains: antigravity
        // (the reproducer) + accounts.google.com (secondary, also stalled
        // in Issue #10439). chatgpt.com is dropped — 0 ms every time,
        // pure cache noise with no diagnostic value.
        Assert.Equal(
            ["antigravity.google.", "accounts.google.com"],
            new Settings().EffectiveDiagnoseDomains);
    }

    [Fact]
    public void CustomDiagnoseDomains_StillWin()
    {
        // An explicit list is untouched — the default only fills the gap.
        Assert.Equal(["example.com"],
            new Settings(DiagnoseDomains: ["example.com"]).EffectiveDiagnoseDomains);
    }

    [Fact]
    public async Task DiagnoseAsync_ProbesAntigravityFirst()
    {
        // The Smart diagnosis reads the same EffectiveDiagnoseDomains list
        // as detect (SystemDiagnosis.DiagnoseAsync iterates it in order),
        // so the first sample must be antigravity — no second copy of the
        // list exists to drift. Samples are recorded even when the lookup
        // fails (TimeOneAsync catches), so this runs on Linux too; it
        // proves ordering, not the 11 s symptom.
        var result = await SystemDiagnosis.DiagnoseAsync(new Settings(), TunCore.Xray, tunRunning: true);
        Assert.NotEmpty(result.Samples);
        Assert.Equal("antigravity.google.", result.Samples[0].Domain);
        Assert.Equal("antigravity.google.", result.Samples[1].Domain);
        Assert.Contains(result.Samples, s => s.Domain == "accounts.google.com");
        Assert.DoesNotContain(result.Samples, s => s.Domain == "chatgpt.com");
    }
}

/// <summary>0.2.2 Smart-gate tests, using li's real measured numbers from
/// his Windows machine on 2026-12-10 (antigravity script, cache cleared
/// per loop). These call the exact gate DiagnoseAsync runs
/// (SystemDiagnosis.SlowSamples / IsReproduced), not a copy of it.</summary>
public sealed class SmartGateTests
{
    // li's numbers, 2026-12-10 11:04, before fix --force:
    // antigravity A_AAAA 11,095 ms, AAAA 11,045 ms, A 2 ms;
    // accounts.google.com A_AAAA 16 ms, AAAA 0 ms (detect timings).
    private static IReadOnlyList<DnsTiming> LiBeforeFix() =>
    [
        new("antigravity.google.", "A_AAAA", 11095, true, null),
        new("antigravity.google.", "AAAA", 11045, true, null),
        new("antigravity.google.", "A", 2, true, null),
        new("accounts.google.com", "A_AAAA", 16, true, null),
        new("accounts.google.com", "AAAA", 0, true, null),
        new("accounts.google.com", "A", 1, true, null),
    ];

    [Fact]
    public void Gate_Reproduces_OnLisRealNumbers()
    {
        // The exact situation plain `fix` faced on 2026-12-10: antigravity
        // 11 s slow while the other domain is cache-fast. The gate must
        // say REPRODUCED — the fast domain must not veto the slow one.
        Assert.True(SystemDiagnosis.IsReproduced(LiBeforeFix(), 3000));
        Assert.Equal(2, SystemDiagnosis.SlowSamples(LiBeforeFix(), 3000).Count);
    }

    [Fact]
    public void Gate_FastOtherDomainAlone_DoesNotReproduce()
    {
        // accounts.google.com / chatgpt.com fast alone must never enable
        // NRPT — that was the 0.2.1 behaviour in reverse (fast domains
        // gating the fix OUT); the gate only fires on a slow sample.
        var fastOnly = new List<DnsTiming>
        {
            new("accounts.google.com", "A_AAAA", 16, true, null),
            new("accounts.google.com", "AAAA", 0, true, null),
            new("chatgpt.com", "A_AAAA", 0, true, null),
            new("chatgpt.com", "AAAA", 0, true, null),
        };
        Assert.False(SystemDiagnosis.IsReproduced(fastOnly, 3000));
        Assert.Empty(SystemDiagnosis.SlowSamples(fastOnly, 3000));
    }

    [Fact]
    public void Gate_ColdCacheLookup_DoesNotTrigger()
    {
        // A normal cold-cache first lookup is 150-200 ms (li measured
        // 435 ms once for accounts.google.com, 150-200 ms typical). The
        // 3,000 ms threshold must not fire on that — only the genuine
        // 11 s pattern counts.
        var cold = new List<DnsTiming>
        {
            new("antigravity.google.", "A_AAAA", 200, true, null),
            new("antigravity.google.", "AAAA", 185, true, null),
            new("antigravity.google.", "A", 2, true, null),
            new("accounts.google.com", "A_AAAA", 435, true, null),
            new("accounts.google.com", "AAAA", 150, true, null),
        };
        Assert.False(SystemDiagnosis.IsReproduced(cold, 3000));
    }

    [Fact]
    public void Gate_AAloneSlow_DoesNotTrigger()
    {
        // "A" is never the stalling branch; even a hypothetical slow A
        // must not enable NRPT on its own.
        var aOnly = new List<DnsTiming>
        {
            new("antigravity.google.", "A", 11000, true, null),
            new("antigravity.google.", "A_AAAA", 5, true, null),
            new("antigravity.google.", "AAAA", 1, true, null),
        };
        Assert.False(SystemDiagnosis.IsReproduced(aOnly, 3000));
    }

    [Fact]
    public void Gate_Threshold_Is3000_ByDefault()
    {
        // The threshold the gate actually ships with — a regression guard
        // so nobody silently lowers it to a cold-lookup value.
        Assert.Equal(3000, new Settings().SlowThresholdMs);
        Assert.Equal(2, new Settings().DiagnoseSamplesPerDomain);
    }
}

public sealed class DetectNrptErrorSurfacingTests
{
    [Fact]
    public async Task Detect_WithRegistryFallback_NoteNamesCimError()
    {
        // 0.2.2: when CIM Get fails and the registry fallback supplies the
        // listing, detect must print the actual CIM failure, not just
        // "CIM Get failed". The fake mirrors WindowsSystem: fallback on,
        // LastNrptListError set to the CIM exception text.
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-nrpt22-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem
        {
            SimulateRegistryFallback = true,
            SimulatedCimError = "ManagementException: 无效查询",
        };
        fake.Rules.Add(new NrptRule("{66666666-6666-6666-6666-666666666666}",
            "Other", ".", ["10.0.0.1"], "someone else", false));
        try
        {
            var engine = new Engine(fake, store, new Settings());
            var snap = await engine.DetectAsync(null);
            Assert.Single(snap.NrptRules);
            Assert.Contains("registry fallback", snap.Notes);
            Assert.Contains("ManagementException: 无效查询", snap.Notes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Detect_WithRegistryFallbackButNoErrorText_StillNotesFallback()
    {
        // LastNrptListError may be null (defensive path); the note must
        // still say the list came from the fallback and never crash.
        var dir = Path.Combine(Path.GetTempPath(), "dnsfix-nrpt22-" + Guid.NewGuid().ToString("N"));
        var store = new StateStore(dir);
        var fake = new FakeWindowsSystem { SimulateRegistryFallback = true, SimulatedCimError = null };
        try
        {
            var engine = new Engine(fake, store, new Settings());
            var snap = await engine.DetectAsync(null);
            Assert.Contains("registry fallback", snap.Notes);
            Assert.DoesNotContain("CIM PS_DnsClientNrptRule.Get failed: ", snap.Notes);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void FakeWindowsSystem_CleanListing_CarriesNoError()
    {
        // A normal CIM listing must leave LastNrptListError null — a stale
        // error from an earlier failed call must not leak into the next
        // detect. (WindowsSystem clears it on the success path too.)
        var fake = new FakeWindowsSystem { SimulateRegistryFallback = true, SimulatedCimError = "ManagementException: x" };
        _ = fake.ListNrptRules();
        Assert.Equal("ManagementException: x", fake.LastNrptListError);
        fake.SimulateRegistryFallback = false;
        _ = fake.ListNrptRules();
        Assert.Null(fake.LastNrptListError);
    }
}
