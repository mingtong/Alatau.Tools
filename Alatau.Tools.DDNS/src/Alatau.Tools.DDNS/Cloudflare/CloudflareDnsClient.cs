using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Alatau.Tools.DDNS.Cloudflare;

public sealed class CloudflareApiException(string message, HttpStatusCode? statusCode = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

public interface ICloudflareDnsClient
{
    Task<string> ResolveZoneIdAsync(string zoneName, CancellationToken cancellationToken);
    Task<CloudflareDnsRecord?> FindDnsRecordAsync(string zoneId, string recordName, string recordType, CancellationToken cancellationToken);
    Task<CloudflareDnsRecord?> GetDnsRecordAsync(string zoneId, string recordId, CancellationToken cancellationToken);
    Task<CloudflareDnsRecord> UpdateDnsRecordAsync(string zoneId, string recordId, CloudflareDnsRecordUpsertRequest request, CancellationToken cancellationToken);
    Task<CloudflareDnsRecord> CreateDnsRecordAsync(string zoneId, CloudflareDnsRecordUpsertRequest request, CancellationToken cancellationToken);
}

public sealed class CloudflareDnsClient(HttpClient httpClient) : ICloudflareDnsClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<string> ResolveZoneIdAsync(string zoneName, CancellationToken cancellationToken)
    {
        var path = $"zones?name={Uri.EscapeDataString(zoneName)}";
        using var response = await httpClient.GetAsync(path, cancellationToken);
        var zones = await ReadResultAsync<List<CloudflareZone>>(response, path, cancellationToken);

        var zone = zones?.FirstOrDefault(z => string.Equals(z.Name, zoneName, StringComparison.OrdinalIgnoreCase));
        if (zone is null || string.IsNullOrWhiteSpace(zone.Id))
        {
            throw new CloudflareApiException($"Cloudflare zone '{zoneName}' was not found or is not accessible with this API token.");
        }

        return zone.Id;
    }

    public async Task<CloudflareDnsRecord?> FindDnsRecordAsync(
        string zoneId,
        string recordName,
        string recordType,
        CancellationToken cancellationToken)
    {
        var path = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records?type={Uri.EscapeDataString(recordType)}&name={Uri.EscapeDataString(recordName)}";
        using var response = await httpClient.GetAsync(path, cancellationToken);
        var records = await ReadResultAsync<List<CloudflareDnsRecord>>(response, path, cancellationToken);

        return records?.FirstOrDefault(r =>
            string.Equals(r.Name, recordName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Type, recordType, StringComparison.OrdinalIgnoreCase));
    }

    public async Task<CloudflareDnsRecord?> GetDnsRecordAsync(
        string zoneId,
        string recordId,
        CancellationToken cancellationToken)
    {
        var path = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}";
        using var response = await httpClient.GetAsync(path, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        return await ReadResultAsync<CloudflareDnsRecord>(response, path, cancellationToken);
    }

    public async Task<CloudflareDnsRecord> UpdateDnsRecordAsync(
        string zoneId,
        string recordId,
        CloudflareDnsRecordUpsertRequest request,
        CancellationToken cancellationToken)
    {
        var path = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records/{Uri.EscapeDataString(recordId)}";
        using var content = JsonContent.Create(request, options: JsonOptions);
        using var response = await httpClient.PatchAsync(path, content, cancellationToken);
        var result = await ReadResultAsync<CloudflareDnsRecord>(response, path, cancellationToken);

        return result ?? throw new CloudflareApiException($"Cloudflare returned an empty result for PATCH {path}.", response.StatusCode);
    }

    public async Task<CloudflareDnsRecord> CreateDnsRecordAsync(
        string zoneId,
        CloudflareDnsRecordUpsertRequest request,
        CancellationToken cancellationToken)
    {
        var path = $"zones/{Uri.EscapeDataString(zoneId)}/dns_records";
        using var content = JsonContent.Create(request, options: JsonOptions);
        using var response = await httpClient.PostAsync(path, content, cancellationToken);
        var result = await ReadResultAsync<CloudflareDnsRecord>(response, path, cancellationToken);

        return result ?? throw new CloudflareApiException($"Cloudflare returned an empty result for POST {path}.", response.StatusCode);
    }

    private static async Task<T?> ReadResultAsync<T>(
        HttpResponseMessage response,
        string path,
        CancellationToken cancellationToken)
    {
        CloudflareResponse<T>? envelope = null;
        string? rawBody = null;

        try
        {
            rawBody = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(rawBody))
            {
                envelope = JsonSerializer.Deserialize<CloudflareResponse<T>>(rawBody, JsonOptions);
            }
        }
        catch (JsonException ex)
        {
            if (!response.IsSuccessStatusCode)
            {
                throw new CloudflareApiException(
                    $"Cloudflare API request '{path}' failed with HTTP {(int)response.StatusCode} ({response.StatusCode}). Body: {rawBody}",
                    response.StatusCode,
                    ex);
            }

            throw new CloudflareApiException(
                $"Failed to parse Cloudflare API response from '{path}'.",
                response.StatusCode,
                ex);
        }

        if (!response.IsSuccessStatusCode || envelope is null || !envelope.Success)
        {
            var errorDetails = envelope?.Errors is { Count: > 0 }
                ? string.Join("; ", envelope.Errors.Select(e => $"[{e.Code}] {e.Message}"))
                : (!string.IsNullOrWhiteSpace(rawBody) ? rawBody : response.ReasonPhrase ?? "Unknown error");

            throw new CloudflareApiException(
                $"Cloudflare API request '{path}' failed (HTTP {(int)response.StatusCode}): {errorDetails}",
                response.StatusCode);
        }

        return envelope.Result;
    }
}
