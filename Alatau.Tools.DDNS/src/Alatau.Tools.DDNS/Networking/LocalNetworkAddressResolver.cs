using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Alatau.Tools.DDNS.Networking;

public sealed record UnicastAddressSnapshot(
    IPAddress Address,
    SuffixOrigin? SuffixOrigin,
    PrefixOrigin? PrefixOrigin,
    long? PreferredLifetimeSeconds,
    long? ValidLifetimeSeconds)
{
    public bool IsTemporary => SuffixOrigin == System.Net.NetworkInformation.SuffixOrigin.Random;
    public bool IsDeprecated => PreferredLifetimeSeconds is 0;
}

public sealed record NetworkInterfaceSnapshot(
    string Name,
    string Description,
    NetworkInterfaceType InterfaceType,
    OperationalStatus OperationalStatus,
    string? MacAddress,
    string? NormalizedMac,
    bool IsVirtual,
    IReadOnlyList<UnicastAddressSnapshot> Addresses);

public sealed record ResolvedAddress(
    IPAddress Address,
    NetworkInterfaceSnapshot Interface,
    UnicastAddressSnapshot AddressInfo,
    string Reason);

public interface INetworkInterfaceProvider
{
    IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces();
}

public sealed class SystemNetworkInterfaceProvider : INetworkInterfaceProvider
{
    public IReadOnlyList<NetworkInterfaceSnapshot> GetInterfaces()
    {
        var snapshots = new List<NetworkInterfaceSnapshot>();

        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            var physicalAddress = SafeGetPhysicalAddress(nic);
            var isValidMac = MacAddressHelper.IsValidUnicastMac(physicalAddress);
            var formattedMac = isValidMac ? MacAddressHelper.Format(physicalAddress) : null;
            var normalizedMac = formattedMac is not null ? MacAddressHelper.Normalize(formattedMac) : null;
            var isVirtual = IpAddressClassifier.IsVirtualAdapter(nic.Name, nic.Description, nic.NetworkInterfaceType);

            var addresses = new List<UnicastAddressSnapshot>();
            try
            {
                var ipProps = nic.GetIPProperties();
                foreach (var uni in ipProps.UnicastAddresses)
                {
                    addresses.Add(OperatingSystem.IsWindows()
                        ? CreateWindowsSnapshot(uni)
                        : new UnicastAddressSnapshot(
                            uni.Address,
                            SuffixOrigin: null,
                            PrefixOrigin: null,
                            PreferredLifetimeSeconds: null,
                            ValidLifetimeSeconds: null));
                }
            }
            catch (NetworkInformationException)
            {
                // Ignore interfaces whose IP properties cannot be queried.
            }
            catch (PlatformNotSupportedException)
            {
                // Ignore unsupported interface property queries.
            }

            snapshots.Add(new NetworkInterfaceSnapshot(
                nic.Name,
                nic.Description,
                nic.NetworkInterfaceType,
                nic.OperationalStatus,
                formattedMac,
                normalizedMac,
                isVirtual,
                addresses));
        }

        return snapshots;
    }

    private static PhysicalAddress? SafeGetPhysicalAddress(NetworkInterface nic)
    {
        try
        {
            return nic.GetPhysicalAddress();
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static UnicastAddressSnapshot CreateWindowsSnapshot(UnicastIPAddressInformation uni)
    {
        SuffixOrigin? suffixOrigin = null;
        PrefixOrigin? prefixOrigin = null;
        long? preferredLifetime = null;
        long? validLifetime = null;

        try { suffixOrigin = uni.SuffixOrigin; } catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException) { }
        try { prefixOrigin = uni.PrefixOrigin; } catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException) { }
        try { preferredLifetime = uni.AddressPreferredLifetime; } catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException) { }
        try { validLifetime = uni.AddressValidLifetime; } catch (Exception ex) when (ex is PlatformNotSupportedException or NetworkInformationException) { }

        return new UnicastAddressSnapshot(uni.Address, suffixOrigin, prefixOrigin, preferredLifetime, validLifetime);
    }
}

