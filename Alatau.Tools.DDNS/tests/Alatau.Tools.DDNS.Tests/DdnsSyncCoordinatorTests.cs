using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Alatau.Tools.DDNS.Cloudflare;
using Alatau.Tools.DDNS.Configuration;
using Alatau.Tools.DDNS.Networking;
using Alatau.Tools.DDNS.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Alatau.Tools.DDNS.Tests;

public class DdnsSyncCoordinatorTests
{
    private sealed class StaticOptionsMonitor(DdnsOptions options) : IOptionsMonitor<DdnsOptions>
    {
        public DdnsOptions CurrentValue => options;
        public DdnsOptions Get(string? name) => options;
        public IDisposable? OnChange(Action<DdnsOptions, string?> listener) => null;
    }

    private sealed class FakeLocalResolver(IPAddress? ipv6) : ILocalNetworkAddressResolver
    {
        public IReadOnlyList<NetworkInterfaceSnapshot> ListInterfaces() => [];

        public ResolvedAddress? ResolveIpv6(string? macAddress, string? interfaceName, bool preferTemporary, out string? diagnostic)
        {
            if (ipv6 is null)
            {
                diagnostic = "No IPv6";
                return null;
            }

            diagnostic = null;
            var nic = new NetworkInterfaceSnapshot("Ethernet", "Ethernet", NetworkInterfaceType.Ethernet,
                OperationalStatus.Up, "10:20:30:40:50:60", "102030405060", false, []);
            var info = new UnicastAddressSnapshot(ipv6, SuffixOrigin.LinkLayerAddress, PrefixOrigin.RouterAdvertisement, 3600, 7200);
            return new ResolvedAddress(ipv6, nic, info, "test");
        }

        public ResolvedAddress? ResolveIpv4(string? macAddress, string? interfaceName, out string? diagnostic)
        {
            diagnostic = "No IPv4";
            return null;
        }
    }

    private sealed class FakeExternalResolver : IExternalIpResolver
    {
        public Task<IPAddress?> ResolveAsync(AddressFamily addressFamily, IReadOnlyList<string> urls, CancellationToken cancellationToken)
            => Task.FromResult<IPAddress?>(null);
    }

    private sealed class FakeCloudflareClient : ICloudflareDnsClient
    {
        public CloudflareDnsRecord? ExistingRecord { get; set; }
        public int UpdateCalls { get; private set; }
        public int CreateCalls { get; private set; }
        public CloudflareDnsRecordUpsertRequest? LastRequest { get; private set; }

        public Task<string> ResolveZoneIdAsync(string zoneName, CancellationToken cancellationToken)
            => Task.FromResult("zone-1");

        public Task<CloudflareDnsRecord?> FindDnsRecordAsync(string zoneId, string recordName, string recordType, CancellationToken cancellationToken)
            => Task.FromResult(ExistingRecord);

        public Task<CloudflareDnsRecord?> GetDnsRecordAsync(string zoneId, string recordId, CancellationToken cancellationToken)
            => Task.FromResult(ExistingRecord);

        public Task<CloudflareDnsRecord> UpdateDnsRecordAsync(string zoneId, string recordId, CloudflareDnsRecordUpsertRequest request, CancellationToken cancellationToken)
        {
            UpdateCalls++;
            LastRequest = request;
            return Task.FromResult(new CloudflareDnsRecord
            {
                Id = recordId,
                Name = request.Name,
                Type = request.Type,
                Content = request.Content,
                Proxied = request.Proxied,
                Ttl = request.Ttl
            });
        }

        public Task<CloudflareDnsRecord> CreateDnsRecordAsync(string zoneId, CloudflareDnsRecordUpsertRequest request, CancellationToken cancellationToken)
        {
            CreateCalls++;
            LastRequest = request;
            return Task.FromResult(new CloudflareDnsRecord
            {
                Id = "created-1",
                Name = request.Name,
                Type = request.Type,
                Content = request.Content,
                Proxied = request.Proxied,
                Ttl = request.Ttl
            });
        }
    }

