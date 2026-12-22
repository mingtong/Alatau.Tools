using Alatau.Tools.DDNS.Networking;
using Microsoft.Extensions.Options;

namespace Alatau.Tools.DDNS.Configuration;

public sealed class DdnsOptionsValidator : IValidateOptions<DdnsOptions>
{
    private static readonly string[] PlaceholderTokens =
    [
        "YOUR_CLOUDFLARE_API_TOKEN",
        "REPLACE_WITH_API_TOKEN",
        "CHANGEME",
        "<API_TOKEN>"
    ];

    public ValidateOptionsResult Validate(string? name, DdnsOptions options)
    {
        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Cloudflare.ApiToken))
        {
            failures.Add("Ddns:Cloudflare:ApiToken is required. Set it in appsettings.Local.json or environment variable Ddns__Cloudflare__ApiToken.");
        }
        else if (PlaceholderTokens.Any(p => string.Equals(options.Cloudflare.ApiToken.Trim(), p, StringComparison.OrdinalIgnoreCase)))
        {
            failures.Add("Ddns:Cloudflare:ApiToken still contains a placeholder value. Replace it with your Cloudflare API Token.");
        }

        if (!Uri.TryCreate(options.Cloudflare.ApiBaseUrl, UriKind.Absolute, out var apiUri) ||
            (apiUri.Scheme != Uri.UriSchemeHttps && apiUri.Scheme != Uri.UriSchemeHttp))
        {
            failures.Add($"Ddns:Cloudflare:ApiBaseUrl ('{options.Cloudflare.ApiBaseUrl}') must be a valid HTTP/HTTPS absolute URL.");
        }

        if (options.Schedule.PollingIntervalMinutes is < 1 or > 1440)
        {
            failures.Add("Ddns:Schedule:PollingIntervalMinutes must be between 1 and 1440.");
        }

        if (options.Schedule.NetworkChangeDebounceSeconds is < 1 or > 300)
        {
            failures.Add("Ddns:Schedule:NetworkChangeDebounceSeconds must be between 1 and 300.");
        }

        if (!string.IsNullOrWhiteSpace(options.Network.MacAddress) &&
            !MacAddressHelper.TryNormalize(options.Network.MacAddress, out _))
        {
            failures.Add($"Ddns:Network:MacAddress ('{options.Network.MacAddress}') is not a valid MAC address.");
        }

        ValidateUrls(options.Network.ExternalIpv4Urls, "Ddns:Network:ExternalIpv4Urls", failures);
        ValidateUrls(options.Network.ExternalIpv6Urls, "Ddns:Network:ExternalIpv6Urls", failures);

        var enabledRecords = options.Records.Where(r => r.Enabled).ToList();
        if (enabledRecords.Count == 0)
        {
            failures.Add("At least one enabled record is required in Ddns:Records.");
        }

        for (var i = 0; i < options.Records.Count; i++)
        {
            var record = options.Records[i];
            if (!record.Enabled)
            {
                continue;
            }

            var prefix = $"Ddns:Records[{i}]";

            if (string.IsNullOrWhiteSpace(record.Name))
            {
                failures.Add($"{prefix}:Name is required.");
            }

            if (!string.Equals(record.Type, "A", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(record.Type, "AAAA", StringComparison.OrdinalIgnoreCase))
            {
                failures.Add($"{prefix}:Type ('{record.Type}') must be 'A' or 'AAAA'.");
            }

            if (record.Ttl != 1 && record.Ttl is < 60 or > 86400)
            {
                failures.Add($"{prefix}:Ttl ({record.Ttl}) must be 1 (auto) or between 60 and 86400.");
            }

            if (!string.IsNullOrWhiteSpace(record.MacAddress) &&
                !MacAddressHelper.TryNormalize(record.MacAddress, out _))
            {
                failures.Add($"{prefix}:MacAddress ('{record.MacAddress}') is not a valid MAC address.");
            }
        }

        return failures.Count > 0
            ? ValidateOptionsResult.Fail(failures)
            : ValidateOptionsResult.Success;
    }

    private static void ValidateUrls(IEnumerable<string> urls, string configKey, List<string> failures)
    {
        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                failures.Add($"{configKey} contains an invalid URL: '{url}'.");
            }
        }
    }
}
