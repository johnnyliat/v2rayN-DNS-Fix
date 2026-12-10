using DnsFix.Core;
using Xunit;

namespace DnsFix.Tests;

/// <summary>Mock tests for NRPT ownership — the safety-critical path.
/// Mirrors the C++ alpha's backend mock tests: only the own GUID is deleted,
/// foreign rules are preserved, ambiguous markers are retained, domain/GPO
/// is a conflict. These run on Linux against the fake; the real CIM calls are
/// Windows-only and untested here (see BUILD.md).</summary>
public sealed class NrptOwnershipTests
{
    private const string InstallId = "11111111-2222-3333-4444-555555555555";
    private const string OwnGuid = "{aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee}";

    private static NrptRule Own(string servers = "1.1.1.1") =>
        new(OwnGuid, "v2rayN TUN DNS Fix", ".", [servers], NrptOwnership.BuildComment(InstallId), false);

    [Fact]
    public void OwnRule_IsRecognised_ByGuidAndComment()
    {
        Assert.True(NrptOwnership.IsOwnRule(Own(), OwnGuid, InstallId));
    }

    [Fact]
    public void SameGuid_WrongComment_IsNotOwned()
    {
        var tampered = Own() with { Comment = "Owner=someone-else; InstallId=" + InstallId };
        Assert.False(NrptOwnership.IsOwnRule(tampered, OwnGuid, InstallId));
    }

    [Fact]
    public void SameComment_DifferentGuid_IsNotOwned()
    {
        Assert.False(NrptOwnership.IsOwnRule(Own(), "{00000000-0000-0000-0000-000000000000}", InstallId));
    }

    [Fact]
    public void DisplayName_IsNeverIdentity()
    {
        // An attacker/foreign rule with our DisplayName but a different GUID
        // and no marker must never be treated as ours.
        var foreign = new NrptRule("{99999999-8888-7777-6666-555555555555}", "v2rayN TUN DNS Fix",
            ".", ["1.1.1.1"], "", false);
        Assert.False(NrptOwnership.IsOwnRule(foreign, OwnGuid, InstallId));
    }

    [Fact]
    public void FindOwnRule_Ambiguous_WhenCommentTampered()
    {
        var tampered = Own() with { Comment = "tampered" };
        var found = NrptOwnership.FindOwnRule([tampered], OwnGuid, InstallId, out var ambiguous);
        Assert.Null(found);
        Assert.True(ambiguous);
    }

    [Fact]
    public void FindConflicts_ForeignGlobalRule_Blocks()
    {
        var foreign = new NrptRule("{99999999-8888-7777-6666-555555555555}", "Corporate VPN",
            ".", ["10.0.0.53"], "", false);
        var conflicts = NrptOwnership.FindConflicts([Own(), foreign], OwnGuid, InstallId);
        Assert.Single(conflicts);
        Assert.Equal("OtherGlobalRule", conflicts[0].Kind);
    }

    [Fact]
    public void FindConflicts_OwnRule_IsNeverAConflict()
    {
        Assert.Empty(NrptOwnership.FindConflicts([Own()], OwnGuid, InstallId));
    }

    [Fact]
    public void FindConflicts_GpoRule_Blocks()
    {
        var gpo = new NrptRule("{99999999-8888-7777-6666-555555555555}", "GPO rule",
            ".", ["10.0.0.53"], "", true);
        var conflicts = NrptOwnership.FindConflicts([gpo], OwnGuid, InstallId);
        Assert.NotEmpty(conflicts);
        Assert.Equal("GroupPolicy", conflicts[0].Kind);
    }

    [Fact]
    public void Delete_OnlyOwnGuid_ForeignPreserved()
    {
        var fake = new FakeWindowsSystem();
        var foreign = new NrptRule("{99999999-8888-7777-6666-555555555555}", "Other",
            ".", ["10.0.0.53"], "", false);
        fake.Rules.Add(Own());
        fake.Rules.Add(foreign);
        fake.DeleteOwnRuleByGuid(OwnGuid, InstallId);
        Assert.Single(fake.Rules);
        Assert.Equal(foreign.Name, fake.Rules[0].Name); // foreign rule untouched
        Assert.Equal(1, fake.DeleteCalls);
    }

    [Fact]
    public void Comment_RoundTrips()
    {
        var (owner, id) = NrptOwnership.ParseComment(NrptOwnership.BuildComment(InstallId));
        Assert.Equal("v2rayN-DNS-Fix", owner);
        Assert.Equal(InstallId, id);
    }
}
