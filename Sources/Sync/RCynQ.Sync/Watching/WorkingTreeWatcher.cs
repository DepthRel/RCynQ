using RCynQ.Core.Abstractions.Storage;
using RCynQ.Core.Exceptions;
using RCynQ.Git.Manifest;
using RCynQ.Git.Paths;
using RCynQ.Sync.Paths;

namespace RCynQ.Sync.Watching;

/// <summary>
/// Watches the working tree the node works with now and tells when it changed, so the list of changes follows the edits
/// without anybody asking: a batch of changes is told once, when the tree has rested for <see cref="QuietPeriod"/>.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is walked or read here: the operating system reports the changes, and <see cref="WorkingTreeChangeFilter"/>
/// drops the ones that cannot matter (ignored files, the inner files of Git). The tree that is watched follows the
/// repository the node works with; a switch, a folder that appears later or a broken watch is noticed within
/// <see cref="RecheckPeriod"/>.
/// </para>
/// <para>
/// A change seen while the caller looks at the tree is told again afterwards, so no change is left out of the last look.
/// </para>
/// </remarks>
public sealed class WorkingTreeWatcher : IDisposable
{
    /// <summary>
    /// How long the tree must stay unchanged before a batch of changes is told: a save, a checkout or a build is one batch.
    /// </summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(1);

    /// <summary>
    /// The longest a batch is held back while changes keep coming (a long build), so the list does not lag behind for good.
    /// </summary>
    public static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How often the watcher checks that it watches the right tree: the node may switch repositories, and a folder that is
    /// missing now may appear.
    /// </summary>
    public static readonly TimeSpan RecheckPeriod = TimeSpan.FromSeconds(5);

    /// <summary>The paths of the node: which working tree it works with now.</summary>
    private readonly SyncPaths _paths;

    /// <summary>The data of the node, which may lie inside the tree.</summary>
    private readonly IAppDataFactory _appData;

    /// <summary>The filter of the snapshots.</summary>
    private readonly SnapshotFilter _filter;

    /// <summary>Starts the watches.</summary>
    private readonly IDirectoryWatcherFactory _watchers;

    /// <summary>The clock of the waits.</summary>
    private readonly TimeProvider _time;

    /// <summary>Released when a change that counts was seen; holds one release at most.</summary>
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>The watch of the system, or <see langword="null"/> while nothing is watched.</summary>
    private IDirectoryWatcher? _watcher;

    /// <summary>Decides which changes of the watched tree count, or <see langword="null"/> while nothing is watched.</summary>
    private volatile WorkingTreeChangeFilter? _changes;

    /// <summary>The working tree the watcher follows, or <see langword="null"/> when the node has none now.</summary>
    private string? _target;

    /// <summary>The tree whose watch could not be started, so the failure is told once, not at every recheck.</summary>
    private string? _failedFor;

    /// <summary>The number of changes that counted since the last time it was reset, see <see cref="SettleAsync"/>.</summary>
    private int _seen;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkingTreeWatcher"/> class.
    /// </summary>
    /// <param name="paths">The paths of the node: which working tree it works with now.</param>
    /// <param name="appData">The data of the node, which may lie inside the tree.</param>
    /// <param name="filter">The filter of the snapshots.</param>
    /// <param name="watchers">Starts the watches.</param>
    /// <param name="time">The clock of the waits; <see cref="TimeProvider.System"/> when <see langword="null"/>.</param>
    public WorkingTreeWatcher(SyncPaths paths, IAppDataFactory appData, SnapshotFilter filter, IDirectoryWatcherFactory watchers, TimeProvider? time = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _appData = appData ?? throw new ArgumentNullException(nameof(appData));
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
        _watchers = watchers ?? throw new ArgumentNullException(nameof(watchers));
        _time = time ?? TimeProvider.System;
    }

    /// <summary>
    /// Raised when the watch of a working tree could not be started, with the tree and the failure; told once per tree. The
    /// watcher tries again at every recheck.
    /// </summary>
    public event Action<string, Exception>? WatchFailed;

    /// <summary>
    /// Raised when a working tree is watched from now on, with the tree.
    /// </summary>
    public event Action<string>? WatchStarted;

    /// <summary>
    /// Gets the working tree that is watched now, or <see langword="null"/>.
    /// </summary>
    public string? Watched => _watcher is null ? null : _target;

    /// <summary>
    /// Waits until the working tree changed and then rested, following the tree the node works with meanwhile.
    /// </summary>
    /// <param name="cancellationToken">A token to stop waiting.</param>
    /// <returns>A task that completes when the tree should be looked at again.</returns>
    /// <exception cref="OperationCanceledException">The wait was stopped.</exception>
    public async Task WaitForChangesAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Follow();

