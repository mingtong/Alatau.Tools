using System.Text.Json.Serialization;

namespace Alatau.Tools.DDNS.Configuration;

public sealed class DdnsOptions
{
    public const string SectionName = "Ddns";

    public CloudflareOptions Cloudflare { get; set; } = new();
    public NetworkOptions Network { get; set; } = new();
    public ScheduleOptions Schedule { get; set; } = new();
    public List<DnsRecordOptions> Records { get; set; } = [];
}

public sealed class CloudflareOptions
{
    public string ApiToken { get; set; } = string.Empty;
    public string ApiBaseUrl { get; set; } = "https://api.cloudflare.com/client/v4/";
}

public sealed class NetworkOptions
{
    public string? MacAddress { get; set; }
    public string? InterfaceName { get; set; }
    public bool PreferTemporaryIpv6 { get; set; } = false;
    public List<string> ExternalIpv4Urls { get; set; } =
    [
        "https://api4.ipify.org",
        "https://ipv4.icanhazip.com"
    ];
    public List<string> ExternalIpv6Urls { get; set; } =
    [
        "https://api6.ipify.org",
        "https://ipv6.icanhazip.com"
    ];
}

public sealed class ScheduleOptions
{
    public int PollingIntervalMinutes { get; set; } = 5;
    public bool EnableNetworkChangeTrigger { get; set; } = true;
    public int NetworkChangeDebounceSeconds { get; set; } = 5;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IpSourceMode
{
    LocalInterface,
    ExternalApi,
    LocalThenExternal
}

public sealed class DnsRecordOptions
{
    public bool Enabled { get; set; } = true;
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = "AAAA";
    public string? ZoneName { get; set; }
    public string? ZoneId { get; set; }
    public string? RecordId { get; set; }
    public bool Proxied { get; set; } = false;
    public int Ttl { get; set; } = 300;
    public string Comment { get; set; } = "Updated by Alatau.Tools.DDNS";
    public IpSourceMode? IpSource { get; set; }
    public string? MacAddress { get; set; }
    public string? InterfaceName { get; set; }
    public bool CreateIfMissing { get; set; } = true;

    public IpSourceMode EffectiveIpSource =>
        IpSource ?? (string.Equals(Type, "AAAA", StringComparison.OrdinalIgnoreCase)
            ? IpSourceMode.LocalInterface
            : IpSourceMode.ExternalApi);
}
