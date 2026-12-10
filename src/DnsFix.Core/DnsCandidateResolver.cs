using System.Net;

namespace DnsFix.Core;

/// <summary>
/// DNS-candidate priority, per report §7.3. Pure function — no system calls,
/// fully unit-tested.
///   1. Live TUN adapter's actual DNS (first priority, never skipped).
///   2. Running core config's TUN DNS — Xray settings.dns, or sing-box's
///      derived dns_address (next address after the TUN address).
///   3. Template defaults — Xray 1.1.1.1/8.8.8.8, sing-box 172.18.0.2.
///   4. Nothing verified → no candidate at all; the caller must NOT write a rule.
/// AAAA queries do NOT need an IPv6 DNS server: an IPv4 server answers AAAA
/// records fine. So an IPv4-only candidate list is complete and correct.
/// </summary>
public static class DnsCandidateResolver
{
    public static readonly IReadOnlyList<string> XrayTemplateDefaults = ["1.1.1.1", "8.8.8.8"];

    /// <summary>sing-box default dns_address: next address after the TUN address.</summary>
    public static string? DeriveSingBoxDnsAddress(string? tunAddressCidr)
    {
        if (string.IsNullOrWhiteSpace(tunAddressCidr)) return null;
        var ipText = tunAddressCidr.Split('/')[0].Trim();
        if (!IPAddress.TryParse(ipText, out var ip)) return null;
        var bytes = ip.GetAddressBytes();
        // Increment the last byte (works for /30 IPv4 and /126 IPv6 point-to-point
        // subnets used by v2rayN's templates: 172.18.0.1 -> 172.18.0.2,
        // fdfe:dcba:9876::1 -> fdfe:dcba:9876::2). Overflow in the last byte
        // means the subnet is degenerate; return null instead of guessing.
        if (bytes[^1] == 0xFF) return null;
        bytes[^1]++;
        return new IPAddress(bytes).ToString();
    }

    public static IReadOnlyList<DnsCandidate> Resolve(
        IReadOnlyList<string> liveAdapterDns,
        IReadOnlyList<string> coreConfigDns,
        TunCore core,
        string? singBoxTunAddressCidr)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DnsCandidate>();

        void AddRange(IEnumerable<string> addresses, DnsSource source)
        {
            foreach (var raw in addresses)
            {
                var a = raw.Trim();
                if (a.Length == 0) continue;
                if (!IPAddress.TryParse(a, out _)) continue; // never forward a hostname as a server
                if (!seen.Add(a)) continue;
                result.Add(new DnsCandidate(a, source, Verified: false));
            }
        }

        AddRange(liveAdapterDns, DnsSource.LiveAdapter);
        AddRange(coreConfigDns, DnsSource.RunningCoreConfig);

        if (result.Count == 0)
        {
            // Template defaults only as a last resort, and only for a known core.
            if (core == TunCore.Xray) AddRange(XrayTemplateDefaults, DnsSource.TemplateDefault);
            else if (core == TunCore.SingBox)
            {
                var derived = DeriveSingBoxDnsAddress(singBoxTunAddressCidr);
                if (derived is not null) AddRange([derived], DnsSource.TemplateDefault);
                else AddRange(["172.18.0.2"], DnsSource.TemplateDefault); // v2rayN template default subnet
            }
            // Mihomo / Other / Unknown: no template default. No candidate = no rule.
        }

        return result;
    }
}