            if (!await WaitForSignalAsync(cancellationToken))
            {
                continue;
            }

            await SettleAsync(cancellationToken);

            // Whatever was seen so far is in the look the caller makes now; a change seen from here on is told again.
            _signal.Wait(0);
            return;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        _signal.Dispose();
    }

    /// <summary>
    /// Makes sure the working tree the node works with now is watched: starts the watch, moves it to another tree, or starts
    /// it again when it broke.
    /// </summary>
    private void Follow()
    {
        var target = CurrentTree();
        var sameTree = string.Equals(target, _target, PathUtility.PlatformComparison);
        if (sameTree && (target is null || _watcher is { IsBroken: false }))
        {
            return;
        }

        // A broken watch may have missed changes: the tree is looked at once it is watched again.
        var missed = sameTree && _watcher is { IsBroken: true };
        Stop();
        _target = target;
        if (target is null)
        {
            return;
        }

        try
        {
            _changes = new WorkingTreeChangeFilter(_filter, target, _appData.Create().Root);
            var watcher = _watchers.Watch(target);
            watcher.Changed += OnChanged;
            _watcher = watcher;
            _failedFor = null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            _changes = null;
            if (!string.Equals(_failedFor, target, PathUtility.PlatformComparison))
            {
                _failedFor = target;
                WatchFailed?.Invoke(target, ex);
            }

            return;
        }

        WatchStarted?.Invoke(target);
        if (missed)
        {
            OnChanged(null);
        }
    }

    /// <summary>
    /// Gets the working tree the node works with now, when it exists.
    /// </summary>
    /// <returns>The full path, or <see langword="null"/> when the node has no working tree or its folder is missing.</returns>
    private string? CurrentTree()
    {
        try
        {
            var workdir = _paths.Workdir;
            return Directory.Exists(workdir) ? workdir : null;
        }
        catch (SyncBridgeException)
        {
            // No repository is set up yet.
            return null;
        }
    }

    /// <summary>
    /// Stops the watch of the system, if any.
    /// </summary>
    private void Stop()
    {
        if (_watcher is { } watcher)
        {
            watcher.Changed -= OnChanged;
            watcher.Dispose();
        }

        _watcher = null;
        _changes = null;
    }

    /// <summary>
    /// Waits for a change that counts, at most <see cref="RecheckPeriod"/>.
    /// </summary>
    /// <param name="cancellationToken">A token to stop waiting.</param>
    /// <returns><see langword="true"/> when a change was seen; <see langword="false"/> when it is time to recheck.</returns>
    private async Task<bool> WaitForSignalAsync(CancellationToken cancellationToken)
    {
        using var round = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var signal = _signal.WaitAsync(round.Token);
        var recheck = Task.Delay(RecheckPeriod, _time, round.Token);
        await Task.WhenAny(signal, recheck);

        // Both waits end before the next round, so no wait that nobody listens to any more takes a release. A release
        // taken just as the wait was stopped still counts.
        await round.CancelAsync();
        var signalled = await EndQuietlyAsync(signal);
        await EndQuietlyAsync(recheck);
        cancellationToken.ThrowIfCancellationRequested();
        return signalled;
    }

    /// <summary>
    /// Waits for a wait that may have been stopped.
    /// </summary>
    /// <param name="wait">The wait.</param>
    /// <returns><see langword="true"/> when it ended without being stopped.</returns>
    private static async Task<bool> EndQuietlyAsync(Task wait)
    {
        try
        {
            await wait;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits until no change counted for <see cref="QuietPeriod"/>, or <see cref="LongestDelay"/> passed.
    /// </summary>
    /// <param name="cancellationToken">A token to stop waiting.</param>
    /// <returns>A task that completes when the tree rested.</returns>
    private async Task SettleAsync(CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        do
        {
            Interlocked.Exchange(ref _seen, 0);
            await Task.Delay(QuietPeriod, _time, cancellationToken);
        }
        while (Volatile.Read(ref _seen) > 0 && _time.GetElapsedTime(started) < LongestDelay);
    }

    /// <summary>
    /// Notes a change reported by the watch when it counts.
    /// </summary>
    /// <param name="relativePath">The changed path relative to the tree, or <see langword="null"/> when changes were lost.</param>
    private void OnChanged(string? relativePath)
    {
        if (_changes is not { } changes || !changes.Counts(relativePath))
        {
            return;
        }

        Interlocked.Increment(ref _seen);
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already told; one release stands for any number of changes.
        }
        catch (ObjectDisposedException)
        {
            // The watcher stops.
        }
    }
}
