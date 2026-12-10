namespace DnsFix.Core;

/// <summary>What one service reconcile did. The worker logs only when
/// this CHANGES, so a steady state stays silent by design (0.3.0).</summary>
public enum ReconcileOutcome
{
    /// <summary>TUN is on, our rule was absent, it was written and verified.</summary>
    Applied,
    /// <summary>TUN is on and our rule is already there, verified — nothing written.</summary>
    AlreadyApplied,
    /// <summary>TUN is off and our rule was present — it was removed.</summary>
    Removed,
    /// <summary>TUN is off and no own rule exists — nothing to remove.</summary>
    NoRuleToRemove,
    /// <summary>TUN is not up (or mode is DetectOnly) — nothing applied, nothing removed.</summary>
    NotReady,
    /// <summary>Refused or failed (conflict, listing failure, delete threw) — see Message.</summary>
    Refused,
}

/// <summary>0.4.8: the service worker's reconcile, extracted from
/// Worker.cs so it can be driven and proven in tests without a service
/// host. One call = one re-read of the REAL state (Scan + live NRPT
/// list), then exactly the action that state calls for, and nothing
/// else:
/// - TUN READY and our rule absent → write it DIRECTLY
///   (Engine.ApplyDirectAsync: Scan gate, conflict/policy checks,
///   create, post-create verification). NO Smart diagnosis here.
///   The diagnosis already happened before install (GUI button 3 /
///   CLI `fix`), and re-running ~1 min of 11 s samples on EVERY TUN
///   toggle was the real delay behind li's "5–10 s" (the 5 s wait was
///   only the smaller half: the first event's Scan is often not READY
///   yet while the core is still starting, so that wake was wasted
///   and the apply waited for the next wake — then paid for a full
///   diagnosis). Smart stays where it belongs: CLI `fix` (force:false)
///   and the two GUI detection buttons, both unchanged.
/// - TUN not READY → RecoverStaleRule (remove our rule if present,
///   silent no-op otherwise). The service only ever runs when it was
///   installed, i.e. the user already opted in; maintenance must not
///   re-litigate that choice on every toggle.
/// - No-op outcomes (AlreadyApplied / NoRuleToRemove) write nothing
///   and create nothing: an unrelated network event (Wi-Fi switch)
///   costs one Scan + one listing and zero mutations.</summary>
public sealed class ServiceReconciler
{
    private readonly Engine _engine;
    private readonly IWindowsSystem _sys;
    private readonly StateStore _store;

    public ServiceReconciler(Engine engine, IWindowsSystem sys, StateStore store)
    {
        _engine = engine;
        _sys = sys;
        _store = store;
    }

    public async Task<(ReconcileOutcome Outcome, string Message)> ReconcileOnceAsync(CancellationToken ct = default)
    {
        var scan = _engine.Scan(null);
        if (scan.Verdict == "READY")
        {
            if (_store.ReadState()?.Mode == "DetectOnly")
                return (ReconcileOutcome.NotReady, "DetectOnly mode — not applying.");
            var (applied, msg) = await _engine.ApplyDirectAsync(null, ct);
            if (!applied) return (ReconcileOutcome.Refused, msg);
            return msg.Contains("Already applied")
                ? (ReconcileOutcome.AlreadyApplied, msg)
                : (ReconcileOutcome.Applied, msg);
        }

        var hadRule = OwnRulePresent();
        var ok = _engine.RecoverStaleRule(null);
        if (!ok) return (ReconcileOutcome.Refused, "RecoverStaleRule failed; rule state unknown.");
        return hadRule
            ? (ReconcileOutcome.Removed, "TUN is off; own rule removed.")
            : (ReconcileOutcome.NoRuleToRemove, "TUN is off; no own rule to remove.");
    }

    /// <summary>Is one of OUR rules live right now? Read from the live
    /// NRPT list by Comment marker (0.4.7 rule), never from the state
    /// file alone. A listing failure is treated as "unknown", not as
    /// "no rule" — the caller (RecoverStaleRule) still runs and decides.</summary>
    private bool OwnRulePresent()
    {
        var installId = _store.ReadInstallId();
        if (installId is null) return false;
        try
        {
            return NrptOwnership.FindOwnedRules(_sys.ListNrptRules(), installId).Count > 0;
        }
        catch
        {
            return false;
        }
    }
}