public interface ILocalNetworkAddressResolver
{
    IReadOnlyList<NetworkInterfaceSnapshot> ListInterfaces();
    ResolvedAddress? ResolveIpv6(string? macAddress, string? interfaceName, bool preferTemporary, out string? diagnostic);
    ResolvedAddress? ResolveIpv4(string? macAddress, string? interfaceName, out string? diagnostic);
}

public sealed class LocalNetworkAddressResolver(INetworkInterfaceProvider provider) : ILocalNetworkAddressResolver
{
    public IReadOnlyList<NetworkInterfaceSnapshot> ListInterfaces() => provider.GetInterfaces();

    public ResolvedAddress? ResolveIpv6(
        string? macAddress,
        string? interfaceName,
        bool preferTemporary,
        out string? diagnostic)
    {
        var interfaces = provider.GetInterfaces();
        return SelectIpv6(interfaces, macAddress, interfaceName, preferTemporary, out diagnostic);
    }

    public ResolvedAddress? ResolveIpv4(
        string? macAddress,
        string? interfaceName,
        out string? diagnostic)
    {
        var interfaces = provider.GetInterfaces();
        return SelectIpv4(interfaces, macAddress, interfaceName, out diagnostic);
    }

    public static ResolvedAddress? SelectIpv6(
        IReadOnlyList<NetworkInterfaceSnapshot> interfaces,
        string? macAddress,
        string? interfaceName,
        bool preferTemporary,
        out string? diagnostic)
    {
        var filtered = FilterInterfaces(interfaces, macAddress, interfaceName, out var mode, out diagnostic);
        if (filtered.Count == 0)
        {
            return null;
        }

        var isAutoMode = string.IsNullOrWhiteSpace(macAddress) && string.IsNullOrWhiteSpace(interfaceName);

        // In auto mode, prefer physical Up adapters first; fall back to non-loopback Up adapters only if needed.
        var upFiltered = filtered.Where(n => n.OperationalStatus == OperationalStatus.Up).ToList();
        if (upFiltered.Count == 0)
        {
            diagnostic = $"Matching interface(s) for {mode} are not Up.";
            return null;
        }

        if (isAutoMode)
        {
            var physical = upFiltered.Where(n => !n.IsVirtual).ToList();
            var physicalBest = PickBestIpv6(physical, preferTemporary);
            if (physicalBest is not null)
            {
                diagnostic = null;
                return physicalBest with { Reason = $"auto-selected physical interface ({physicalBest.Interface.Name})" };
            }

            var nonLoopback = upFiltered.Where(n => n.InterfaceType != NetworkInterfaceType.Loopback).ToList();
            var fallbackBest = PickBestIpv6(nonLoopback, preferTemporary);
            if (fallbackBest is not null)
            {
                diagnostic = null;
                return fallbackBest with { Reason = $"auto-selected fallback interface ({fallbackBest.Interface.Name})" };
            }
        }
        else
        {
            var best = PickBestIpv6(upFiltered, preferTemporary);
            if (best is not null)
            {
                diagnostic = null;
                return best with { Reason = $"matched by {mode} ({best.Interface.Name})" };
            }
        }

        diagnostic = $"No Global Unicast IPv6 address found on {mode}.";
        return null;
    }

    public static ResolvedAddress? SelectIpv4(
        IReadOnlyList<NetworkInterfaceSnapshot> interfaces,
        string? macAddress,
        string? interfaceName,
        out string? diagnostic)
    {
        var filtered = FilterInterfaces(interfaces, macAddress, interfaceName, out var mode, out diagnostic);
        if (filtered.Count == 0)
        {
            return null;
        }

        var upFiltered = filtered.Where(n => n.OperationalStatus == OperationalStatus.Up).ToList();
        if (upFiltered.Count == 0)
        {
            diagnostic = $"Matching interface(s) for {mode} are not Up.";
            return null;
        }

        var candidates = upFiltered
            .SelectMany(nic => nic.Addresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && IpAddressClassifier.IsPublicIpv4(a.Address))
                .Select(a => new ResolvedAddress(a.Address, nic, a, $"matched by {mode} ({nic.Name})")))
            .OrderBy(c => c.Interface.IsVirtual ? 1 : 0)
            .ThenBy(c => GetInterfaceTypeRank(c.Interface.InterfaceType))
            .ThenBy(c => c.Address.ToString(), StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            diagnostic = $"No public IPv4 address found on {mode} (host may be behind NAT/CGNAT; consider IpSource='ExternalApi').";
            return null;
        }

