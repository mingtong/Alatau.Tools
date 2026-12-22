using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Alatau.Tools.DDNS.Cloudflare;
using Alatau.Tools.DDNS.Configuration;
using Alatau.Tools.DDNS.Networking;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alatau.Tools.DDNS.Services;

public sealed record SyncSummary(int Total, int Updated, int Created, int Unchanged, int Failed)
{
    public bool AllSucceeded => Failed == 0;
}

public interface IDdnsSyncCoordinator
{
    Task<SyncSummary> SyncAllAsync(bool dryRun, CancellationToken cancellationToken);
}

public sealed class DdnsSyncCoordinator(
    IOptionsMonitor<DdnsOptions> optionsMonitor,
    ILocalNetworkAddressResolver localResolver,
    IExternalIpResolver externalResolver,
    ICloudflareDnsClient cloudflareClient,
    ILogger<DdnsSyncCoordinator> logger) : IDdnsSyncCoordinator
{
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly ConcurrentDictionary<string, string> _zoneIdCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _recordIdCache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<SyncSummary> SyncAllAsync(bool dryRun, CancellationToken cancellationToken)
    {
        if (!await _syncLock.WaitAsync(0, cancellationToken))
        {
            logger.LogDebug("Skipping DDNS sync trigger because another sync pass is already running.");
            return new SyncSummary(0, 0, 0, 0, 0);
        }

        try
        {
            var options = optionsMonitor.CurrentValue;
            var enabledRecords = options.Records.Where(r => r.Enabled).ToList();

            int updated = 0, created = 0, unchanged = 0, failed = 0;

            foreach (var record in enabledRecords)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var outcome = await SyncRecordAsync(options, record, dryRun, cancellationToken);
                    switch (outcome)
                    {
                        case RecordOutcome.Updated: updated++; break;
                        case RecordOutcome.Created: created++; break;
                        case RecordOutcome.Unchanged: unchanged++; break;
                        default: failed++; break;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failed++;
                    logger.LogError(ex, "Failed to sync DNS record {Name} ({Type}).", record.Name, record.Type);
                }
            }

            logger.LogInformation(
                "DDNS sync finished{Mode}: total={Total}, updated={Updated}, created={Created}, unchanged={Unchanged}, failed={Failed}",
                dryRun ? " [DRY-RUN]" : string.Empty,
                enabledRecords.Count, updated, created, unchanged, failed);

            return new SyncSummary(enabledRecords.Count, updated, created, unchanged, failed);
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private enum RecordOutcome
    {
        Updated,
        Created,
        Unchanged,
        Failed
    }

    private async Task<RecordOutcome> SyncRecordAsync(
        DdnsOptions options,
        DnsRecordOptions record,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var recordType = record.Type.Trim().ToUpperInvariant();
        var recordName = record.Name.Trim();
        var addressFamily = recordType == "AAAA" ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork;

        var targetIp = await ResolveTargetIpAsync(options, record, addressFamily, cancellationToken);
        if (targetIp is null)
        {
            return RecordOutcome.Failed;
        }

        var targetIpString = targetIp.ToString();
        var zoneId = await ResolveZoneIdAsync(record, cancellationToken);
        var cacheKey = $"{zoneId}|{recordType}|{recordName}";

        CloudflareDnsRecord? existing = null;
        var candidateRecordId = !string.IsNullOrWhiteSpace(record.RecordId)
            ? record.RecordId.Trim()
            : _recordIdCache.GetValueOrDefault(cacheKey);

        if (!string.IsNullOrWhiteSpace(candidateRecordId))
        {
            existing = await cloudflareClient.GetDnsRecordAsync(zoneId, candidateRecordId, cancellationToken);
            if (existing is null && string.IsNullOrWhiteSpace(record.RecordId))
            {
                _recordIdCache.TryRemove(cacheKey, out _);
            }
        }

        existing ??= await cloudflareClient.FindDnsRecordAsync(zoneId, recordName, recordType, cancellationToken);

        var request = new CloudflareDnsRecordUpsertRequest
        {
            Type = recordType,
            Name = recordName,
            Content = targetIpString,
            Ttl = record.Ttl,
            Proxied = record.Proxied,
            Comment = string.IsNullOrWhiteSpace(record.Comment) ? null : record.Comment
        };

        if (existing is null)
        {
            if (!record.CreateIfMissing)
            {
                logger.LogWarning("DNS record {Name} ({Type}) was not found and CreateIfMissing is false.", recordName, recordType);
                return RecordOutcome.Failed;
            }

            if (dryRun)
            {
                logger.LogInformation("[DRY-RUN] WOULD CREATE {Name} ({Type}) -> {Ip} (TTL={Ttl}, Proxied={Proxied})",
                    recordName, recordType, targetIpString, record.Ttl, record.Proxied);
                return RecordOutcome.Created;
            }

            var createdRecord = await cloudflareClient.CreateDnsRecordAsync(zoneId, request, cancellationToken);
            _recordIdCache[cacheKey] = createdRecord.Id;
            logger.LogInformation("CREATED {Name} ({Type}) -> {Ip} (Id={Id}, TTL={Ttl}, Proxied={Proxied})",
                recordName, recordType, targetIpString, createdRecord.Id, record.Ttl, record.Proxied);
            return RecordOutcome.Created;
        }

        _recordIdCache[cacheKey] = existing.Id;

        if (IsEquivalent(existing, targetIp, record.Ttl, record.Proxied))
        {
            logger.LogInformation("UP-TO-DATE {Name} ({Type}) = {Ip} (TTL={Ttl}, Proxied={Proxied})",
                recordName, recordType, targetIpString, existing.Ttl, existing.Proxied);
            return RecordOutcome.Unchanged;
        }

        if (dryRun)
        {
            logger.LogInformation(
                "[DRY-RUN] WOULD UPDATE {Name} ({Type}): {OldIp} (TTL={OldTtl}, Proxied={OldProxied}) -> {NewIp} (TTL={NewTtl}, Proxied={NewProxied})",
                recordName, recordType, existing.Content, existing.Ttl, existing.Proxied,
                targetIpString, record.Ttl, record.Proxied);
            return RecordOutcome.Updated;
        }

        try
        {
            await cloudflareClient.UpdateDnsRecordAsync(zoneId, existing.Id, request, cancellationToken);
        }
        catch (CloudflareApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound && string.IsNullOrWhiteSpace(record.RecordId))
        {
            _recordIdCache.TryRemove(cacheKey, out _);
            var refetched = await cloudflareClient.FindDnsRecordAsync(zoneId, recordName, recordType, cancellationToken);
            if (refetched is null)
            {
                throw;
            }

            _recordIdCache[cacheKey] = refetched.Id;
            await cloudflareClient.UpdateDnsRecordAsync(zoneId, refetched.Id, request, cancellationToken);
        }

        logger.LogInformation(
            "UPDATED {Name} ({Type}): {OldIp} -> {NewIp} (TTL={Ttl}, Proxied={Proxied})",
            recordName, recordType, existing.Content, targetIpString, record.Ttl, record.Proxied);
        return RecordOutcome.Updated;
    }

    private async Task<IPAddress?> ResolveTargetIpAsync(
        DdnsOptions options,
        DnsRecordOptions record,
        AddressFamily addressFamily,
        CancellationToken cancellationToken)
    {
        var mac = !string.IsNullOrWhiteSpace(record.MacAddress) ? record.MacAddress : options.Network.MacAddress;
        var iface = !string.IsNullOrWhiteSpace(record.InterfaceName) ? record.InterfaceName : options.Network.InterfaceName;
        var source = record.EffectiveIpSource;

        if (source is IpSourceMode.LocalInterface or IpSourceMode.LocalThenExternal)
        {
            ResolvedAddress? local = addressFamily == AddressFamily.InterNetworkV6
                ? localResolver.ResolveIpv6(mac, iface, options.Network.PreferTemporaryIpv6, out var diagnostic)
                : localResolver.ResolveIpv4(mac, iface, out diagnostic);

            if (local is not null)
            {
                logger.LogInformation(
                    "Resolved local {Family} {Ip} for {Name} on '{Interface}' (MAC={Mac}, {Reason})",
                    addressFamily, local.Address, record.Name, local.Interface.Name,
                    local.Interface.MacAddress ?? "N/A", local.Reason);
                return local.Address;
            }

            logger.LogWarning("Could not resolve local {Family} address for {Name}: {Diagnostic}",
                addressFamily, record.Name, diagnostic);

            if (source == IpSourceMode.LocalInterface)
            {
                return null;
            }
        }

        var urls = addressFamily == AddressFamily.InterNetworkV6
            ? options.Network.ExternalIpv6Urls
            : options.Network.ExternalIpv4Urls;

        var external = await externalResolver.ResolveAsync(addressFamily, urls, cancellationToken);
        if (external is null)
        {
            logger.LogWarning("Could not resolve external {Family} address for {Name} from any configured URL.",
                addressFamily, record.Name);
        }

        return external;
    }

    private async Task<string> ResolveZoneIdAsync(DnsRecordOptions record, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(record.ZoneId))
        {
            return record.ZoneId.Trim();
        }

        var candidates = BuildZoneNameCandidates(record);
        foreach (var candidate in candidates)
        {
            if (_zoneIdCache.TryGetValue(candidate, out var cachedId))
            {
                return cachedId;
            }

            try
            {
                var zoneId = await cloudflareClient.ResolveZoneIdAsync(candidate, cancellationToken);
                _zoneIdCache[candidate] = zoneId;
                return zoneId;
            }
            catch (CloudflareApiException) when (string.IsNullOrWhiteSpace(record.ZoneName) && candidate != candidates[^1])
            {
                // Try parent domain label when deriving zone from record FQDN.
            }
        }

        throw new CloudflareApiException(
            $"Unable to determine Cloudflare Zone ID for record '{record.Name}'. Specify ZoneId or ZoneName explicitly.");
    }

    private static List<string> BuildZoneNameCandidates(DnsRecordOptions record)
    {
        if (!string.IsNullOrWhiteSpace(record.ZoneName))
        {
            return [record.ZoneName.Trim().TrimEnd('.')];
        }

        var parts = record.Name.Trim().TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        var candidates = new List<string>();
        for (var i = 0; i <= parts.Length - 2; i++)
        {
            candidates.Add(string.Join('.', parts[i..]));
        }

        return candidates.Count > 0 ? candidates : [record.Name.Trim()];
    }

    private static bool IsEquivalent(CloudflareDnsRecord existing, IPAddress targetIp, int targetTtl, bool targetProxied)
    {
        var sameIp = IPAddress.TryParse(existing.Content, out var existingIp)
            ? existingIp.Equals(targetIp)
            : string.Equals(existing.Content, targetIp.ToString(), StringComparison.OrdinalIgnoreCase);

        var effectiveTargetTtl = targetProxied ? 1 : targetTtl;
        var effectiveExistingTtl = existing.Proxied ? 1 : existing.Ttl;

        return sameIp && existing.Proxied == targetProxied && effectiveExistingTtl == effectiveTargetTtl;
    }
}
