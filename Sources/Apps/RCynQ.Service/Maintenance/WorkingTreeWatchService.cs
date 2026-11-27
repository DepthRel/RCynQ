using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RCynQ.Core.Config;
using RCynQ.Sync.State;
using RCynQ.Sync.Watching;

namespace RCynQ.Service.Maintenance;

/// <summary>
/// Looks at the working tree again whenever it changed, so the clients see the changed files without asking: the end of
/// every look is told to them as a captured state.
/// </summary>
/// <remarks>
/// Only a node with a working tree (a Workstation or an Origin) watches. Reading the tree changes nothing in it, so the
/// repository of an Origin stays as it is. A look that fails is logged and made again with the next change.
/// </remarks>
public sealed class WorkingTreeWatchService : BackgroundService
{
    /// <summary>The local node.</summary>
    private readonly NodeConfig _node;

    /// <summary>Tells when the working tree changed.</summary>
    private readonly WorkingTreeWatcher _watcher;

    /// <summary>Looks at the working tree and tells the clients.</summary>
    private readonly StateTracker _tracker;

    /// <summary>The logger.</summary>
    private readonly ILogger<WorkingTreeWatchService> _logger;

    /// <summary>The clock of the wait after a failure of the watch.</summary>
    private readonly TimeProvider _time;

    /// <summary>Whether the last look failed, so a working tree that stays unreadable is not logged at every change.</summary>
    private bool _failing;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkingTreeWatchService"/> class.
    /// </summary>
    /// <param name="node">The local node.</param>
    /// <param name="watcher">Tells when the working tree changed.</param>
    /// <param name="tracker">Looks at the working tree and tells the clients.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="time">The clock of the wait after a failure of the watch; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    public WorkingTreeWatchService(NodeConfig node, WorkingTreeWatcher watcher, StateTracker tracker, ILogger<WorkingTreeWatchService> logger, TimeProvider? time = null)
    {
        _node = node;
        _watcher = watcher;
        _tracker = tracker;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_node.ParticipatesInPatchChannel)
        {
            return;
        }

        // Not on the thread that starts the host.
        await Task.Yield();
        _watcher.WatchStarted += OnWatchStarted;
        _watcher.WatchFailed += OnWatchFailed;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                if (await WaitForChangesAsync(stoppingToken))
                {
                    await LookAsync(stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host is stopping.
        }
        finally
        {
            _watcher.WatchStarted -= OnWatchStarted;
            _watcher.WatchFailed -= OnWatchFailed;
        }
    }

    /// <summary>
    /// Waits for a change of the working tree. A failure of the watch itself is logged and the wait made again a while
    /// later: it must not stop the service, which an exception leaving a background service would.
    /// </summary>
    /// <param name="cancellationToken">A token to stop waiting.</param>
    /// <returns><see langword="true"/> when the tree changed; <see langword="false"/> after a failure.</returns>
    private async Task<bool> WaitForChangesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _watcher.WaitForChangesAsync(cancellationToken);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Watching the working tree failed; it is tried again in {Seconds} seconds.", WorkingTreeWatcher.RecheckPeriod.TotalSeconds);
            await Task.Delay(WorkingTreeWatcher.RecheckPeriod, _time, cancellationToken);
            return false;
        }
    }

    /// <summary>
    /// Looks at the working tree once; a failure is logged when it begins, not at every change while it lasts.
    /// </summary>
    /// <param name="cancellationToken">A token to stop the look.</param>
    /// <returns>A task that completes when the look is done or failed.</returns>
    private async Task LookAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _tracker.CaptureAsync(cancellationToken);
            _failing = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_failing)
            {
                _logger.LogWarning(ex, "Looking at the working tree after a change failed; it is tried again with the next change.");
            }

            _failing = true;
        }
    }

    /// <summary>
    /// Logs the working tree that is watched from now on.
    /// </summary>
    /// <param name="workdir">The working tree.</param>
    private void OnWatchStarted(string workdir) => _logger.LogInformation("Watching {Workdir} for changes.", workdir);

    /// <summary>
    /// Logs a working tree that cannot be watched; its changes are then seen only when somebody asks.
    /// </summary>
    /// <param name="workdir">The working tree.</param>
    /// <param name="error">The failure.</param>
    private void OnWatchFailed(string workdir, Exception error)
        => _logger.LogWarning(error, "{Workdir} cannot be watched for changes; they are seen when the state is asked for. The watch is tried again.", workdir);
}
