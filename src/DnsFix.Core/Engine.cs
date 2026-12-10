using System.Net.NetworkInformation;
using System.Text.Json;

namespace DnsFix.Core;

/// <summary>
/// Orchestration: scan → diagnose → (maybe) apply NRPT → verify → verify again.
/// The Engine never deletes a rule it does not own, never writes a rule it did
/// not verify by probing, and never trusts a single signal. All Windows calls
/// go through IWindowsSystem so tests can substitute a fake.
/// </summary>
public sealed class Engine
{
    private readonly IWindowsSystem _sys;
    private readonly StateStore _store;
    private readonly Settings _settings;
    private TunState _state = TunState.Off;

    public Engine(IWindowsSystem sys, StateStore store, Settings? settings = null)
    {
        _sys = sys;
        _store = store;
        _settings = settings ?? new Settings();
    }

    public TunState CurrentState => _state;

    /// <summary>Live transcript sink: every line Log() writes — to
    /// the service's diagnostic.log AND to the CLI console — is also
    /// fired here, synchronously, so the GUI can show the real engine
    /// output as it happens instead of polling the log file. No
    /// subscriber (CLI / service mode) = no-op. The GUI subscribes
    /// and marshals to the UI thread; the GUI itself writes no log
    /// file and never opens diagnostic.log.</summary>
    public event Action<string>? LiveLog;

    /// <summary>0.4.6: public entry to the SAME live log the Engine
    /// itself writes (diagnostic.log + Console + LiveLog event).
    /// Install / uninstall steps in GuiServiceControl are not Engine
    /// methods, so they cannot call the private Log() — they call
    /// this instead, and the GUI (which subscribes to LiveLog and
    /// marshals to the UI thread) shows each step the moment it
    /// happens, exactly like the detection samples. No separate
    /// summary-only log path: every step goes through here.</summary>
    public void EmitLog(string line) => Log(line);

    private void Log(string line)
    {
        _store.AppendLog(line);
        Console.WriteLine(line);
        LiveLog?.Invoke(line);
    }

    // ---------- scan (alpha rigor, multi-core tolerant) ----------

