namespace RCynQ.Sync.Watching;

/// <summary>
/// Watches directories with the notifications of the operating system.
/// </summary>
public sealed class FileSystemDirectoryWatcherFactory : IDirectoryWatcherFactory
{
    /// <inheritdoc />
    public IDirectoryWatcher Watch(string directory) => new FileSystemDirectoryWatcher(directory);
}
