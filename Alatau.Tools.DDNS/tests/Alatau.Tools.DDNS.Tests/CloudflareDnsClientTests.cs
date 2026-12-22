using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Alatau.Tools.DDNS.Cloudflare;
using Xunit;

namespace Alatau.Tools.DDNS.Tests;

public class CloudflareDnsClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            return handler(request, body);
        }
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, string?, HttpResponseMessage> handler)
    {
        var client = new HttpClient(new StubHandler(handler))
        {
            BaseAddress = new Uri("https://api.cloudflare.com/client/v4/")
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "test-token");
        return client;
    }

    [Fact]
    public async Task ResolveZoneIdAsync_ReturnsMatchingZoneId()
    {
        var http = CreateClient((req, _) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal("test-token", req.Headers.Authorization?.Parameter);
            Assert.Contains("zones?name=example.com", req.RequestUri!.ToString());

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"success":true,"errors":[],"messages":[],"result":[{"id":"zone-123","name":"example.com","status":"active"}]}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var client = new CloudflareDnsClient(http);
        var zoneId = await client.ResolveZoneIdAsync("example.com", CancellationToken.None);

        Assert.Equal("zone-123", zoneId);
    }

    [Fact]
    public async Task UpdateDnsRecordAsync_SendsLowercaseJsonWithApplicationJsonHeader()
    {
        string? capturedBody = null;
        string? capturedContentType = null;
        HttpMethod? capturedMethod = null;

        var http = CreateClient((req, body) =>
        {
            capturedMethod = req.Method;
            capturedBody = body;
            capturedContentType = req.Content?.Headers.ContentType?.MediaType;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"success":true,"errors":[],"messages":[],"result":{"id":"rec-1","name":"home.example.com","type":"AAAA","content":"2408:8256:1::1","proxied":false,"ttl":300}}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var client = new CloudflareDnsClient(http);
        var updated = await client.UpdateDnsRecordAsync(
            "zone-123",
            "rec-1",
            new CloudflareDnsRecordUpsertRequest
            {
                Type = "AAAA",
                Name = "home.example.com",
                Content = "2408:8256:1::1",
                Ttl = 300,
                Proxied = false,
                Comment = "Updated by Alatau.Tools.DDNS"
            },
            CancellationToken.None);

        Assert.Equal(HttpMethod.Patch, capturedMethod);
        Assert.Equal("application/json", capturedContentType);
        Assert.NotNull(capturedBody);

        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.Equal("AAAA", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal("home.example.com", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal("2408:8256:1::1", doc.RootElement.GetProperty("content").GetString());
        Assert.Equal(300, doc.RootElement.GetProperty("ttl").GetInt32());
        Assert.False(doc.RootElement.GetProperty("proxied").GetBoolean());
        Assert.Equal("rec-1", updated.Id);
    }

    [Fact]
    public async Task FindDnsRecordAsync_ThrowsOnCloudflareSuccessFalse()
    {
        var http = CreateClient((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"success":false,"errors":[{"code":10000,"message":"Authentication error"}],"messages":[],"result":null}""",
                Encoding.UTF8,
                "application/json")
        });

        var client = new CloudflareDnsClient(http);
        var ex = await Assert.ThrowsAsync<CloudflareApiException>(() =>
            client.FindDnsRecordAsync("zone-123", "home.example.com", "AAAA", CancellationToken.None));

        Assert.Contains("10000", ex.Message);
        Assert.Contains("Authentication error", ex.Message);
    }
}
