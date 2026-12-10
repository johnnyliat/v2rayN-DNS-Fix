using System.Text.Json;

namespace DnsFix.Core;

/// <summary>
/// Reads ONLY the TUN-related fields of a running core's config file, to
/// confirm which core owns the TUN interface and what DNS entry it declared.
/// Never reads, logs or stores node credentials, UUIDs, passwords, subscription
/// URLs, or any outbound/server section. Unknown/missing fields are ignored.
/// Supports the v2rayN-generated layouts:
///   Xray:    inbounds[] where protocol == "tun", settings.dns[], settings.name, settings.gateway[]
///   sing-box: inbounds[] where type == "tun", address[], dns_address (optional), interface_name
/// Returns (core, tunDns, tunAddressCidr, interfaceName).
/// </summary>
public static class CoreConfigReader
{
    public static (TunCore Core, IReadOnlyList<string> TunDns, string? TunAddressCidr, string? InterfaceName)
        ReadTunInfo(string configPath)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
            if (!doc.RootElement.TryGetProperty("inbounds", out var inbounds)
                || inbounds.ValueKind != JsonValueKind.Array)
                return (TunCore.Unknown, [], null, null);

            foreach (var inbound in inbounds.EnumerateArray())
            {
                // Xray
                if (inbound.TryGetProperty("protocol", out var proto)
                    && proto.GetString() == "tun"
                    && inbound.TryGetProperty("settings", out var settings))
                {
                    var dns = new List<string>();
                    if (settings.TryGetProperty("dns", out var dnsEl) && dnsEl.ValueKind == JsonValueKind.Array)
                        dns.AddRange(dnsEl.EnumerateArray().Select(e => e.GetString()!).Where(s => s is not null));
                    string? gw = null, name = null;
                    if (settings.TryGetProperty("gateway", out var gwEl) && gwEl.ValueKind == JsonValueKind.Array)
                        gw = gwEl.EnumerateArray().Select(e => e.GetString()).FirstOrDefault(s => s is not null);
                    if (settings.TryGetProperty("name", out var nameEl)) name = nameEl.GetString();
                    return (TunCore.Xray, dns, gw, name);
                }
                // sing-box
                if (inbound.TryGetProperty("type", out var type)
                    && type.GetString() == "tun")
                {
                    string? addr = null, dnsAddress = null, iface = null;
                    if (inbound.TryGetProperty("address", out var addrEl) && addrEl.ValueKind == JsonValueKind.Array)
                        addr = addrEl.EnumerateArray().Select(e => e.GetString()).FirstOrDefault(s => s is not null);
                    if (inbound.TryGetProperty("dns_address", out var dnsEl) && dnsEl.ValueKind == JsonValueKind.String)
                        dnsAddress = dnsEl.GetString();
                    if (inbound.TryGetProperty("interface_name", out var ifEl)) iface = ifEl.GetString();
                    var dns = dnsAddress is not null
                        ? new List<string> { dnsAddress }
                        : new List<string>();
                    return (TunCore.SingBox, dns, addr, iface);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Config unreadable: ownership is unknown. Caller treats as Unknown, never guesses.
        }
        return (TunCore.Unknown, [], null, null);
    }

    /// <summary>Find the v2rayN config files for a given v2rayN directory. Returns existing paths only.</summary>
    public static IReadOnlyList<string> FindConfigPaths(string v2rayNDir)
    {
        var candidates = new[]
        {
            Path.Combine(v2rayNDir, "binConfigs", "config.json"),
            Path.Combine(v2rayNDir, "binConfigs", "configPre.json"),
        };
        return candidates.Where(File.Exists).ToList();
    }
}
