using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace DnsFix.Core;

/// <summary>All Windows-only operations behind one interface, so the Engine and
/// tests can substitute a fake. Every method that touches the system is
/// guarded by OperatingSystem.IsWindows() and throws PlatformNotSupportedException
/// elsewhere — the binary is Windows-only by design (Win10/11).</summary>
public interface IWindowsSystem
{
    bool IsWindows { get; }
    bool IsAdmin { get; }
    bool IsDomainJoined();
    bool GpoNrptPresent();
    IReadOnlyList<TunAdapterInfo> GetAdapters();
    IReadOnlyList<CoreProcessInfo> GetProcesses(IReadOnlyList<string> names);
    IReadOnlyList<NrptRule> ListNrptRules();
    NrptRule? GetNrptRuleByGuid(string guid);
    /// <summary>True when the last ListNrptRules() call had to use the
    /// read-only registry fallback because the CIM Get method failed.
    /// Exposed so detect can say so in its notes instead of silently
    /// presenting registry data as CIM data.</summary>
    bool NrptListUsedRegistryFallback { get; }
    /// <summary>When the last ListNrptRules() call used the registry
    /// fallback, the CIM Get failure that caused it (exception type +
    /// message), or null when the CIM path succeeded. Diagnostic only:
    /// on li's machine CIM Get fails on every detect while CIM Add works,
    /// and the cause was swallowed — detect prints this so the next
    /// real-machine run says WHY Get failed instead of only that it failed.</summary>
    string? LastNrptListError { get; }
    /// <summary>True when the last GetNrptRuleByGuid() call fell back to
    /// list-all + local filter. Diagnostic only.</summary>
    bool LastGetByGuidUsedListFallback { get; }
    /// <summary>Create our rule. Returns the Name (GUID) the system assigned. Throws on failure.</summary>
    string CreateNrptRule(IReadOnlyList<string> servers, string comment);
    /// <summary>Delete ONLY the rule with this GUID, after re-reading it and
    /// re-verifying ownership. Throws if the re-read does not match.</summary>
    void DeleteOwnRuleByGuid(string guid, string installId);
    bool RouteMatches(string serverIp, int interfaceIndex);
    IDisposable? SubscribeInterfaceChange(Action onChange);
    string ProgramFilesDir { get; }
    string ProgramDataDir { get; }
    string ServiceName { get; }
    bool ServiceExists();
    /// <summary>Service state for the GUI: "Running" | "Stopped" |
    /// "NotInstalled" | "Unknown" (query failed). Never throws.</summary>
    string ServiceStatus();
    string? ServiceBinaryPath();
    void InstallService(string exePath);
    void UninstallService();
    void StopService();
    void StartService();
    void SetServiceRecovery();
}

