using RCynQ.Git.Manifest;
using RCynQ.Git.Paths;

namespace RCynQ.Sync.Watching;

/// <summary>
/// Decides which of the changes reported below a working tree can change what the node shows: a file a snapshot holds,
/// a <c>.gitignore</c>, or a ref of Git (a commit, a checkout, a fetch). The ignored files a build writes, the inner
/// files of Git and the data of RCynQ kept inside the tree do not count.
/// </summary>
/// <remarks>
/// The answer errs towards "counts": a change that counts by mistake costs one more look at the tree, while one missed
/// would leave the list of changes stale. The <c>.gitignore</c> files are read again after any of them changed.
/// </remarks>
public sealed class WorkingTreeChangeFilter
{
    /// <summary>The name of the files whose rules leave entries out.</summary>
    private const string GIT_IGNORE = ".gitignore";

    /// <summary>The filter of the snapshots.</summary>
    private readonly SnapshotFilter _filter;

    /// <summary>The full path of the working tree.</summary>
    private readonly string _workdir;

    /// <summary>The directory of the data of RCynQ relative to the working tree, with a trailing <c>/</c>, or <see langword="null"/> when it is outside.</summary>
    private readonly string? _dataPrefix;

    /// <summary>Guards <see cref="_rules"/>: changes are reported on the thread of the watch.</summary>
    private readonly object _sync = new();

    /// <summary>The <c>.gitignore</c> files as last read, or <see langword="null"/> until they are read (again).</summary>
    private TreeIgnoreRules? _rules;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkingTreeChangeFilter"/> class.
    /// </summary>
    /// <param name="filter">The filter of the snapshots.</param>
    /// <param name="workdir">The working tree.</param>
    /// <param name="dataRoot">The directory of the data of RCynQ, which a portable installation may keep inside the tree, or <see langword="null"/>.</param>
    public WorkingTreeChangeFilter(SnapshotFilter filter, string workdir, string? dataRoot)
    {
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
        _workdir = Path.GetFullPath(workdir);
        _dataPrefix = dataRoot is null ? null : InsidePrefix(_workdir, Path.GetFullPath(dataRoot));
    }

    /// <summary>
    /// Tells whether a change counts.
    /// </summary>
    /// <param name="relativePath">The changed path relative to the working tree, or <see langword="null"/> when changes were lost.</param>
    /// <returns><see langword="true"/> when the working tree has to be looked at again.</returns>
    public bool Counts(string? relativePath)
    {
        if (relativePath is null)
        {
            return true;
        }

        var path = relativePath.Trim('/');
        if (path.Length == 0)
        {
            return false;
        }

        var slash = path.IndexOf('/');
        if (PathUtility.IsGitMetadataName(slash < 0 ? path : path[..slash]))
        {
            return slash >= 0 && IsRef(path[(slash + 1)..]);
        }

        if (_dataPrefix is not null && (path + "/").StartsWith(_dataPrefix, PathUtility.PlatformComparison))
        {
            return false;
        }

        lock (_sync)
        {
            if (Path.GetFileName(path).Equals(GIT_IGNORE, StringComparison.OrdinalIgnoreCase))
            {
                // The rules changed: what they leave out is decided anew, and the change itself counts.
                _rules = null;
                return true;
            }

            _rules ??= new TreeIgnoreRules(_filter, _workdir);
            return !_rules.IsExcludedFile(path);
        }
    }

    /// <summary>
    /// Tells whether a path inside the directory of Git names what the look at the tree depends on: the checked out branch
    /// or a ref (a commit, a fetch). The index, the objects and the logs change with every command and tell nothing new.
    /// </summary>
    /// <param name="inner">The path relative to the directory of Git.</param>
    /// <returns><see langword="true"/> for <c>HEAD</c>, <c>packed-refs</c> and the refs.</returns>
    private static bool IsRef(string inner)
        => !inner.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) &&
            (inner == "HEAD" || inner == "packed-refs" || inner.StartsWith("refs/", StringComparison.Ordinal));

    /// <summary>
    /// Gets the path of a directory relative to the working tree when it lies inside it.
    /// </summary>
    /// <param name="workdir">The full path of the working tree.</param>
    /// <param name="directory">The full path of the directory.</param>
    /// <returns>The relative path with <c>/</c> separators and a trailing <c>/</c>, or <see langword="null"/> when it is outside.</returns>
    private static string? InsidePrefix(string workdir, string directory)
    {
        var relative = Path.GetRelativePath(workdir, directory).Replace('\\', '/');
        return relative == "." || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative)
            ? null
            : relative.TrimEnd('/') + "/";
    }
}
