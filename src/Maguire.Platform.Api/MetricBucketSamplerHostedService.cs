using Maguire.Platform.Application.Ports;
using Maguire.Platform.Application.Services;

namespace Maguire.Platform.Api;

/// <summary>
/// Background sampler ticking at a fixed configurable interval (default 60s),
/// completely independent of connected dashboard viewers.
/// </summary>
public sealed class MetricBucketSamplerHostedService(
    MetricBucketSamplerService sampler,
    IMonitoringSettingsProvider settingsProvider,
    ILogger<MetricBucketSamplerHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int intervalSeconds = Math.Clamp(settingsProvider.SamplingIntervalSeconds, 10, 3600);
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), stoppingToken).ConfigureAwait(false);
                if (settingsProvider.MetricSamplingEnabled)
                {
                    await sampler.SampleOnceAsync(stoppingToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "MetricBucket background sampler tick failed; missing interval will remain null.");
            }
        }
    }
}
