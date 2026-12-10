namespace DnsFix.Core;

/// <summary>
/// TUN lifecycle states. UNKNOWN means "evidence is insufficient — change
/// nothing"; ERROR means "something failed — log it and fall back to a safe
/// state (remove our rule only if we can prove TUN is gone)".
/// There is deliberately NO unconditional 5–10 s delay before removing a rule
/// after TUN stops: once core-exit + route-gone + DNS-entry-unreachable are
/// confirmed, the rule is removed promptly (see Engine).
/// </summary>
public enum TunState
{
    Off,        // No TUN adapter up, no core running.
    Starting,   // Core process appeared / adapter is coming up, not yet usable.
    Verifying,  // Adapter is up; DNS entry is being probed before any NRPT write.
    On,         // TUN up, DNS entry verified, our NRPT rule (if enabled) is in place.
    Stopping,   // Core exited / adapter going down; confirming before cleanup.
    Unknown,    // Conflicting or missing evidence — do not touch the system.
    Error,      // A step failed — log, do not guess.
}

public static class StateMachine
{
    private static readonly Dictionary<TunState, HashSet<TunState>> Allowed = new()
    {
        [TunState.Off]       = [TunState.Starting, TunState.Unknown, TunState.Error, TunState.Off],
        [TunState.Starting]  = [TunState.Verifying, TunState.Stopping, TunState.Unknown, TunState.Error, TunState.Off],
        [TunState.Verifying] = [TunState.On, TunState.Stopping, TunState.Unknown, TunState.Error, TunState.Off],
        [TunState.On]        = [TunState.Stopping, TunState.Unknown, TunState.Error, TunState.Off],
        [TunState.Stopping]  = [TunState.Off, TunState.Starting, TunState.Unknown, TunState.Error],
        [TunState.Unknown]   = [TunState.Off, TunState.Starting, TunState.On, TunState.Error, TunState.Unknown],
        [TunState.Error]     = [TunState.Off, TunState.Starting, TunState.Unknown, TunState.Error],
    };

    public static bool CanTransition(TunState from, TunState to) =>
        Allowed.TryGetValue(from, out var set) && set.Contains(to);

    /// <summary>Transition with guard: illegal transitions are rejected (returned false) instead of applied.</summary>
    public static bool TryTransition(ref TunState current, TunState next)
    {
        if (!CanTransition(current, next)) return false;
        current = next;
        return true;
    }

    /// <summary>
    /// Decide the next state from fresh evidence. This is the only place the
    /// adapter/process/probe evidence is combined, so the logic is testable.
    /// </summary>
    public static TunState Evaluate(
        bool tunAdapterUp,
        bool coreProcessRunning,
        bool dnsEntryReachable,
        TunState current)
    {
        if (!tunAdapterUp && !coreProcessRunning)
            return current is TunState.On or TunState.Verifying or TunState.Starting
                ? TunState.Stopping
                : TunState.Off;
        if (tunAdapterUp && coreProcessRunning && dnsEntryReachable) return TunState.On;
        if (tunAdapterUp && coreProcessRunning) return TunState.Verifying;
        if (coreProcessRunning && !tunAdapterUp) return TunState.Starting;
        // Adapter up but core gone = stale/leftover adapter. Do NOT treat as On.
        return TunState.Unknown;
    }
}
