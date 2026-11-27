namespace RCynQ.Sync.Watching;

/// <summary>
/// Tells about the changes below a directory as they happen.
/// </summary>
public interface IDirectoryWatcher : IDisposable
{
    /// <summary>
    /// Raised for a change below the directory with the path relative to it (<c>/</c> separators), or with
    /// <see langword="null"/> when changes were lost (the system dropped some) or the watch broke. A handler must be quick:
    /// it runs on the thread that watches.
    /// </summary>
    event Action<string?>? Changed;

    /// <summary>
    /// Gets a value indicating whether the watch broke (the directory went away, the system gave up) and has to be made again.
    /// </summary>
    bool IsBroken { get; }
}