    private static DdnsOptions CreateOptions(bool createIfMissing = true) => new()
    {
        Cloudflare = new CloudflareOptions { ApiToken = "real-looking-token-12345" },
        Records =
        [
            new DnsRecordOptions
            {
                Enabled = true,
                Name = "home.example.com",
                Type = "AAAA",
                ZoneName = "example.com",
                Ttl = 300,
                Proxied = false,
                CreateIfMissing = createIfMissing
            }
        ]
    };

    [Fact]
    public async Task SyncAllAsync_SkipsUpdateWhenRemoteMatches()
    {
        var ip = IPAddress.Parse("2408:8256:1::1");
        var cf = new FakeCloudflareClient
        {
            ExistingRecord = new CloudflareDnsRecord
            {
                Id = "rec-1",
                Name = "home.example.com",
                Type = "AAAA",
                Content = "2408:8256:1:0:0:0:0:1", // expanded representation of same IPv6
                Ttl = 300,
                Proxied = false
            }
        };

        var coordinator = new DdnsSyncCoordinator(
            new StaticOptionsMonitor(CreateOptions()),
            new FakeLocalResolver(ip),
            new FakeExternalResolver(),
            cf,
            NullLogger<DdnsSyncCoordinator>.Instance);

        var summary = await coordinator.SyncAllAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(1, summary.Unchanged);
        Assert.Equal(0, cf.UpdateCalls);
        Assert.Equal(0, cf.CreateCalls);
    }

    [Fact]
    public async Task SyncAllAsync_UpdatesWhenIpChanged()
    {
        var ip = IPAddress.Parse("2408:8256:1::2");
        var cf = new FakeCloudflareClient
        {
            ExistingRecord = new CloudflareDnsRecord
            {
                Id = "rec-1",
                Name = "home.example.com",
                Type = "AAAA",
                Content = "2408:8256:1::1",
                Ttl = 300,
                Proxied = false
            }
        };

        var coordinator = new DdnsSyncCoordinator(
            new StaticOptionsMonitor(CreateOptions()),
            new FakeLocalResolver(ip),
            new FakeExternalResolver(),
            cf,
            NullLogger<DdnsSyncCoordinator>.Instance);

        var summary = await coordinator.SyncAllAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(1, summary.Updated);
        Assert.Equal(1, cf.UpdateCalls);
        Assert.Equal("2408:8256:1::2", cf.LastRequest?.Content);
    }

    [Fact]
    public async Task SyncAllAsync_CreatesRecordWhenMissingAndAllowed()
    {
        var ip = IPAddress.Parse("2408:8256:1::3");
        var cf = new FakeCloudflareClient { ExistingRecord = null };

        var coordinator = new DdnsSyncCoordinator(
            new StaticOptionsMonitor(CreateOptions(createIfMissing: true)),
            new FakeLocalResolver(ip),
            new FakeExternalResolver(),
            cf,
            NullLogger<DdnsSyncCoordinator>.Instance);

        var summary = await coordinator.SyncAllAsync(dryRun: false, CancellationToken.None);

        Assert.Equal(1, summary.Created);
        Assert.Equal(1, cf.CreateCalls);
    }

    [Fact]
    public async Task SyncAllAsync_DryRun_DoesNotCallUpdateOrCreate()
    {
        var ip = IPAddress.Parse("2408:8256:1::9");
        var cf = new FakeCloudflareClient
        {
            ExistingRecord = new CloudflareDnsRecord
            {
                Id = "rec-1",
                Name = "home.example.com",
                Type = "AAAA",
                Content = "2408:8256:1::1",
                Ttl = 300,
                Proxied = false
            }
        };

        var coordinator = new DdnsSyncCoordinator(
            new StaticOptionsMonitor(CreateOptions()),
            new FakeLocalResolver(ip),
            new FakeExternalResolver(),
            cf,
            NullLogger<DdnsSyncCoordinator>.Instance);

        var summary = await coordinator.SyncAllAsync(dryRun: true, CancellationToken.None);

        Assert.Equal(1, summary.Updated);
        Assert.Equal(0, cf.UpdateCalls);
        Assert.Equal(0, cf.CreateCalls);
    }
}
