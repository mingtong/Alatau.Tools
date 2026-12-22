using System.Net.Http.Headers;
using System.Net.Sockets;
using Alatau.Tools.DDNS.Cli;
using Alatau.Tools.DDNS.Cloudflare;
using Alatau.Tools.DDNS.Configuration;
using Alatau.Tools.DDNS.Networking;
using Alatau.Tools.DDNS.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

var cliArgs = CliArgs.Parse(args);

if (cliArgs.ShowHelp)
{
    CliArgs.PrintHelp();
    return 0;
}

if (cliArgs.ListInterfaces)
{
    PrintNetworkInterfaces();
    return 0;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = cliArgs.HostArgs.ToArray(),
    ContentRootPath = AppContext.BaseDirectory
});

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "Alatau.Tools.DDNS";
});

builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
if (!string.IsNullOrWhiteSpace(cliArgs.ConfigPath))
{
    var resolvedPath = Path.GetFullPath(cliArgs.ConfigPath);
    if (!File.Exists(resolvedPath))
    {
        Console.Error.WriteLine($"Configuration file not found: {resolvedPath}");
        return 1;
    }

    builder.Configuration.AddJsonFile(resolvedPath, optional: false, reloadOnChange: true);
}

// Re-apply environment variables and command-line args so they always override JSON config files.
builder.Configuration.AddEnvironmentVariables();
if (cliArgs.HostArgs.Count > 0)
{
    builder.Configuration.AddCommandLine(cliArgs.HostArgs.ToArray());
}

builder.Services.AddSingleton<IValidateOptions<DdnsOptions>, DdnsOptionsValidator>();
builder.Services
    .AddOptions<DdnsOptions>()
    .Bind(builder.Configuration.GetSection(DdnsOptions.SectionName))
    .ValidateOnStart();

builder.Services.AddSingleton<INetworkInterfaceProvider, SystemNetworkInterfaceProvider>();
builder.Services.AddSingleton<ILocalNetworkAddressResolver, LocalNetworkAddressResolver>();

builder.Services.AddHttpClient(ExternalIpResolver.HttpClientName, client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Alatau.Tools.DDNS/1.0");
});
builder.Services.AddSingleton<IExternalIpResolver, ExternalIpResolver>();

builder.Services.AddHttpClient<ICloudflareDnsClient, CloudflareDnsClient>((sp, client) =>
{
    var cf = sp.GetRequiredService<IOptions<DdnsOptions>>().Value.Cloudflare;
    var baseUrl = cf.ApiBaseUrl.EndsWith('/') ? cf.ApiBaseUrl : cf.ApiBaseUrl + "/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", cf.ApiToken.Trim());
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Alatau.Tools.DDNS/1.0");
});

builder.Services.AddSingleton<IDdnsSyncCoordinator, DdnsSyncCoordinator>();

var runOnce = cliArgs.Once || cliArgs.DryRun;
if (!runOnce)
{
    builder.Services.AddHostedService<DdnsBackgroundService>();
}

using var host = builder.Build();

try
{
    _ = host.Services.GetRequiredService<IOptions<DdnsOptions>>().Value;
}
catch (OptionsValidationException ex)
{
    Console.Error.WriteLine("Configuration error(s):");
    foreach (var failure in ex.Failures)
    {
        Console.Error.WriteLine($"  - {failure}");
    }
    Console.Error.WriteLine();
    Console.Error.WriteLine("Run 'Alatau.Tools.DDNS --help' for usage, or '--list-interfaces' to inspect your NICs and MAC addresses.");
    return 1;
}

if (runOnce)
{
    var coordinator = host.Services.GetRequiredService<IDdnsSyncCoordinator>();
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    var summary = await coordinator.SyncAllAsync(cliArgs.DryRun, cts.Token);
    return summary.AllSucceeded ? 0 : 1;
}

await host.RunAsync();
return 0;

static void PrintNetworkInterfaces()
{
    var resolver = new LocalNetworkAddressResolver(new SystemNetworkInterfaceProvider());
    var interfaces = resolver.ListInterfaces();
    var autoSelected = LocalNetworkAddressResolver.SelectIpv6(interfaces, null, null, preferTemporary: false, out var autoDiag);

    Console.WriteLine("Local Network Interfaces:");
    Console.WriteLine(new string('=', 72));

    foreach (var nic in interfaces)
    {
        var tag = nic.IsVirtual ? "Virtual" : "Physical";
        Console.WriteLine($"[{nic.OperationalStatus}] {nic.Name} ({nic.InterfaceType}, {tag})");
        Console.WriteLine($"  Description : {nic.Description}");
        Console.WriteLine($"  MAC Address : {nic.MacAddress ?? "(none)"}");

        foreach (var addr in nic.Addresses)
        {
            if (addr.Address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var scope = IpAddressClassifier.ClassifyIpv6(addr.Address);
                var origin = addr.SuffixOrigin?.ToString() ?? (IpAddressClassifier.IsEui64InterfaceIdentifier(addr.Address) ? "EUI-64" : "Unknown");
                var flags = new List<string> { scope.ToString(), $"Suffix={origin}" };
                if (addr.IsTemporary) flags.Add("Temporary");
                if (addr.IsDeprecated) flags.Add("Deprecated");
                if (addr.PreferredLifetimeSeconds is > 0) flags.Add($"PrefLife={addr.PreferredLifetimeSeconds}s");

                var marker = autoSelected is not null &&
                             autoSelected.Address.Equals(addr.Address) &&
                             autoSelected.Interface.Name == nic.Name
                    ? "  <-- [AUTO-SELECTED]"
                    : string.Empty;

                Console.WriteLine($"  IPv6        : {addr.Address}  [{string.Join(", ", flags)}]{marker}");
            }
            else if (addr.Address.AddressFamily == AddressFamily.InterNetwork)
            {
                var kind = IpAddressClassifier.IsPublicIpv4(addr.Address) ? "Public" : "Private/Special";
                Console.WriteLine($"  IPv4        : {addr.Address}  [{kind}]");
            }
        }

        Console.WriteLine();
    }

    if (autoSelected is not null)
    {
        Console.WriteLine($"Auto-selected IPv6: {autoSelected.Address} on '{autoSelected.Interface.Name}' (MAC: {autoSelected.Interface.MacAddress ?? "N/A"})");
    }
    else
    {
        Console.WriteLine($"Auto-selected IPv6: (none) — {autoDiag}");
    }
}
