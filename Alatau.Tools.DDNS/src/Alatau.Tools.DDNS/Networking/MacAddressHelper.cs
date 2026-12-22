using System.Net.NetworkInformation;

namespace Alatau.Tools.DDNS.Networking;

public static class MacAddressHelper
{
    public static bool TryNormalize(string? mac, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(mac))
        {
            return false;
        }

        Span<char> buffer = stackalloc char[12];
        var index = 0;

        foreach (var ch in mac)
        {
            if (ch is ':' or '-' or '.' or ' ' or '\t')
            {
                continue;
            }

            if (!Uri.IsHexDigit(ch) || index >= 12)
            {
                return false;
            }

            buffer[index++] = char.ToUpperInvariant(ch);
        }

        if (index != 12)
        {
            return false;
        }

        normalized = new string(buffer);
        return true;
    }

    public static string Normalize(string mac)
    {
        if (!TryNormalize(mac, out var normalized))
        {
            throw new FormatException($"Invalid MAC address format: '{mac}'.");
        }

        return normalized;
    }

    public static string FormatNormalized(string normalized12Hex)
    {
        if (!TryNormalize(normalized12Hex, out var norm))
        {
            throw new FormatException($"Invalid MAC address format: '{normalized12Hex}'.");
        }

        return string.Create(17, norm, static (span, src) =>
        {
            for (var i = 0; i < 6; i++)
            {
                if (i > 0)
                {
                    span[i * 3 - 1] = ':';
                }

                span[i * 3] = src[i * 2];
                span[i * 3 + 1] = src[i * 2 + 1];
            }
        });
    }

    public static string? Format(PhysicalAddress? address)
    {
        if (address is null)
        {
            return null;
        }

        var bytes = address.GetAddressBytes();
        if (bytes.Length != 6)
        {
            return null;
        }

        return string.Join(':', bytes.Select(static b => b.ToString("X2")));
    }

    public static bool IsValidUnicastMac(PhysicalAddress? address)
    {
        if (address is null)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        if (bytes.Length != 6)
        {
            return false;
        }

        var allZero = true;
        var allFf = true;
        foreach (var b in bytes)
        {
            if (b != 0x00) allZero = false;
            if (b != 0xFF) allFf = false;
        }

        return !allZero && !allFf;
    }
}