    public ScanResult Scan(string? boundRoot)
    {
        var rejections = new List<string>();
        var root = boundRoot
            ?? _store.ReadRoot()
            ?? FindV2rayNDirFromProcesses()
            ?? AppContext.BaseDirectory;
        var expectedGui = Path.Combine(root, "v2rayN.exe");

        var procs = _sys.GetProcesses(["v2rayN.exe", "xray.exe", "sing-box.exe", "sing_box.exe", "sing-box-client.exe", "mihomo.exe"]);
        var guis = procs.Where(p => p.Name.Equals("v2rayN.exe", StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.ExecutablePath, expectedGui, StringComparison.OrdinalIgnoreCase)).ToList();
        if (guis.Count == 0)
        {
            rejections.Add($"No v2rayN.exe running from bound root '{root}'.");
            return TunScanner.Decide([], rejections, null);
        }
        if (procs.Count(p => p.Name.Equals("v2rayN.exe", StringComparison.OrdinalIgnoreCase)) != 1)
        {
            rejections.Add("More than one v2rayN.exe process is running.");
            return new ScanResult("AMBIGUOUS", null, rejections, expectedGui);
        }
        var gui = guis[0];
        // Ownership gates: parent must be the GUI, created at/after it.
        // The core binary location is deliberately NOT gated on root\bin:
        // CoreManager.Init may copy bin/ to a storage location, so the exe can
        // legitimately live outside the install root. The config path (below)
        // is the binding evidence instead.
        var cores = procs.Where(p => TunScanner.IsCoreName(p.Name)
            && p.ParentPid == gui.Pid
            && p.CreationUtc >= gui.CreationUtc)
            .ToList();
        if (cores.Count == 0)
        {
            rejections.Add("No core process (xray/sing-box/mihomo) is a child of the v2rayN GUI.");
            return TunScanner.Decide([], rejections, expectedGui);
        }

        var adapters = _sys.GetAdapters();
        var found = new List<ScanCandidate>();
        foreach (var core in cores)
        {
            var cfgArg = TunScanner.ExtractConfigArg(core.CommandLine);
            if (cfgArg is null) { rejections.Add($"Core {core.Name} pid {core.Pid}: no -c/--config argument found."); continue; }
            var cfgPath = cfgArg is "config.json" or "configPre.json"
                ? Path.Combine(root, "binConfigs", cfgArg)
                : cfgArg;
            if (!cfgPath.StartsWith(Path.Combine(root, "binConfigs"), StringComparison.OrdinalIgnoreCase)
                || !cfgPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            { rejections.Add($"Core {core.Name} pid {core.Pid}: config '{cfgArg}' is outside binConfigs."); continue; }
            var info = new FileInfo(cfgPath);
            if (!info.Exists) { rejections.Add($"Core {core.Name} pid {core.Pid}: config file missing: {cfgPath}"); continue; }
            if (info.Length > 4 * 1024 * 1024) { rejections.Add($"Core {core.Name} pid {core.Pid}: config > 4 MB, refusing to read."); continue; }
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) { rejections.Add($"Core {core.Name} pid {core.Pid}: config is a reparse point."); continue; }
            if (info.LastWriteTimeUtc > core.CreationUtc.UtcDateTime)
            { rejections.Add($"Core {core.Name} pid {core.Pid}: config LastWriteTime ({info.LastWriteTimeUtc:u}) is after core creation ({core.CreationUtc:u}) — config may have been regenerated; skipping this candidate."); continue; }

            var (coreKind, tunDns, tunAddr, ifaceName) = CoreConfigReader.ReadTunInfo(cfgPath);
            if (coreKind == TunCore.Unknown || ifaceName is null)
            { rejections.Add($"Core {core.Name} pid {core.Pid}: no TUN inbound in {Path.GetFileName(cfgPath)}."); continue; }
            if (!TunScanner.IsValidAlias(ifaceName))
            { rejections.Add($"Core {core.Name} pid {core.Pid}: TUN alias '{ifaceName}' fails the name regex."); continue; }
            var adapter = adapters.FirstOrDefault(a => a.Name.Equals(ifaceName, StringComparison.OrdinalIgnoreCase));
            if (adapter is null || !adapter.IsUp)
            { rejections.Add($"Core {core.Name} pid {core.Pid}: adapter '{ifaceName}' is not up."); continue; }
            var gatewayIp = tunAddr?.Split('/')[0];
            var adapterIps = adapter.IPv4Addresses.Concat(adapter.IPv6Addresses).ToList();
            if (gatewayIp is null || !adapterIps.Contains(gatewayIp, StringComparer.OrdinalIgnoreCase))
            { rejections.Add($"Core {core.Name} pid {core.Pid}: adapter '{ifaceName}' IPs [{string.Join(",", adapterIps)}] do not contain gateway {gatewayIp}."); continue; }

            // Other-VPN heuristic (alpha): another up adapter that looks like a VPN → AMBIGUOUS.
            var otherVpn = adapters.Any(a => !a.Name.Equals(ifaceName, StringComparison.OrdinalIgnoreCase) && a.IsUp &&
                (a.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase)
                 || a.Description.Contains("Wintun", StringComparison.OrdinalIgnoreCase)
                 || a.Description.Contains("WireGuard", StringComparison.OrdinalIgnoreCase)
                 || a.Description.Contains("TAP-Windows", StringComparison.OrdinalIgnoreCase)
                 || a.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)
                 || a.Description.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)));
            if (otherVpn)
                return new ScanResult("AMBIGUOUS", null,
                    rejections.Concat(["Another up adapter looks like a VPN; global NRPT would be unsafe."]).ToList(), expectedGui);

            // DNS candidates: live adapter DNS first (IPv4 and IPv6 both reported).
            var candidates = DnsCandidateResolver.Resolve(adapter.DnsServers, tunDns, coreKind, tunAddr);
            var verified = new List<string>();
            foreach (var c in candidates)
            {
                var idx = GetInterfaceIndex(adapter.Name);
                if (idx is null) { rejections.Add($"Adapter '{ifaceName}': cannot resolve interface index for route check."); continue; }
                if (!_sys.RouteMatches(c.Address, idx.Value))
                { rejections.Add($"DNS candidate {c.Address} ({c.Source}) does not route via '{ifaceName}'."); continue; }
                verified.Add(c.Address);
            }
            if (verified.Count == 0)
            { rejections.Add($"Core {core.Name} pid {core.Pid}: no DNS candidate on '{ifaceName}' routes via that interface."); continue; }
            var raw = $"READY|{core.Pid}|{GetInterfaceIndex(adapter.Name)}|{verified[0]}|{ifaceName}|{core.CreationUtc.ToUnixTimeSeconds()}";
            found.Add(new ScanCandidate(core.Name, core.Pid, ifaceName, GetInterfaceIndex(adapter.Name) ?? -1,
                Guid.Empty, verified, raw));
        }
        return TunScanner.Decide(found, rejections, expectedGui);
    }

    private int? GetInterfaceIndex(string adapterName)
    {
        try
        {
            var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name.Equals(adapterName, StringComparison.OrdinalIgnoreCase));
            return nic?.GetIPProperties().GetIPv4Properties()?.Index;
        }
        catch { return null; }
    }

    private string? FindV2rayNDirFromProcesses()
    {
        var procs = _sys.GetProcesses(["v2rayN.exe"]);
        var exe = procs.FirstOrDefault(p => p.ExecutablePath is not null)?.ExecutablePath;
        return exe is null ? null : Path.GetDirectoryName(exe);
    }

    // ---------- detect (read-only) ----------

    /// <summary>includeTimings=false is the LIGHT refresh the GUI timer
    /// and network-event handler use: scan + NRPT list only, no DNS
    /// timing samples. A timing sample can take ~11 s when the stall
    /// reproduces, so re-running them on every 5 s tick would keep the
    /// GUI permanently busy. Full timings run only on window open and on
    /// the Refresh button. The CLI always uses the default (full).</summary>
    public async Task<DetectSnapshot> DetectAsync(string? boundRoot, CancellationToken ct = default, bool includeTimings = true)
    {
        var scan = Scan(boundRoot);
        var adapters = _sys.GetAdapters();
        var tunAdapters = adapters.Where(a => a.Core != TunCore.Unknown || a.Name.Contains("tun", StringComparison.OrdinalIgnoreCase)).ToList();
        var installId = _store.ReadInstallId();
        // 0.2.1: listing NRPT rules must never crash detect. On li's machine
        // v0.2.0 died here with a bare "ERROR: 无效查询" because ListNrptRules
        // used WQL SELECT on the CDXML class. If listing fails now, detect
        // keeps the scan result and says so in the notes instead of losing it.
        var rules = new List<NrptRule>();
        string? nrptListNote = null;
        if (_sys.IsWindows)
        {
            try { rules.AddRange(_sys.ListNrptRules()); }
            catch (Exception ex)
            {
                nrptListNote = "NRPT list unavailable — PS_DnsClientNrptRule.Get "
                    + "(Root\\Microsoft\\Windows\\Dns) failed: " + ex.Message
                    + " Detect continued without NRPT data; fix will refuse until this is resolved.";
            }
            if (_sys.NrptListUsedRegistryFallback)
                // 0.2.2: print WHY CIM Get failed (LastNrptListError), not
                // just that it failed. On li's machine Get fails on every
                // detect while Add works — the next real-machine detect is
                // the first chance to see the reason.
                nrptListNote = "NRPT list came from the read-only registry fallback "
                    + "(CIM PS_DnsClientNrptRule.Get failed"
                    + (_sys.LastNrptListError is { } err ? ": " + err : "")
                    + "); values are listing-only, writes stay CIM.";
        }
        NrptRule? own = null;
        var state = _store.ReadState();
        if (installId is not null && state?.OwnRuleGuid is not null)
            own = NrptOwnership.FindOwnRule(rules, state.OwnRuleGuid, installId, out _);
        var conflicts = installId is null
            ? []
            : NrptOwnership.FindConflicts(rules, state?.OwnRuleGuid, installId);
        // 0.2.1: policy checks now THROW on failure (a failed check used to
        // silently return false = "no policy"). Detect must survive that:
        // record it as a conflict + note, keep the snapshot.
        try
        {
            if (_sys.IsDomainJoined())
                conflicts = conflicts.Concat([new NrptConflict("GroupPolicy", "Machine is domain-joined; NRPT changes are paused by policy.")]).ToList();
            if (_sys.GpoNrptPresent())
                conflicts = conflicts.Concat([new NrptConflict("GroupPolicy", "Group-policy NRPT rules exist; local changes are paused.")]).ToList();
        }
        catch (Exception ex)
        {
            conflicts = conflicts.Concat([new NrptConflict("PolicyCheck", "Policy check failed, treating as a conflict: " + ex.Message)]).ToList();
            nrptListNote = (nrptListNote is null ? "" : nrptListNote + " ")
                + "Policy check failed: " + ex.Message + " Fix will refuse until this is resolved.";
        }

        var tunRunning = scan.Verdict == "READY";
        var core = scan.Candidate is null ? TunCore.Unknown
            : scan.Candidate.CoreName.Equals("xray.exe", StringComparison.OrdinalIgnoreCase) ? TunCore.Xray
            : scan.Candidate.CoreName.Contains("sing-box", StringComparison.OrdinalIgnoreCase) ? TunCore.SingBox
            : TunCore.Other;
        // detect is read-only and quick: ONE A_AAAA + ONE AAAA sample per
        // domain. The full multi-sample diagnosis (which can take ~1 min when
        // the bug reproduces) runs only in fix/Smart mode.
        var timings = new List<DnsTiming>();
        if (tunRunning && includeTimings)
        {
            foreach (var domain in _settings.EffectiveDiagnoseDomains)
            {
                timings.Add(await SystemDiagnosis.TimeOneAsync(domain, "A_AAAA", ct));
                timings.Add(await SystemDiagnosis.TimeOneAsync(domain, "AAAA", ct));
            }
        }
        var candidates = scan.Candidate is null ? []
            : scan.Candidate.DnsServers.Select(s => new DnsCandidate(s, DnsSource.LiveAdapter, Verified: false)).ToList();
        var notes = scan.Verdict switch
        {
            "READY" => $"TUN ready: {scan.Candidate!.TunAlias} via {scan.Candidate.CoreName}, DNS {string.Join(",", scan.Candidate.DnsServers)}.",
            "AMBIGUOUS" => "AMBIGUOUS: " + string.Join(" ", scan.Rejections),
            _ => "WAIT: " + string.Join(" ", scan.Rejections),
        };
        if (nrptListNote is not null) notes += " " + nrptListNote;
        return new DetectSnapshot(DateTimeOffset.UtcNow,
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            _sys.IsWindows, _sys.IsAdmin, tunAdapters, adapters,
            scan.V2rayNExePath, scan.Candidate?.CoreName, null, [],
            core, rules, own, conflicts, timings, candidates, notes);
    }

    // ---------- fix ----------

    /// <summary>0.4.7: the GUI "安装 TUN 补丁" path — apply the NRPT
    /// rule DIRECTLY, no Smart diagnosis, no probe. li's 0.4.6 log
    /// proves why: Install ran the full Smart diagnosis again
    /// (antigravity A_AAAA 11,036 / 11,037 ms, AAAA failures,
    /// Diagnosis lines) AFTER the service was already registered and
    /// started — that diagnosis alone takes ~1 minute (several 11 s
    /// samples) and only then did "Applied NRPT rule" appear. The
    /// diagnosis is redundant at install time: li already clicked
    /// button 3 and saw the problem, and Install is an explicit
    /// "just install it" action. Diagnosis lives ONLY in the two
    /// detection buttons (GUI OnDiagnoseAsync) and in CLI `fix`
    /// (FixAsync force:false, Smart gate) — both unchanged.
    /// What still runs here, exactly as in FixAsync: the Scan READY
    /// gate (TUN must be up), NRPT listing + conflict/policy checks,
    /// the already-applied early return, the create, and the
    /// post-create verification (re-read + effective policy). What
    /// does NOT run: no DiagnoseAsync (no antigravity, no A_AAAA
    /// samples), no Probe lines. Install time is seconds, not ~1 min.
    /// The service worker is UNCHANGED (Worker still calls FixAsync
    /// force:false): after this install the rule is already there,
    /// so the worker's reconcile hits the 0.3.0 already-applied
    /// early return and runs no diagnosis; if the service ever
    /// starts with TUN on and no rule yet, it still Smart-diagnoses
    /// once and then applies — the autonomous path, by design.</summary>
    public Task<(bool Applied, string Message)> ApplyDirectAsync(string? boundRoot, CancellationToken ct = default)
        => FixAsync(boundRoot, dryRun: false, force: true, ct, skipProbe: true);

    public async Task<(bool Applied, string Message)> FixAsync(
        string? boundRoot, bool dryRun, bool force, CancellationToken ct = default, string? modeOverride = null,
        bool skipProbe = false)
    {
        if (!_sys.IsWindows) return (false, "Fix requires Windows 10/11.");
        if (!_sys.IsAdmin) return (false, "Administrator is required to create an NRPT rule. Re-run elevated.");
        var installId = _store.GetOrCreateInstallId();
        var scan = Scan(boundRoot);
        if (scan.Verdict != "READY")
            return (false, $"Not applying: scan verdict is {scan.Verdict}. " + string.Join(" ", scan.Rejections));
        var candidate = scan.Candidate!;
        IReadOnlyList<NrptRule> rules;
        try { rules = _sys.ListNrptRules(); }
        catch (Exception ex)
        {
            // Listing is a precondition for a safe write: without knowing
            // what rules already exist we must not create one. Fail with the
            // failing call named, never with a bare error and never blindly.
            return (false, "Cannot list NRPT rules — PS_DnsClientNrptRule.Get "
                + "(Root\\Microsoft\\Windows\\Dns) failed: " + ex.Message
                + " Refusing to modify NRPT.");
        }
        var state = _store.ReadState();
        var conflicts = NrptOwnership.FindConflicts(rules, state?.OwnRuleGuid, installId);
        // 0.2.1: a failed policy check is an error, not a "no policy"
        // answer. Refuse to write, naming the failed call.
        try
        {
            if (_sys.IsDomainJoined() || _sys.GpoNrptPresent())
                conflicts = conflicts.Concat([new NrptConflict("GroupPolicy", "Domain-joined or GPO NRPT present; refusing to modify.")]).ToList();
        }
        catch (Exception ex)
        {
            return (false, "Cannot verify domain/GPO policy — " + ex.Message + " Refusing to modify NRPT.");
        }
        if (conflicts.Count > 0)
            return (false, "CONFLICT — refusing to modify NRPT: " + string.Join(" ", conflicts.Select(c => c.Detail)));

        // 0.3.0 long-term fix (final review): if our rule is already there
        // with exactly the servers this scan found, return NOW — no probe,
        // no Smart diagnosis. Before this, every service reconcile (every
        // 5 s) re-ran the probe + the full diagnosis (up to ~60 s when the
        // stall reproduces) even though nothing had changed: wasted work,
        // log spam, and a needless re-write risk. The later check (after
        // probing) stays: if a probe fails, verifiedServers can differ from
        // the scan servers and the update path must still run.
        var ownGuidEarly = state?.OwnRuleGuid;
        if (ownGuidEarly is not null)
        {
            var existingEarly = NrptOwnership.FindOwnRule(rules, ownGuidEarly, installId, out var ambEarly);
            if (ambEarly) return (false, "Ambiguous own rule on the system (GUID exists but comment mismatches); refusing to touch it. Run emergency-recover.");
            if (existingEarly is not null && existingEarly.NameServers.SequenceEqual(candidate.DnsServers))
            {
                if (VerifyOwnRulePresent(ownGuidEarly, candidate.DnsServers))
                    return (true, $"Already applied and verified: own rule {ownGuidEarly} -> {string.Join(",", candidate.DnsServers)}");
                return (false, "Own rule exists but effective policy does not show it; refusing to claim success.");
            }
        }

        // Verify every candidate server actually answers through the TUN before writing.
        // 0.4.7: skipProbe is ONLY for the GUI "安装 TUN 补丁" path
        // (ApplyDirectAsync below). The user already ran button 3
        // ("检测 TUN 是否有问题") and saw the 11 s stall, or clicked
        // Install as an explicit choice — re-proving it would add
        // ~1 minute to an install that should take seconds. The
        // servers are taken straight from the Scan: they are the TUN
        // adapter's DNS as v2rayN/Xray configured it, and Scan already
        // route-checked each one through the TUN interface (a dead
        // entry would fail that check). The post-create verification
        // below (re-read the rule + effective policy) still runs, and
        // the real functional check is button 4 afterwards — it
        // measures the actual A_AAAA (2 ms when fixed). CLI `fix`
        // (force:false) still probes AND Smart-diagnoses, unchanged.
        var verifiedServers = new List<string>();
        if (skipProbe)
        {
            verifiedServers.AddRange(candidate.DnsServers);
            Log($"直接写规则：用 TUN 上的 DNS {string.Join(",", verifiedServers)}（安装时不重复检测，检测只在「检测 TUN 是否有问题 / 是否修复好」里跑）。");
        }
        else
        {
            foreach (var server in candidate.DnsServers)
            {
                var (ok, ms, detail) = await RawDnsProbe.ProbeAsync(server, "www.google.com", _settings.ProbeTimeoutMs, ct);
                Log($"Probe {server}: {(ok ? "OK" : "FAIL")} {ms} ms ({detail})");
                if (ok) verifiedServers.Add(server);
            }
        }
        if (verifiedServers.Count == 0)
            return (false, "No DNS candidate answered the probe; refusing to write an NRPT rule.");

        // Smart mode: measure the actual system-resolver symptom first.
        // The three controls all failing on li's machine (StrictRoute off,
        // sing-box TUN, BlockAAAA on) means the gate must be the SYMPTOM
        // (slow A_AAAA), not a presumed mechanism.
        // Precedence: explicit --mode for this run > stored preference > default.
        var mode = modeOverride ?? state?.Mode ?? _settings.Mode;
        if (!force && mode == "Smart")
        {
            var core = candidate.CoreName.Equals("xray.exe", StringComparison.OrdinalIgnoreCase) ? TunCore.Xray : TunCore.SingBox;
            // 0.4.6: stream each sample live as it finishes (same
            // onSample path the GUI uses) — before this, the CLI /
            // service only saw the aggregate Diagnosis lines after
            // the whole ~1 min diagnosis returned.
            var diag = await SystemDiagnosis.DiagnoseAsync(_settings, core, tunRunning: true, ct,
                onSample: s => Log(s.Success
                    ? $"{s.Domain} {s.QueryKind}: {s.Milliseconds} ms"
                    : $"{s.Domain} {s.QueryKind}: 失败（{s.Milliseconds} ms）"));
            foreach (var s in DnsStats.All(diag.Samples, _settings.SlowThresholdMs))
                Log($"Diagnosis {s.QueryKind}: n={s.Samples} P50={s.P50Ms}ms P95={s.P95Ms}ms max={s.MaxMs}ms timeout-rate={s.TimeoutRate:P0}");
            SaveDiagnosis(diag.Summary);
            if (!diag.Reproduced)
                return (false, "Smart diagnosis did NOT reproduce a slow A_AAAA: " + diag.Summary + " Use --force to apply anyway (AlwaysSync).");
            Log("Diagnosis reproduced the slow lookup; proceeding to apply NRPT.");
        }

        var ownGuid = state?.OwnRuleGuid;
        if (ownGuid is not null)
        {
            var existing = NrptOwnership.FindOwnRule(rules, ownGuid, installId, out var ambiguous);
            if (ambiguous) return (false, "Ambiguous own rule on the system (GUID exists but comment mismatches); refusing to touch it. Run emergency-recover.");
            if (existing is not null && existing.NameServers.SequenceEqual(verifiedServers))
            {
                // Verify the effective policy actually shows OUR rule (by GUID,
                // not just any rule with the same servers — a foreign rule could
                // coincidentally list the same servers).
                if (VerifyOwnRulePresent(ownGuid, verifiedServers))
                    return (true, $"Already applied and verified: own rule {ownGuid} -> {string.Join(",", verifiedServers)}");
                return (false, "Own rule exists but effective policy does not show it; refusing to claim success.");
            }
            if (existing is not null)
            {
                // Update = delete own + recreate (CIM has no in-place NameServers update path we trust).
                if (dryRun) return (false, $"DRY RUN: would update own rule {ownGuid} to {string.Join(",", verifiedServers)}");
                MarkDirty(state, installId);
                _sys.DeleteOwnRuleByGuid(ownGuid, installId);
            }
        }

        if (dryRun)
            return (false, $"DRY RUN: would create NRPT '.' -> {string.Join(",", verifiedServers)} (comment Owner={NrptOwnership.OwnerTag}, InstallId={installId}). No changes made.");

        // Dirty flag BEFORE mutation (alpha): a crash/timeout after Add still triggers cleanup.
        MarkDirty(state, installId);
        var comment = NrptOwnership.BuildComment(installId);
        string newGuid;
        try
        {
            newGuid = _sys.CreateNrptRule(verifiedServers, comment);
        }
        catch (Exception ex)
        {
            CleanupOwnRule(installId);
            return (false, "Create failed; cleanup attempted: " + ex.Message);
        }
        // Verify by re-reading, then verify the effective policy shows it.
        var created = _sys.GetNrptRuleByGuid(newGuid);
        if (created is null || !NrptOwnership.IsOwnRule(created, newGuid, installId) || !created.NameServers.SequenceEqual(verifiedServers))
        {
            CleanupOwnRule(installId);
            return (false, "Post-create verification failed; rule removed.");
        }
        if (!VerifyOwnRulePresent(newGuid, verifiedServers))
        {
            CleanupOwnRule(installId);
            return (false, "Effective policy does not show the new rule; rule removed.");
        }
        SaveState(installId, newGuid, verifiedServers, mode);
        Log($"Applied NRPT rule {newGuid} -> {string.Join(",", verifiedServers)} (verified in effective policy).");
        return (true, $"Applied and verified: NRPT '.' -> {string.Join(",", verifiedServers)} (rule {newGuid}).");
    }

    /// <summary>Verify the effective policy shows OUR rule (matched by GUID),
    /// not merely some rule with the same servers.</summary>
    private bool VerifyOwnRulePresent(string ownGuid, IReadOnlyList<string> servers)
    {
        try
        {
            var rule = _sys.GetNrptRuleByGuid(ownGuid);
            return rule is not null
                && rule.Namespace.Trim() == "."
                && rule.NameServers.SequenceEqual(servers);
        }
        catch { return false; }
    }

    // Dirty flag: a plain marker file, set BEFORE any NRPT mutation and
    // cleared only after post-write verification. A crash/timeout after Add
    // still triggers cleanup on next start (adopted from the alpha).
    private void MarkDirty(InstallState? state, string installId)
    {
        File.WriteAllText(Path.Combine(_store.BaseDir, "dirty.flag"),
            $"dirty {DateTimeOffset.UtcNow:u} install={installId}");
    }

    private void ClearDirty()
    {
        var flag = Path.Combine(_store.BaseDir, "dirty.flag");
        if (File.Exists(flag)) File.Delete(flag);
    }

    private InstallState NewState(string installId) => new(
        installId, null, [], _settings.Mode, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

    private void SaveState(string installId, string ruleGuid, IReadOnlyList<string> servers, string mode)
    {
        var prev = _store.ReadState();
        _store.WriteState(new InstallState(installId, ruleGuid, servers, mode,
            prev?.LastDiagnosisSummary, prev?.LastDiagnosisUtc, prev?.CreatedUtc ?? DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        ClearDirty();
    }

    private void SaveDiagnosis(string summary)
    {
        var prev = _store.ReadState();
        var installId = prev?.InstallId ?? _store.GetOrCreateInstallId();
        _store.WriteState(new InstallState(installId, prev?.OwnRuleGuid, prev?.OwnRuleServers ?? [],
            prev?.Mode ?? _settings.Mode, summary, DateTimeOffset.UtcNow,
            prev?.CreatedUtc ?? DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
    }

    // ---------- unfix / cleanup ----------

    /// <summary>Remove ONLY our own rule(s), found by SCANNING the
    /// live NRPT list — never by the state file alone.
    /// 0.4.7 root cause (li's uninstall log, 2026-12-10): the old
    /// code returned "No own rule recorded in state; nothing to
    /// remove" when state.json had no GUID, while rule
    /// {3B88A720-061A-455A-A98F-B69F55180C2E} was still live in
    /// PowerShell — and the old CleanupOwnRule ERASED the recorded
    /// GUID whenever a listing did not show the rule
    /// (own is null → SaveStateAfterRemoval), so one listing that
    /// missed the rule orphaned it forever: the service never
    /// removed it on TUN-off and uninstall never deleted it.
    /// The state file is now only a hint: CleanupOwnRule finds our
    /// rules by GUID first, then by the Comment marker
    /// (Owner=v2rayN-DNS-Fix + InstallId) in the live list, and it
    /// NEVER clears the record merely because a listing missed the
    /// rule — a missed listing is a possibly-blind listing (on li's
    /// machine CIM Get fails and every listing is the read-only
    /// registry fallback), not proof the rule is gone.
    /// Ok=false means refused/failed (ambiguous, listing failed,
    /// delete threw). Ok=true means no own rule remains as far as
    /// the available reads can tell — either deleted (Removed &gt; 0)
    /// or none found (Removed == 0). When Removed == 0 AND the
    /// record was kept (see CleanupOwnRule), the message says so:
    /// callers that must not orphan a rule (CLI/GUI uninstall)
    /// check ReadState()?.OwnRuleGuid after this call and abort
    /// service deletion while the record is kept.</summary>
    public Task<(bool Ok, int Removed, string Message)> UnfixAsync()
    {
        if (!_sys.IsWindows) return Task.FromResult<(bool, int, string)>((false, 0, "Unfix requires Windows 10/11."));
        var installId = _store.ReadInstallId();
        if (installId is null)
            return Task.FromResult<(bool, int, string)>((true, 0, "没有安装记录（owner.txt 不在），不用删规则。"));
        var (ok, removed) = CleanupOwnRule(installId);
        if (!ok)
            return Task.FromResult<(bool, int, string)>((false, removed, "自己的规则删不掉（见日志），没敢继续。"));
        if (removed > 0)
            return Task.FromResult<(bool, int, string)>((true, removed, $"已删除自己的规则 {removed} 条。"));
        var keptGuid = _store.ReadState()?.OwnRuleGuid;
        if (keptGuid is not null)
            return Task.FromResult<(bool, int, string)>((true, 0,
                $"按备注扫了一遍，没找到自己的规则，不用删。但状态文件还记得规则 {keptGuid}，"
                + "列表可能没读全，记录没清——如果 PowerShell 里还能看到它，请手动删。"));
        return Task.FromResult<(bool, int, string)>((true, 0, "按备注扫了一遍，没找到自己的规则，不用删。"));
    }

    /// <summary>0.4.7: delete OUR rules by scanning the live NRPT
    /// list. Order: (1) the recorded GUID, if any — exact identity;
    /// (2) if the listing does not show it, a direct Get-by-GUID
    /// (a different read path from the listing — on li's machine
    /// list-all CIM Get fails while Get-by-Name may still work);
    /// (3) the Comment-marker scan (FindOwnedRules) — finds our
    /// rules even when the state file lost the GUID.
    /// The record is cleared ONLY after a rule was actually deleted,
    /// or when two reads agree the rule is gone (listing misses it
    /// AND a real CIM Get-by-Name — not the list fallback — returns
    /// null). It is NEVER cleared merely because a listing missed
    /// the rule: that was the 0.4.6 bug. When the record is kept,
    /// a warning is logged (deduped per Engine instance, so the
    /// service worker's 5 s loop does not spam the log) and the
    /// caller can see the kept GUID in state.json.
    /// Returns (Ok, Removed): Ok=false on refusal/failure
    /// (ambiguous, listing failed, a delete threw); Removed counts
    /// the rules actually deleted.</summary>
    private (bool Ok, int Removed) CleanupOwnRule(string installId)
    {
        var state = _store.ReadState();
        var knownGuid = state?.OwnRuleGuid;
        try
        {
            var rules = _sys.ListNrptRules();
            if (knownGuid is not null)
            {
                var own = NrptOwnership.FindOwnRule(rules, knownGuid, installId, out var ambiguous);
                if (ambiguous)
                {
                    Log("清理拒绝：自己的规则归属变了（GUID 在但备注对不上），没敢删，请手动检查。");
                    return (false, 0);
                }
                if (own is not null)
                {
                    _sys.DeleteOwnRuleByGuid(knownGuid, installId);
                    SaveStateAfterRemoval(installId);
                    ClearDirty();
                    Log($"已删除自己的规则 {knownGuid}。");
                    return (true, 1);
                }
                // Not in the listing — do NOT erase the record yet.
                // Try the direct Get-by-GUID read: it is a different
                // call from list-all, so it can see a rule the
                // listing missed.
                var byGuid = _sys.GetNrptRuleByGuid(knownGuid);
                if (byGuid is not null)
                {
                    if (!NrptOwnership.IsOwnRule(byGuid, knownGuid, installId))
                    {
                        Log("清理拒绝：自己的规则归属变了（按 GUID 找到的规则备注对不上），没敢删，请手动检查。");
                        return (false, 0);
                    }
                    _sys.DeleteOwnRuleByGuid(knownGuid, installId);
                    SaveStateAfterRemoval(installId);
                    ClearDirty();
                    Log($"已删除自己的规则 {knownGuid}（列表里没看到它，按 GUID 直接找到的）。");
                    return (true, 1);
                }
            }
            // Marker scan: our rules by Comment, even when the state
            // file lost the GUID. Each delete re-reads by GUID
            // inside DeleteOwnRuleByGuid, so a rule whose ownership
            // changed since the listing is refused, not deleted.
            var owned = NrptOwnership.FindOwnedRules(rules, installId);
            if (owned.Count > 0)
            {
                var removed = 0;
                foreach (var rule in owned)
                {
                    try
                    {
                        _sys.DeleteOwnRuleByGuid(rule.Name, installId);
                    }
                    catch (Exception ex)
                    {
                        // Partial: some rules are gone, some remain.
                        // Do NOT clear the record — the remaining rules
                        // are still findable by marker scan next time —
                        // and report the partial count honestly.
                        Log($"清理到一半停下了：删规则 {rule.Name} 失败（{ex.Message}），剩下的没敢动。");
                        return (false, removed);
                    }
                    removed++;
                    Log($"已删除自己的规则 {rule.Name}（按备注找到的，状态文件里没记它）。");
                }
                SaveStateAfterRemoval(installId);
                ClearDirty();
                return (true, removed);
            }
            // Nothing of ours in the listing. Clear the record only
            // when absence is confirmed by a second, independent
            // read: a real CIM Get-by-Name (LastGetByGuidUsedListFallback
            // false) that returned null. When Get-by-Name itself fell
            // back to the same listing, it adds no information — keep
            // the record and warn, so a later healthy listing can
            // still find and delete the rule.
            if (knownGuid is null)
            {
                ClearDirty();
                return (true, 0);
            }
            var authoritative = !_sys.LastGetByGuidUsedListFallback;
            if (authoritative)
            {
                SaveStateAfterRemoval(installId);
                ClearDirty();
                return (true, 0);
            }
            var warning = $"状态文件记得规则 {knownGuid}，但 NRPT 列表里没看到它，而且按 GUID 直接查也只能用列表后备（CIM Get 失败），"
                + "没法确认规则真的不在——没敢清记录，也没删任何东西。";
            if (warning != _lastCleanupWarning)
            {
                _lastCleanupWarning = warning;
                Log(warning);
            }
            ClearDirty();
            return (true, 0);
        }
        catch (Exception ex)
        {
            Log("清理失败：" + ex.Message);
            return (false, 0);
        }
    }

    // Last record-kept warning logged by CleanupOwnRule, so the
    // service worker's 5 s loop does not repeat the same warning
    // into diagnostic.log thousands of times a day while the
    // listing stays blind. Per Engine instance; a new GUID (or a
    // new process) logs again.
    private string? _lastCleanupWarning;

    private void SaveStateAfterRemoval(string installId)
    {
        var prev = _store.ReadState();
        _store.WriteState(new InstallState(installId, null, [], prev?.Mode ?? _settings.Mode,
            prev?.LastDiagnosisSummary, prev?.LastDiagnosisUtc,
            prev?.CreatedUtc ?? DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
    }

    /// <summary>Service-start recovery: if TUN is not running,
    /// remove our rule. Runs on start, on network change and on
    /// state change — NOT on a 30 s idle timer (deliberate change
    /// from the alpha, which re-ran cleanup every 30 s while idle).
    /// 0.4.7: the old guard skipped the scan entirely when the
    /// state file had no GUID (and no dirty flag) — that is exactly
    /// how 0.4.6 orphaned {3B88...}: the record was already gone,
    /// so the worker never even looked for the rule. The scan now
    /// runs whenever this install exists (owner.txt present) and
    /// TUN is off, regardless of state: CleanupOwnRule finds our
    /// rules by Comment marker even with an empty state. Cost is
    /// one local NRPT listing per 5 s loop iteration while TUN is
    /// off — no network, no CIM writes — and it is the only way the
    /// service can heal an orphaned rule on its own. When nothing
    /// is found and nothing is recorded, the call is silent (no
    /// log line), so a steady TUN-off state does not churn the log.</summary>
    public bool RecoverStaleRule(string? boundRoot)
    {
        if (!_sys.IsWindows) return true;
        var installId = _store.ReadInstallId();
        if (installId is null) return true;
        var scan = Scan(boundRoot);
        if (scan.Verdict == "READY") return true; // TUN still running; rule may legitimately stay.
        return CleanupOwnRule(installId).Ok;
    }

    // ---------- status ----------

    public string Status()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"State machine: {_state}");
        sb.AppendLine($"OS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription} (Windows: {_sys.IsWindows}, Admin: {_sys.IsAdmin})");
        var installId = _store.ReadInstallId();
        sb.AppendLine($"InstallId: {installId ?? "(none — not installed)"}");
        var state = _store.ReadState();
        sb.AppendLine($"Own NRPT rule: {state?.OwnRuleGuid ?? "(none)"} -> {string.Join(",", state?.OwnRuleServers ?? [])}");
        sb.AppendLine($"Mode: {state?.Mode ?? _settings.Mode}");
        if (state?.LastDiagnosisSummary is not null) sb.AppendLine($"Last diagnosis: {state.LastDiagnosisSummary}");
        if (File.Exists(Path.Combine(_store.BaseDir, "dirty.flag"))) sb.AppendLine("WARNING: dirty flag is set — a previous mutation was not verified.");
        return sb.ToString();
    }
}
