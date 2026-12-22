using System.Net.NetworkInformation;
using System.Threading.Channels;
using Alatau.Tools.DDNS.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Alatau.Tools.DDNS.Services;

public sealed class DdnsBackgroundService(
    IDdnsSyncCoordinator syncCoordinator,
    IOptionsMonitor<DdnsOptions> optionsMonitor,
    ILogger<DdnsBackgroundService> logger) : BackgroundService
{
    private readonly Channel<bool> _networkChangeChannel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true
        });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var schedule = optionsMonitor.CurrentValue.Schedule;
        logger.LogInformation(
            "Alatau.Tools.DDNS service started (PollingInterval={Interval}m, NetworkChangeTrigger={Enabled}, Debounce={Debounce}s).",
            schedule.PollingIntervalMinutes,
            schedule.EnableNetworkChangeTrigger,
            schedule.NetworkChangeDebounceSeconds);

        await SafeSyncAsync(stoppingToken);

        if (schedule.EnableNetworkChangeTrigger)
        {
            NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        }

        try
        {
            var pollingTask = RunPollingLoopAsync(stoppingToken);
            var networkTask = RunNetworkChangeLoopAsync(stoppingToken);
            await Task.WhenAll(pollingTask, networkTask);
        }
        finally
        {
            if (schedule.EnableNetworkChangeTrigger)
            {
                NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            }
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        _networkChangeChannel.Writer.TryWrite(true);
    }

    private async Task RunPollingLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var intervalMinutes = Math.Max(1, optionsMonitor.CurrentValue.Schedule.PollingIntervalMinutes);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes));

            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken))
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            await SafeSyncAsync(stoppingToken);
        }
    }

    private async Task RunNetworkChangeLoopAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (await _networkChangeChannel.Reader.WaitToReadAsync(stoppingToken))
            {
                while (_networkChangeChannel.Reader.TryRead(out _))
                {
                }

                var debounceSeconds = Math.Max(1, optionsMonitor.CurrentValue.Schedule.NetworkChangeDebounceSeconds);
                logger.LogInformation("Network address change detected; waiting {Seconds}s debounce before syncing.", debounceSeconds);
                await Task.Delay(TimeSpan.FromSeconds(debounceSeconds), stoppingToken);

                // Drain any duplicate events queued during the debounce window.
                while (_networkChangeChannel.Reader.TryRead(out _))
                {
                }

                await SafeSyncAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task SafeSyncAsync(CancellationToken stoppingToken)
    {
        try
        {
            await syncCoordinator.SyncAllAsync(dryRun: false, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error during DDNS sync cycle.");
        }
    }
}