/// <summary>Real Windows implementation. NRPT goes through the DnsClient CIM
/// provider (PS_DnsClientNrptRule in Root\Microsoft\Windows\Dns) directly —
/// no powershell.exe is spawned, which is the concrete improvement over the
/// C++ alpha (it spawned a PowerShell backend every 2–4 s). The ownership
/// contract is adopted from the alpha: GUID as Name, re-read by GUID
/// immediately before delete, never a wildcard/collection delete,
/// effective-policy check after apply.
/// 0.2.1 correction: reads use the static Get method ONLY. The class is a
/// CDXML provider with no enumerable instances, so WQL SELECT against it
/// throws ManagementException "无效查询" on real Windows 11 (seen 2026-12-10).
/// See NrptParsing for the citation and ListNrptRules for the fallback.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSystem : IWindowsSystem
{
    public const string ServiceNameConst = "V2rayNDnsFix";
    public string ServiceName => ServiceNameConst;
    public bool IsWindows => OperatingSystem.IsWindows();
    public string ProgramFilesDir => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    public string ProgramDataDir => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    public bool IsAdmin
    {
        get
        {
            if (!IsWindows) return false;
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    private void RequireWindows()
    {
        if (!IsWindows) throw new PlatformNotSupportedException("v2rayN-DNS-Fix runs on Windows 10/11 only.");
    }

    // ---------- adapters ----------

    public IReadOnlyList<TunAdapterInfo> GetAdapters()
    {
        var list = new List<TunAdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var props = nic.GetIPProperties();
            var v4 = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()).ToList();
            var v6 = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
                .Select(a => a.Address.ToString()).ToList();
            var dns = props.DnsAddresses.Select(a => a.ToString()).ToList();
            var core = nic.Name.Equals("xray_tun", StringComparison.OrdinalIgnoreCase) ? TunCore.Xray
                : nic.Name.Equals("singbox_tun", StringComparison.OrdinalIgnoreCase) ? TunCore.SingBox
                : TunCore.Unknown;
            list.Add(new TunAdapterInfo(nic.Name, nic.Description,
                nic.OperationalStatus == OperationalStatus.Up, v4, v6, dns, core));
        }
        return list;
    }

    // ---------- processes (single WMI query; gives parent PID + command line, which Process.* does not) ----------

    public IReadOnlyList<CoreProcessInfo> GetProcesses(IReadOnlyList<string> names)
    {
        if (!IsWindows) return [];
        var result = new List<CoreProcessInfo>();
        try
        {
            var filter = string.Join(" OR ", names.Select(n => $"Name='{n}'"));
            using var searcher = new ManagementObjectSearcher("root\\CIMV2", $"SELECT ProcessId,ParentProcessId,Name,ExecutablePath,CommandLine,CreationDate FROM Win32_Process WHERE {filter}");
            foreach (ManagementObject mo in searcher.Get())
            {
                DateTimeOffset creation = DateTimeOffset.MinValue;
                if (mo["CreationDate"] is string cd && ManagementDateTimeConverter.ToDateTime(cd) is DateTime dt)
                    creation = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
                result.Add(new CoreProcessInfo(
                    Convert.ToInt32(mo["ProcessId"]),
                    (string)mo["Name"],
                    mo["ExecutablePath"] as string,
                    Convert.ToInt32(mo["ParentProcessId"]),
                    creation,
                    mo["CommandLine"] as string));
            }
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            // WMI unavailable: caller treats the process list as empty (WAIT), never guesses.
        }
        return result;
    }

    // ---------- NRPT via the DnsClient CIM provider ----------
    // CORRECTED (2026-12-10, after checking Microsoft Learn): the provider is
    //   Namespace: Root\Microsoft\Windows\Dns
    //   Class:     PS_DnsClientNrptRule  (methods: Add, Get, Remove, Set)
    //   Add:  uint32 Add(..., NameServers[], NameEncoding, Namespace[],
    //         ..., Comment, DisplayName, PassThru, [out] DnsClientNrptRule cmdletOutput)
    //   Remove: uint32 Remove(GpoName, Name, PassThru, Server, Force, [out] ...)
    // The Name (GUID, in braces) is GENERATED BY THE PROVIDER and returned in
    // cmdletOutput — it is not assigned by the caller. An earlier draft of this
    // file used root\StandardCimv2\MSFT_DNSClientNRPTRule with CreateInstance
    // + Put; that class does not exist for this provider and would have failed
    // on Windows. No powershell.exe is spawned: these are direct CIM calls.

    private const string DnsScope = "root\\Microsoft\\Windows\\Dns";
    private const string DnsClass = "PS_DnsClientNrptRule";

    /// <summary>True when the last ListNrptRules() call fell back to the
    /// read-only registry listing (see ListNrptRules).</summary>
    public bool NrptListUsedRegistryFallback { get; private set; }

    /// <summary>0.2.2: the CIM Get failure that forced the last
    /// ListNrptRules() call onto the registry fallback (type + message),
    /// or null when the CIM path succeeded. Set in the catch in
    /// ListNrptRules before the fallback runs, so detect can print WHY
    /// Get failed. Never cleared by the registry path itself.</summary>
    public string? LastNrptListError { get; private set; }

    /// <summary>True when the last GetNrptRuleByGuid() call had to fall back
    /// to list-all + local filter because the Get-by-Name call failed.
    /// Diagnostic only; the returned rule is identical either way.</summary>
    public bool LastGetByGuidUsedListFallback { get; private set; }

    private static NrptRule? ToRule(ManagementBaseObject mo) =>
        NrptParsing.ParseRuleFromCimObject(mo);

    /// <summary>Call the static PS_DnsClientNrptRule.Get method.
    /// <paramref name="names"/> null = list all rules (Name left unset);
    /// non-null = filter by those Names. Per the MOF (Microsoft Learn,
    /// "Get method of the PS_DnsClientNrptRule class"), Name is string[] and
    /// cmdletOutput is DnsClientNrptRule[]. Throws InvalidOperationException
    /// naming the exact call on any failure — callers decide whether to
    /// fall back, never a bare ManagementException.</summary>
    private IReadOnlyList<NrptRule> InvokeNrptGet(string[]? names)
    {
        try
        {
            using var cls = new ManagementClass(DnsScope, DnsClass, null);
            using var inParams = cls.GetMethodParameters("Get")
                ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns): GetMethodParameters returned null (method not found).");
            if (names is not null) inParams["Name"] = names;
            using var outParams = cls.InvokeMethod("Get", inParams, null)
                ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) returned no output.");
            var rc = Convert.ToUInt32(outParams["ReturnValue"]);
            if (rc != 0)
                throw new InvalidOperationException(
                    $"PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) returned {rc}.");
            return NrptParsing.ParseCmdletOutput(outParams["cmdletOutput"]);
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            // List-all only: the provider may reject an unset Name. Retry once
            // with an explicitly empty Name array before giving up.
            if (names is null)
            {
                try
                {
                    using var cls = new ManagementClass(DnsScope, DnsClass, null);
                    using var inParams = cls.GetMethodParameters("Get")
                        ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Get: GetMethodParameters returned null (method not found).");
                    inParams["Name"] = Array.Empty<string>();
                    using var outParams = cls.InvokeMethod("Get", inParams, null)
                        ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Get (retry) returned no output.");
                    var rc = Convert.ToUInt32(outParams["ReturnValue"]);
                    if (rc != 0)
                        throw new InvalidOperationException(
                            $"PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) returned {rc}.");
                    return NrptParsing.ParseCmdletOutput(outParams["cmdletOutput"]);
                }
                catch (Exception retryEx)
                {
                    throw new InvalidOperationException(
                        "PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) failed: "
                        + $"{ex.GetType().Name}: {ex.Message} "
                        + $"(retry with empty Name[] also failed: {retryEx.GetType().Name}: {retryEx.Message})", ex);
                }
            }
            throw new InvalidOperationException(
                "PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) failed: "
                + $"{ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    public IReadOnlyList<NrptRule> ListNrptRules()
    {
        RequireWindows();
        try
        {
            var rules = InvokeNrptGet(null);
            NrptListUsedRegistryFallback = false;
            LastNrptListError = null;
            return rules;
        }
        catch (Exception cimEx)
        {
            // 0.2.2: record WHY CIM Get failed BEFORE falling back, so
            // detect can print the cause. Before this the exception was
            // swallowed here and detect only said "CIM Get failed" with
            // no reason — on li's machine Get fails on every detect while
            // Add works, and the reason was invisible.
            LastNrptListError = $"{cimEx.GetType().Name}: {cimEx.Message}";
            // CIM Get failed (e.g. provider unavailable). Fall back to a
            // READ-ONLY listing from the registry storage format (MS-GPNRPT
            // §2.2.2). This is listing only — writes stay CIM Add/Remove.
            try
            {
                var rules = ListNrptRulesFromRegistry();
                NrptListUsedRegistryFallback = true;
                return rules;
            }
            catch (Exception regEx)
            {
                throw new InvalidOperationException(
                    "ListNrptRules failed: CIM PS_DnsClientNrptRule.Get (Root\\Microsoft\\Windows\\Dns) failed: "
                    + $"{cimEx.GetType().Name}: {cimEx.Message}; "
                    + $"read-only registry fallback also failed: {regEx.GetType().Name}: {regEx.Message}", cimEx);
            }
        }
    }

    /// <summary>Read-only registry listing of NRPT rules (fallback only).
    /// Local rules live under HKLM\SYSTEM\CurrentControlSet\Services\Dnscache\
    /// Parameters\DnsPolicyConfig\{GUID}; group-policy rules under
    /// HKLM\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig\
    /// {GUID}. Never writes. Throws only if the registry itself cannot be read.</summary>
    private static IReadOnlyList<NrptRule> ListNrptRulesFromRegistry()
    {
        var rules = new List<NrptRule>();
        var roots = new[]
        {
            (@"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters\DnsPolicyConfig", false),
            (@"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig", true),
        };
        foreach (var (path, fromGpo) in roots)
        {
            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                try
                {
                    using var subKey = key.OpenSubKey(sub);
                    if (subKey is null) continue;
                    if (NrptParsing.ParseRegistryRule(sub,
                            subKey.GetValue("Name"),
                            subKey.GetValue("GenericDNSServers"),
                            subKey.GetValue("DisplayName") as string,
                            subKey.GetValue("Comment") as string,
                            fromGpo) is { } r)
                        rules.Add(r);
                }
                catch { /* one unreadable subkey must not hide the rest */ }
            }
        }
        return rules;
    }

    public NrptRule? GetNrptRuleByGuid(string guid)
    {
        RequireWindows();
        LastGetByGuidUsedListFallback = false;
        // Provider Names are GUIDs in braces, e.g. {6a78d8d1-...}. Guid.TryParse
        // accepts braces, so compare normalised (brace-less, lower-case) forms.
        try
        {
            foreach (var rule in InvokeNrptGet([guid]))
                if (string.Equals(NrptOwnership.NormaliseGuid(rule.Name), NrptOwnership.NormaliseGuid(guid), StringComparison.Ordinal))
                    return rule;
            return null;
        }
        catch (Exception)
        {
            // Get-by-Name rejected (provider quirk / rule absent with a
            // non-zero ReturnValue): fall back to list-all + local filter.
            // Read-only, so falling back can never delete the wrong rule.
            LastGetByGuidUsedListFallback = true;
            foreach (var rule in ListNrptRules())
                if (string.Equals(NrptOwnership.NormaliseGuid(rule.Name), NrptOwnership.NormaliseGuid(guid), StringComparison.Ordinal))
                    return rule;
            return null;
        }
    }

    public string CreateNrptRule(IReadOnlyList<string> servers, string comment)
    {
        RequireWindows();
        using var cls = new ManagementClass(DnsScope, DnsClass, null);
        using var inParams = cls.GetMethodParameters("Add")
            ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Add (Root\\Microsoft\\Windows\\Dns): GetMethodParameters returned null (method not found).");
        inParams["Namespace"] = new[] { NrptOwnership.GlobalNamespace };
        inParams["NameServers"] = servers.ToArray();
        inParams["Comment"] = comment;
        inParams["DisplayName"] = NrptOwnership.DisplayName;
        inParams["PassThru"] = true;
        using var outParams = cls.InvokeMethod("Add", inParams, null)
            ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Add (Root\\Microsoft\\Windows\\Dns) returned no output.");
        var rc = Convert.ToUInt32(outParams["ReturnValue"]);
        if (rc != 0) throw new InvalidOperationException($"PS_DnsClientNrptRule.Add returned {rc}.");
        // 0.2.1 FIX (audit bug #3): Add's cmdletOutput is a single
        // DnsClientNrptRule object per the MOF, but System.Management may
        // surface it as a one-element array. The old code accepted only a
        // single ManagementBaseObject and threw "Add succeeded but returned
        // no rule object" AFTER Add had succeeded — a misleading error
        // about a rule that actually exists. Parse both shapes.
        var created = NrptParsing.ParseCmdletOutput(outParams["cmdletOutput"]);
        var name = created.FirstOrDefault()?.Name
            ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Add succeeded but returned no rule object.");
        return name;
    }

    public void DeleteOwnRuleByGuid(string guid, string installId)
    {
        RequireWindows();
        // Re-read by GUID immediately before removal (adopted from the alpha).
        // Never pass a wildcard or a collection to a delete.
        var fresh = GetNrptRuleByGuid(guid)
            ?? throw new InvalidOperationException($"Own NRPT rule {guid} no longer exists; nothing to delete.");
        if (!NrptOwnership.IsOwnRule(fresh, guid, installId))
            throw new InvalidOperationException("Ownership changed since the rule was created; refusing to delete.");
        using var cls = new ManagementClass(DnsScope, DnsClass, null);
        using var inParams = cls.GetMethodParameters("Remove")
            ?? throw new InvalidOperationException("PS_DnsClientNrptRule.Remove (Root\\Microsoft\\Windows\\Dns): GetMethodParameters returned null (method not found).");
        inParams["Name"] = fresh.Name; // use the exact Name as read back, not our stored copy
        inParams["Force"] = true;
        inParams["PassThru"] = true;
        using var outParams = cls.InvokeMethod("Remove", inParams, null);
        var rc = Convert.ToUInt32(outParams["ReturnValue"]);
        if (rc != 0) throw new InvalidOperationException($"PS_DnsClientNrptRule.Remove returned {rc}.");
        if (GetNrptRuleByGuid(guid) is not null)
            throw new InvalidOperationException("Rule still present after Remove.");
    }

    // ---------- policy environment ----------

    public bool IsDomainJoined()
    {
        if (!IsWindows) return false;
        // 0.2.1 FIX (audit bug #4): the old code swallowed every failure
        // and returned false — "not domain-joined" — so a broken WMI query
        // silently cleared the policy gate and FixAsync could write on a
        // domain-joined machine. A failed policy check is now an error the
        // caller must handle (detect: conflict + note; fix: refuse).
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2",
                "SELECT PartOfDomain FROM Win32_ComputerSystem");
            foreach (ManagementObject mo in searcher.Get())
                return Convert.ToBoolean(mo["PartOfDomain"]);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "IsDomainJoined failed: SELECT PartOfDomain FROM Win32_ComputerSystem (root\\CIMV2) failed: "
                + $"{ex.GetType().Name}: {ex.Message}", ex);
        }
        // Win32_ComputerSystem has exactly one instance; no instance at all
        // means no domain membership to report.
        return false;
    }

    public bool GpoNrptPresent()
    {
        if (!IsWindows) return false;
        // Same fix as IsDomainJoined: a failed registry read used to return
        // false ("no GPO rules"), silently clearing the policy gate.
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient\DnsPolicyConfig");
            return key?.SubKeyCount > 0;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "GpoNrptPresent failed: reading HKLM\\SOFTWARE\\Policies\\Microsoft\\Windows NT\\DNSClient\\DnsPolicyConfig failed: "
                + $"{ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    // ---------- routing: does this server route via this interface? ----------

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetBestInterface(uint destAddr, out uint bestIfIndex);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetBestInterfaceEx(byte[] destAddr, out uint bestIfIndex);

    public bool RouteMatches(string serverIp, int interfaceIndex)
    {
        if (!IsWindows) return false;
        try
        {
            if (!IPAddress.TryParse(serverIp, out var ip)) return false;
            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = ip.GetAddressBytes();
                var dest = (uint)(bytes[0] | (bytes[1] << 8) | (bytes[2] << 16) | (bytes[3] << 24));
                return GetBestInterface(dest, out var best) == 0 && (int)best == interfaceIndex;
            }
            // IPv6: GetBestInterfaceEx takes a struct sockaddr* — build a
            // SOCKADDR_IN6 (28 bytes): sin6_family (AF_INET6 = 23 on Windows,
            // little-endian, so byte[0] = 23), sin6_port, sin6_flowinfo,
            // sin6_addr at offset 8, sin6_scope_id. (An earlier draft wrote
            // 10 at byte[1] — the Linux AF_INET6 value. Wrong on Windows.)
            var sockaddr = new byte[28];
            sockaddr[0] = 23; // AF_INET6
            ip.GetAddressBytes().CopyTo(sockaddr, 8);
            return GetBestInterfaceEx(sockaddr, out var best6) == 0 && (int)best6 == interfaceIndex;
        }
        catch { return false; }
    }

    // ---------- interface-change events (event-driven, no polling) ----------

    private delegate void IpInterfaceChangeCallback(IntPtr callerContext, IntPtr row, int notificationType);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint NotifyIpInterfaceChange(
        ushort family, IpInterfaceChangeCallback callback, IntPtr callerContext,
        [MarshalAs(UnmanagedType.Bool)] bool initialNotification, out IntPtr notificationHandle);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint CancelMibChangeNotify2(IntPtr notificationHandle);

    private sealed class ChangeSubscription : IDisposable
    {
        // The _cb field is what keeps the delegate alive for the life of
        // the subscription: as long as this object is reachable, the GC
        // cannot collect the callback the native side still calls. (An
        // earlier draft also called GC.KeepAlive(_cb) in the constructor —
        // a no-op for lifetime, since KeepAlive only extends reachability
        // to that point. Removed in the 0.2.1 audit; the field is the
        // guarantee, and Worker holds the subscription for its whole run.)
        private readonly IpInterfaceChangeCallback _cb;
        private IntPtr _handle;
        public ChangeSubscription(IpInterfaceChangeCallback cb, IntPtr handle) { _cb = cb; _handle = handle; }
        public void Dispose()
        {
            if (_handle != IntPtr.Zero) { CancelMibChangeNotify2(_handle); _handle = IntPtr.Zero; }
            GC.SuppressFinalize(this);
        }
    }

    public IDisposable? SubscribeInterfaceChange(Action onChange)
    {
        if (!IsWindows) return null;
        IpInterfaceChangeCallback cb = (_, _, _) => onChange();
        var rc = NotifyIpInterfaceChange(0 /* AF_UNSPEC */, cb, IntPtr.Zero, false, out var handle);
        if (rc != 0 || handle == IntPtr.Zero) return null;
        return new ChangeSubscription(cb, handle);
    }

    // ---------- service management (via sc.exe — the documented CLI, no fragile P/Invoke structs) ----------

    private static (int Exit, string Out) RunSc(params string[] args)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("sc.exe")
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, stdout + stderr);
    }

    public bool ServiceExists()
    {
        if (!IsWindows) return false;
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2",
                $"SELECT Name FROM Win32_Service WHERE Name='{ServiceName}'");
            return searcher.Get().Cast<ManagementObject>().Any();
        }
        catch { return false; }
    }

    public string ServiceStatus()
    {
        // 0.3.0: the GUI needs to show Running / Stopped / Not installed
        // without shelling out to sc.exe. Win32_Service.State is the
        // documented field ("Running", "Stopped", ...); a missing service
        // is NotInstalled, any query failure is Unknown — never throws.
        if (!IsWindows) return "Unknown";
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2",
                $"SELECT State FROM Win32_Service WHERE Name='{ServiceName}'");
            foreach (ManagementObject mo in searcher.Get())
            {
                var state = mo["State"] as string;
                return state switch
                {
                    "Running" => "Running",
                    "Stopped" => "Stopped",
                    _ => "Stopped",
                };
            }
            return "NotInstalled";
        }
        catch { return "Unknown"; }
    }

    public string? ServiceBinaryPath()
    {
        if (!IsWindows) return null;
        try
        {
            using var searcher = new ManagementObjectSearcher("root\\CIMV2",
                $"SELECT PathName FROM Win32_Service WHERE Name='{ServiceName}'");
            foreach (ManagementObject mo in searcher.Get())
                return mo["PathName"] as string;
        }
        catch { }
        return null;
    }

    public void InstallService(string exePath)
    {
        RequireWindows();
        if (ServiceExists()) throw new InvalidOperationException("Service already exists; uninstall first.");
        var binPath = $"\"{exePath}\" --service";
        // 0.2.1 FIX (audit bug #2): sc.exe requires a SPACE between an
        // option and its value — "binPath= ..." not "binPath=...".
        // Microsoft Learn "Sc create": "A space is required between an
        // option and its value ... If the space is omitted the operation
        // will fail." The old form passed binPath=..., start=auto,
        // DisplayName=... as single tokens, so sc.exe create failed on
        // Windows. Option and value are separate ArgumentList entries, so
        // sc.exe sees exactly the documented tokens.
        var (code, out_) = RunSc("create", ServiceName,
            "binPath=", binPath, "start=", "auto", "DisplayName=", "v2rayN TUN DNS Fix");
        if (code != 0) throw new InvalidOperationException("sc.exe create failed: " + out_);
        SetServiceRecovery();
        var (code2, out2) = RunSc("start", ServiceName);
        if (code2 != 0) throw new InvalidOperationException("Service created but start failed: " + out2);
    }

    public void SetServiceRecovery()
    {
        RequireWindows();
        // SCM restart actions, adopted from the alpha: restart after 3 s / 10 s / 30 s, reset daily.
        // Same sc.exe spacing rule as InstallService (Microsoft Learn
        // "Sc failure": "A space is required between an option and its
        // value ... If the space is omitted, the operation will fail.").
        var (code, out_) = RunSc("failure", ServiceName, "reset=", "86400",
            "actions=", "restart/3000/restart/10000/restart/30000");
        if (code != 0) throw new InvalidOperationException("sc.exe failure failed: " + out_);
    }

    public void StopService()
    {
        RequireWindows();
        RunSc("stop", ServiceName);
    }

    public void StartService()
    {
        RequireWindows();
        var (code, out_) = RunSc("start", ServiceName);
        if (code != 0) throw new InvalidOperationException("sc.exe start failed: " + out_);
    }

    public void UninstallService()
    {
        RequireWindows();
        StopService();
        var (code, out_) = RunSc("delete", ServiceName);
        if (code != 0) throw new InvalidOperationException("sc.exe delete failed: " + out_);
    }

    // ---------- protected install directory (alpha's SDDL, adopted verbatim) ----------

    /// <summary>Create C:\Program Files\v2rayN-DNS-Fix with the alpha's DACL:
    /// SYSTEM and Administrators full control, Users read+execute only.
    /// Refuses if the directory already exists (inspect manually, never overwrite).</summary>
    public static string CreateProtectedDirectory(string programFilesDir)
    {
        var dir = Path.Combine(programFilesDir, "v2rayN-DNS-Fix");
        if (Directory.Exists(dir))
            throw new InvalidOperationException("Protected directory already exists; inspect it manually, refusing to overwrite.");
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(
            "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)");
        // DirectoryInfo.Create(DirectorySecurity) applies the DACL at creation
        // time (no window with a default ACL). The static
        // Directory.CreateDirectory(path, DirectorySecurity) overload does not
        // exist in .NET 8, which is why this instance form is used.
        new DirectoryInfo(dir).Create(security);
        return dir;
    }
}
