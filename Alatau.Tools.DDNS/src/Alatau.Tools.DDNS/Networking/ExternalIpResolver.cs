using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace Alatau.Tools.DDNS.Networking;

public interface IExternalIpResolver
{
    Task<IPAddress?> ResolveAsync(
        AddressFamily addressFamily,
        IReadOnlyList<string> urls,
        CancellationToken cancellationToken);
}

public sealed class ExternalIpResolver(
    IHttpClientFactory httpClientFactory,
    ILogger<ExternalIpResolver> logger) : IExternalIpResolver
{
    public const string HttpClientName = "ExternalIp";

    public async Task<IPAddress?> ResolveAsync(
        AddressFamily addressFamily,
        IReadOnlyList<string> urls,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(HttpClientName);

        foreach (var url in urls)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            try
            {
                var raw = (await client.GetStringAsync(url, cancellationToken)).Trim();
                if (!IPAddress.TryParse(raw, out var ip))
                {
                    logger.LogWarning("External IP endpoint {Url} returned non-IP payload: '{Payload}'", url, raw);
                    continue;
                }

                if (ip.AddressFamily != addressFamily)
                {
                    logger.LogWarning("External IP endpoint {Url} returned {ActualFamily} instead of {ExpectedFamily}: {Ip}",
                        url, ip.AddressFamily, addressFamily, ip);
                    continue;
                }

                if (addressFamily == AddressFamily.InterNetworkV6 &&
                    IpAddressClassifier.ClassifyIpv6(ip) != Ipv6AddressScope.GlobalUnicast)
                {
                    logger.LogWarning("External IP endpoint {Url} returned non-global IPv6 address: {Ip}", url, ip);
                    continue;
                }

                if (addressFamily == AddressFamily.InterNetwork && !IpAddressClassifier.IsPublicIpv4(ip))
                {
                    logger.LogWarning("External IP endpoint {Url} returned non-public IPv4 address: {Ip}", url, ip);
                    continue;
                }

                logger.LogDebug("Resolved external {Family} address {Ip} via {Url}", addressFamily, ip, url);
                return ip;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Failed to query external IP endpoint {Url}: {Message}", url, ex.Message);
            }
        }

        return null;
    }
}
