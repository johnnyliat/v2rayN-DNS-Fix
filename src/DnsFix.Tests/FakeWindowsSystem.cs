using DnsFix.Core;

namespace DnsFix.Tests;

/// <summary>Deterministic fake for the Engine tests. No system calls, no NRPT.</summary>
public sealed class FakeWindowsSystem : IWindowsSystem
{
    public bool IsWindows { get; set; } = true;
    public bool IsAdmin { get; set; } = true;
    public bool DomainJoined { get; set; }
    public bool GpoPresent { get; set; }
    public List<TunAdapterInfo> Adapters { get; } = [];
    public List<CoreProcessInfo> Processes { get; } = [];
    public List<NrptRule> Rules { get; } = [];
    public bool RouteOk { get; set; } = true;
    /// <summary>0.4.7: the Program Files dir the fake reports, so
    /// uninstall tests can point it at a real temp dir and prove
    /// the install folder is actually deleted. Default is the old
    /// fake path (which never exists on disk).</summary>
    public string ProgramFilesDir { get; set; } = "/fake/Program Files";
    public string ProgramDataDir => "/fake/ProgramData";
    public string ServiceName => "V2rayNDnsFix";
    public bool ServiceInstalled { get; set; }
    public bool ServiceRunning { get; set; }
    public string? ServicePath { get; set; }
    public int DeleteCalls { get; private set; }
    /// <summary>0.4.8: how many NRPT rules CreateNrptRule() actually
    /// wrote — lets the burst test prove five rapid interface events
    /// cause exactly ONE rule write, not five.</summary>
    public int CreateCalls { get; private set; }
    /// <summary>0.4.8: when true, SubscribeInterfaceChange() returns
    /// a triggerable subscription instead of null, so worker tests
    /// can fire interface-change events on demand. Default false:
    /// every existing test sees the old null, unchanged.</summary>
    public bool SimulateInterfaceEvents { get; set; }
    private Action? _interfaceChangeHandler;
    public void TriggerInterfaceChange() => _interfaceChangeHandler?.Invoke();
    /// <summary>0.4.7: when set, CreateNrptRule() throws this —
    /// lets tests prove an install whose rule write fails reports
    /// the failure and leaves the patch status 关闭.</summary>
    public Exception? ThrowOnCreateNrptRule { get; set; }
    /// <summary>0.4.7: when true, DeleteOwnRuleByGuid() throws —
    /// lets tests prove an uninstall whose rule delete fails aborts
    /// before deleting the service and never claims the rule is gone.</summary>
    public bool FailDeleteOwnRule { get; set; }

    /// <summary>When set, IsDomainJoined()/GpoNrptPresent() throw this —
    /// lets tests prove detect/fix survive a failed policy check instead
    /// of silently treating it as "no policy" (0.2.1 audit bug #4).</summary>
    public Exception? ThrowOnPolicyCheck { get; set; }

    public bool IsDomainJoined() => ThrowOnPolicyCheck is { } ex ? throw ex : DomainJoined;
    public bool GpoNrptPresent() => ThrowOnPolicyCheck is { } ex ? throw ex : GpoPresent;
    public IReadOnlyList<TunAdapterInfo> GetAdapters() => Adapters;
    public IReadOnlyList<CoreProcessInfo> GetProcesses(IReadOnlyList<string> names) =>
        Processes.Where(p => names.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList();
    /// <summary>When set, ListNrptRules() throws this instead of returning
    /// Rules — lets tests prove detect survives an NRPT-listing failure.</summary>
    public Exception? ThrowOnListNrptRules { get; set; }
    /// <summary>When true, ListNrptRules() returns Rules but reports the
    /// registry fallback (0.2.2) — mirrors WindowsSystem when CIM Get fails
    /// and the read-only registry listing succeeds. Set
    /// <see cref="SimulatedCimError"/> to the CIM failure to surface.</summary>
    public bool SimulateRegistryFallback { get; set; }
    public string? SimulatedCimError { get; set; }
    public bool NrptListUsedRegistryFallback => SimulateRegistryFallback;
    public string? LastNrptListError { get; private set; }
    public bool LastGetByGuidUsedListFallback => false;

    public IReadOnlyList<NrptRule> ListNrptRules()
    {
        if (ThrowOnListNrptRules is { } ex) throw ex;
        // 0.2.2: mirror WindowsSystem — a fallback listing carries the CIM
        // failure that caused it; a clean CIM listing carries none.
        LastNrptListError = SimulateRegistryFallback ? SimulatedCimError : null;
        return Rules;
    }
    public NrptRule? GetNrptRuleByGuid(string guid) =>
        Rules.FirstOrDefault(r => string.Equals(NrptOwnership.NormaliseGuid(r.Name), NrptOwnership.NormaliseGuid(guid), StringComparison.Ordinal));
    public string CreateNrptRule(IReadOnlyList<string> servers, string comment)
    {
        if (ThrowOnCreateNrptRule is { } createEx) throw createEx;
        CreateCalls++;
        var guid = "{" + Guid.NewGuid().ToString("D") + "}";
        Rules.Add(new NrptRule(guid, NrptOwnership.DisplayName, ".", servers, comment, false));
        return guid;
    }
    public void DeleteOwnRuleByGuid(string guid, string installId)
    {
        if (FailDeleteOwnRule) throw new InvalidOperationException("simulated CIM Remove failure");
        var fresh = GetNrptRuleByGuid(guid) ?? throw new InvalidOperationException("rule gone");
        if (!NrptOwnership.IsOwnRule(fresh, guid, installId))
            throw new InvalidOperationException("ownership changed");
        DeleteCalls++;
        Rules.Remove(fresh);
    }
    public bool RouteMatches(string serverIp, int interfaceIndex) => RouteOk;
    public IDisposable? SubscribeInterfaceChange(Action onChange)
    {
        if (!SimulateInterfaceEvents) return null;
        _interfaceChangeHandler = onChange;
        return new InterfaceChangeSubscription(this);
    }

    private sealed class InterfaceChangeSubscription : IDisposable
    {
        private readonly FakeWindowsSystem _fake;
        public InterfaceChangeSubscription(FakeWindowsSystem fake) { _fake = fake; }
        public void Dispose() { _fake._interfaceChangeHandler = null; }
    }
    public string ServiceStatus() =>
        !ServiceInstalled ? "NotInstalled" : ServiceRunning ? "Running" : "Stopped";
    public bool ServiceExists() => ServiceInstalled;
    public string? ServiceBinaryPath() => ServicePath;
    public void InstallService(string exePath) { ServiceInstalled = true; ServicePath = $"\"{exePath}\" --service"; }
    public void UninstallService() { ServiceInstalled = false; ServicePath = null; ServiceRunning = false; }
    // 0.4.7: these used to be no-ops, which made every test that
    // stopped/started the service a lie (ServiceStatus() never
    // changed). A fake that does not stop cannot prove an uninstall
    // that verifies "service actually stopped".
    public void StopService() { ServiceRunning = false; }
    public void StartService() { if (ServiceInstalled) ServiceRunning = true; }
    public void SetServiceRecovery() { }
}
