namespace RCynQ.Sync.Watching;

/// <summary>
/// Watches a directory and everything below it with the notifications of the operating system
/// (<see cref="FileSystemWatcher"/>): nothing is read or walked, the system tells what changed.
/// </summary>
public sealed class FileSystemDirectoryWatcher : IDirectoryWatcher
{
    /// <summary>
    /// The size of the buffer the system fills with changes between two reads: the largest one Windows allows, so a burst
    /// (a checkout, a build) is rarely lost; a loss is reported as such anyway.
    /// </summary>
    private const int BUFFER_SIZE = 64 * 1024;

    /// <summary>The watcher of the system.</summary>
    private readonly FileSystemWatcher _watcher;

    /// <summary>The full path of the watched directory.</summary>
    private readonly string _root;

    /// <summary>Whether the watch broke; see <see cref="IsBroken"/>.</summary>
    private volatile bool _broken;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSystemDirectoryWatcher"/> class and starts watching.
    /// </summary>
    /// <param name="directory">The directory; it must exist.</param>
    /// <exception cref="IOException">The system cannot watch the directory.</exception>
    /// <exception cref="ArgumentException">The directory does not exist.</exception>
    public FileSystemDirectoryWatcher(string directory)
    {
        _root = Path.GetFullPath(directory);
        _watcher = new FileSystemWatcher(_root)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = BUFFER_SIZE,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };

        _watcher.Changed += OnChanged;
        _watcher.Created += OnChanged;
        _watcher.Deleted += OnChanged;
        _watcher.Renamed += OnRenamed;
        _watcher.Error += OnError;
        try
        {
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public event Action<string?>? Changed;

    /// <inheritdoc />
    public bool IsBroken => _broken;

    /// <inheritdoc />
    public void Dispose()
    {
        _watcher.EnableRaisingEvents = false;
        _watcher.Dispose();
    }

    /// <summary>
    /// Passes on a created, changed or deleted entry.
    /// </summary>
    /// <param name="sender">The watcher of the system.</param>
    /// <param name="e">The change.</param>
    private void OnChanged(object sender, FileSystemEventArgs e) => Raise(e.FullPath);

    /// <summary>
    /// Passes on a renamed entry: its old name went away and its new name appeared.
    /// </summary>
    /// <param name="sender">The watcher of the system.</param>
    /// <param name="e">The change.</param>
    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        Raise(e.OldFullPath);
        Raise(e.FullPath);
    }

    /// <summary>
    /// Reports lost changes; a failure other than a full buffer also marks the watch as broken.
    /// </summary>
    /// <param name="sender">The watcher of the system.</param>
    /// <param name="e">The failure.</param>
    private void OnError(object sender, ErrorEventArgs e)
    {
        if (e.GetException() is not InternalBufferOverflowException)
        {
            _broken = true;
        }

        Changed?.Invoke(null);
    }

    /// <summary>
    /// Raises <see cref="Changed"/> with the path relative to the watched directory.
    /// </summary>
    /// <param name="fullPath">The full path the system reported.</param>
    private void Raise(string fullPath)
    {
        var relative = Path.GetRelativePath(_root, fullPath).Replace('\\', '/');
        Changed?.Invoke(relative == "." || relative.StartsWith("../", StringComparison.Ordinal) ? null : relative);
    }
}