        diagnostic = null;
        return candidates[0];
    }

    private static List<NetworkInterfaceSnapshot> FilterInterfaces(
        IReadOnlyList<NetworkInterfaceSnapshot> interfaces,
        string? macAddress,
        string? interfaceName,
        out string mode,
        out string? diagnostic)
    {
        diagnostic = null;

        if (!string.IsNullOrWhiteSpace(macAddress))
        {
            if (!MacAddressHelper.TryNormalize(macAddress, out var targetMac))
            {
                mode = $"MAC '{macAddress}'";
                diagnostic = $"Invalid MAC address format: '{macAddress}'.";
                return [];
            }

            mode = $"MAC '{MacAddressHelper.FormatNormalized(targetMac)}'";
            var matched = interfaces
                .Where(n => string.Equals(n.NormalizedMac, targetMac, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matched.Count == 0)
            {
                diagnostic = $"No local network interface matched {mode}. Run with --list-interfaces to inspect available NICs.";
            }

            return matched;
        }

        if (!string.IsNullOrWhiteSpace(interfaceName))
        {
            mode = $"interface name '{interfaceName}'";
            var exact = interfaces
                .Where(n => string.Equals(n.Name, interfaceName.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (exact.Count > 0)
            {
                return exact;
            }

            var byDescription = interfaces
                .Where(n => n.Description.Contains(interfaceName.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (byDescription.Count == 0)
            {
                diagnostic = $"No local network interface matched {mode}. Run with --list-interfaces to inspect available NICs.";
            }

            return byDescription;
        }

        mode = "auto-selection";
        return interfaces.ToList();
    }

    private static ResolvedAddress? PickBestIpv6(
        IReadOnlyList<NetworkInterfaceSnapshot> interfaces,
        bool preferTemporary)
    {
        return interfaces
            .SelectMany(nic => nic.Addresses
                .Where(a => IpAddressClassifier.ClassifyIpv6(a.Address) == Ipv6AddressScope.GlobalUnicast)
                .Select(a => (nic, a)))
            .OrderBy(x => x.a.IsDeprecated ? 1 : 0)
            .ThenBy(x => GetTemporaryRank(x.a, preferTemporary))
            .ThenBy(x => GetSuffixStabilityRank(x.a))
            .ThenBy(x => GetInterfaceTypeRank(x.nic.InterfaceType))
            .ThenByDescending(x => x.a.PreferredLifetimeSeconds ?? -1)
            .ThenBy(x => x.a.Address.ToString(), StringComparer.Ordinal)
            .Select(x => new ResolvedAddress(x.a.Address, x.nic, x.a, string.Empty))
            .FirstOrDefault();
    }

    private static int GetTemporaryRank(UnicastAddressSnapshot info, bool preferTemporary)
    {
        if (preferTemporary)
        {
            return info.IsTemporary ? 0 : 1;
        }

        return info.IsTemporary ? 1 : 0;
    }

    private static int GetSuffixStabilityRank(UnicastAddressSnapshot info)
    {
        if (info.SuffixOrigin is not null)
        {
            return info.SuffixOrigin.Value switch
            {
                SuffixOrigin.LinkLayerAddress => 0,
                SuffixOrigin.Manual => 1,
                SuffixOrigin.OriginDhcp => 2,
                SuffixOrigin.WellKnown => 3,
                SuffixOrigin.Random => 5,
                _ => 4
            };
        }

        // Cross-platform fallback when SuffixOrigin is unavailable (e.g., Linux/macOS): prefer EUI-64 MAC-derived IIDs.
        return IpAddressClassifier.IsEui64InterfaceIdentifier(info.Address) ? 0 : 3;
    }

    private static int GetInterfaceTypeRank(NetworkInterfaceType type) => type switch
    {
        NetworkInterfaceType.Ethernet or
        NetworkInterfaceType.GigabitEthernet or
        NetworkInterfaceType.FastEthernetT or
        NetworkInterfaceType.FastEthernetFx or
        NetworkInterfaceType.Ethernet3Megabit => 0,
        NetworkInterfaceType.Wireless80211 => 1,
        _ => 2
    };
}
