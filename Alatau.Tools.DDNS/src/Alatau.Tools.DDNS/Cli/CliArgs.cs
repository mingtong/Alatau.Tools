namespace Alatau.Tools.DDNS.Cli;

public sealed record CliArgs(
    bool ShowHelp,
    bool ListInterfaces,
    bool Once,
    bool DryRun,
    string? ConfigPath,
    IReadOnlyList<string> HostArgs)
{
    public static CliArgs Parse(string[] args)
    {
        bool showHelp = false;
        bool listInterfaces = false;
        bool once = false;
        bool dryRun = false;
        string? configPath = null;
        var hostArgs = new List<string>();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--help" or "-h" or "-?":
                    showHelp = true;
                    break;
                case "--list-interfaces" or "-l":
                    listInterfaces = true;
                    break;
                case "--once":
                    once = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--config" or "-c" when i + 1 < args.Length:
                    configPath = args[++i];
                    break;
                default:
                    if (arg.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
                    {
                        configPath = arg["--config=".Length..];
                    }
                    else
                    {
                        hostArgs.Add(arg);
                    }
                    break;
            }
        }

        return new CliArgs(showHelp, listInterfaces, once, dryRun, configPath, hostArgs);
    }

    public static void PrintHelp()
    {
        Console.WriteLine("""
            Alatau.Tools.DDNS — Cloudflare DDNS Updater (.NET 10)

            Usage:
              Alatau.Tools.DDNS [options]

            Options:
              -h, --help               Show this help message and exit.
              -l, --list-interfaces    List local network interfaces, MAC addresses, and IPv4/IPv6 scopes.
                  --once               Run a single sync pass and exit (exit code 0 if all succeed, 1 otherwise).
                  --dry-run            Preview planned DNS changes without modifying Cloudflare records.
              -c, --config <path>      Load an additional JSON configuration file (overrides appsettings.json).

            Configuration priority (highest wins):
              1. Environment variables (e.g. Ddns__Cloudflare__ApiToken)
              2. File passed via --config
              3. appsettings.Local.json (gitignored)
              4. appsettings.{Environment}.json
              5. appsettings.json
            """);
    }
}
