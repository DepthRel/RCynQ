namespace RCynQ.Sync.Watching;

/// <summary>
/// Starts watching directories for changes.
/// </summary>
public interface IDirectoryWatcherFactory
{
    /// <summary>
    /// Starts watching a directory and everything below it.
    /// </summary>
    /// <param name="directory">The directory; it must exist.</param>
    /// <returns>The watch, which stops when it is disposed.</returns>
    /// <exception cref="IOException">The system cannot watch the directory (on Linux: the limit of watches is reached).</exception>
    /// <exception cref="ArgumentException">The directory does not exist.</exception>
    IDirectoryWatcher Watch(string directory);
}
