using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Rekindle.Core.Services;

/// One user's reading changed in an item: its series may need syncing.
public record AniListSyncJob(string UserId, string MediaId);

/// <summary>
/// Where reading changes wait to be sent to AniList. Adding never blocks or
/// fails the request that made the change.
/// </summary>
public sealed class AniListSyncQueue
{
    private readonly Channel<AniListSyncJob> _channel =
        Channel.CreateBounded<AniListSyncJob>(new BoundedChannelOptions(10_000)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropOldest,
        });

    public void Enqueue(string userId, string mediaId) =>
        _channel.Writer.TryWrite(new AniListSyncJob(userId, mediaId));

    internal ChannelReader<AniListSyncJob> Reader => _channel.Reader;
}

/// <summary>
/// Sends queued reading changes to AniList. Changes that arrive close
/// together, as when a user marks a whole series read or reads several
/// chapters in a row, are gathered and sent once per series.
/// </summary>
public sealed class AniListSyncWorker(
    AniListSyncQueue queue,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<AniListSyncWorker> logger) : BackgroundService
{
    /// How long to gather changes before sending them.
    public static TimeSpan GatherDelay { get; set; } = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var reader = queue.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stoppingToken))
            {
                await Task.Delay(GatherDelay, time, stoppingToken);

                var jobs = new HashSet<AniListSyncJob>();
                while (reader.TryRead(out var job))
                    jobs.Add(job);

                await RunAsync(jobs, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down. Changes not sent yet go out the next time the
            // user finishes something in the series.
        }
    }

    private async Task RunAsync(IEnumerable<AniListSyncJob> jobs, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sync = scope.ServiceProvider.GetRequiredService<AniListSyncService>();

        var series = new HashSet<(string UserId, string SeriesId)>();
        foreach (var job in jobs)
        {
            try
            {
                if (await sync.FindSeriesIdAsync(job.UserId, job.MediaId) is { } seriesId)
                    series.Add((job.UserId, seriesId));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "Couldn't find the series of {Media} for AniList sync", job.MediaId);
            }
        }

        foreach (var (userId, seriesId) in series)
        {
            try
            {
                await sync.SyncSeriesAsync(userId, seriesId, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "AniList sync failed for {User}, {Series}", userId, seriesId);
            }
        }
    }
}
