using System.Text;
using RCynQ.Core.Abstractions.Patches;
using RCynQ.Core.Enums;
using RCynQ.Core.Patches;
using RCynQ.Core.Validation;
using RCynQ.Git.Hashing;
using RCynQ.Git.Paths;

namespace RCynQ.Git.Manifest;

/// <summary>
/// Scans directories and compares them to produce file change manifests.
/// </summary>
/// <remarks>
/// Symbolic links are never followed; a link is described by the SHA-256 of its target text. Hidden files are included.
/// </remarks>
public sealed class DefaultFileManifestBuilder : IFileManifestBuilder
{
    /// <summary>
    /// The snapshot filter.
    /// </summary>
    private readonly SnapshotFilter _filter;

    /// <summary>
    /// The cache of file digests, or <see langword="null"/>.
    /// </summary>
    private readonly FileHashCache? _hashes;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultFileManifestBuilder"/> class.
    /// </summary>
    /// <param name="filter">The snapshot filter.</param>
    /// <param name="hashes">
    /// The cache of file digests, or <see langword="null"/> to read every file on every scan.
    /// </param>
    public DefaultFileManifestBuilder(SnapshotFilter filter, FileHashCache? hashes = null)
    {
        _filter = filter;
        _hashes = hashes;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<FileEntry>> ScanAsync(string directory, CancellationToken cancellationToken = default)
        => ScanAsync(directory, directory, cancellationToken);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileEntry>> ScanAsync(string directory, string ignoreRulesDirectory, CancellationToken cancellationToken = default)
    {
        var root = Guard.NotBlank(directory, nameof(directory));
        var rulesRoot = Guard.NotBlank(ignoreRulesDirectory, nameof(ignoreRulesDirectory));
        if (!Directory.Exists(root))
        {
            return Array.Empty<FileEntry>();
        }

        var rootFull = Path.GetFullPath(root);
        var ignore = new TreeIgnoreRules(_filter, rulesRoot);
        var entries = new List<FileEntry>();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(rootFull));

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var info in pending.Pop().EnumerateFileSystemInfos("*", ListingOptions))
            {
                var relative = Path.GetRelativePath(rootFull, info.FullName).Replace('\\', '/');
                if (IsExcluded(info, relative, ignore))
                {
                    continue;
                }

                if (info is DirectoryInfo { LinkTarget: null } subdirectory)
                {
                    pending.Push(subdirectory);
                    continue;
                }

                entries.Add(await DescribeAsync(info, relative, cancellationToken));
            }
        }

        return entries.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileEntry>> DescribeAsync(string directory, string ignoreRulesDirectory, IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var root = Guard.NotBlank(directory, nameof(directory));
        var rulesRoot = Guard.NotBlank(ignoreRulesDirectory, nameof(ignoreRulesDirectory));
        ArgumentNullException.ThrowIfNull(paths);
        if (!Directory.Exists(root))
        {
            return Array.Empty<FileEntry>();
        }

        var tree = new PartialTree(Path.GetFullPath(root), new TreeIgnoreRules(_filter, rulesRoot), this);
        var entries = new List<FileEntry>();
        foreach (var path in paths.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The same checks as the walk of ScanAsync, made only along the way to each path.
            if (tree.Find(path) is { } info)
            {
                entries.Add(await DescribeAsync(info, path, cancellationToken));
            }
        }

        return entries.OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileChange>> BuildAsync(string baseDirectory, string incomingDirectory, CancellationToken cancellationToken = default)
    {
        Guard.NotBlank(baseDirectory, nameof(baseDirectory));
        Guard.NotBlank(incomingDirectory, nameof(incomingDirectory));

        // Both sides are read with the rules of the incoming tree: a line added to a .gitignore hides the files from the
        // base as well, instead of making them look deleted.
        var baseEntries = await ScanAsync(baseDirectory, incomingDirectory, cancellationToken);
        var incomingEntries = await ScanAsync(incomingDirectory, incomingDirectory, cancellationToken);
        return Compare(baseEntries, incomingEntries);
    }

    /// <summary>
    /// How a directory is listed: every entry, hidden and system ones too, without descending.
    /// </summary>
    private static EnumerationOptions ListingOptions => new() { AttributesToSkip = 0, IgnoreInaccessible = false, RecurseSubdirectories = false };

    /// <summary>
    /// Tells whether a snapshot leaves an entry of a directory out: by the names the filter excludes, or by the
    /// <c>.gitignore</c> files.
    /// </summary>
    /// <param name="info">The entry as its directory listed it.</param>
    /// <param name="relative">The path relative to the scanned root, with <c>/</c> separators.</param>
    /// <param name="ignore">The <c>.gitignore</c> files of the tree.</param>
    /// <returns><see langword="true"/> when the entry is left out.</returns>
    private bool IsExcluded(FileSystemInfo info, string relative, TreeIgnoreRules ignore)
    {
        if (info is DirectoryInfo directory && _filter.IsDirectoryExcluded(directory.Name))
        {
            return true;
        }

        if (info is FileInfo file && _filter.IsFileExcluded(file.Name))
        {
            return true;
        }

        // A symbolic link to a directory is a file for Git, so a "name/" pattern does not describe it.
        return ignore.IsIgnored(relative, info is DirectoryInfo && info.LinkTarget is null);
    }

    /// <summary>
    /// Describes a file or a symbolic link of a snapshot.
    /// </summary>
    /// <param name="info">The entry; not a directory.</param>
    /// <param name="relative">The path relative to the scanned root, with <c>/</c> separators.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The entry of the manifest.</returns>
    private async Task<FileEntry> DescribeAsync(FileSystemInfo info, string relative, CancellationToken cancellationToken)
    {
        if (info.LinkTarget is { } target)
        {
            var targetBytes = Encoding.UTF8.GetBytes(target);
            return new FileEntry(relative, DefaultStateHasher.Sha256Hex(targetBytes), targetBytes.Length, true);
        }

        var file = (FileInfo)info;
        var sha256 = _hashes is null
            ? await DefaultStateHasher.Sha256FileAsync(file.FullName, cancellationToken)
            : await _hashes.GetSha256Async(file, cancellationToken);
        return new FileEntry(relative, sha256, file.Length, false);
    }

    /// <summary>
    /// Compares two scanned states.
    /// </summary>
    /// <param name="baseEntries">The base state.</param>
    /// <param name="incomingEntries">The incoming state.</param>
    /// <returns>The file changes ordered by path (ordinal); modified and deleted files carry their hash in the base state.</returns>
    public static IReadOnlyList<FileChange> Compare(IReadOnlyList<FileEntry> baseEntries, IReadOnlyList<FileEntry> incomingEntries)
    {
        ArgumentNullException.ThrowIfNull(baseEntries);
        ArgumentNullException.ThrowIfNull(incomingEntries);
        var baseByPath = baseEntries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var incomingByPath = incomingEntries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var changes = new List<FileChange>();

        foreach (var incoming in incomingEntries)
        {
            if (!baseByPath.TryGetValue(incoming.Path, out var existing))
            {
                changes.Add(new FileChange(ChangeKind.Added, incoming.Path, incoming.Sha256, incoming.SizeBytes, incoming.IsSymlink));
            }
            else if (existing.Sha256 != incoming.Sha256 || existing.IsSymlink != incoming.IsSymlink)
            {
                changes.Add(new FileChange(ChangeKind.Modified, incoming.Path, incoming.Sha256, incoming.SizeBytes, incoming.IsSymlink, existing.Sha256));
            }
        }

        foreach (var removed in baseEntries.Where(entry => !incomingByPath.ContainsKey(entry.Path)))
        {
            changes.Add(new FileChange(ChangeKind.Deleted, removed.Path, null, null, removed.IsSymlink, removed.Sha256));
        }

        return changes.OrderBy(change => change.Path, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// The part of a tree on the way to some of its paths: lists only the directories these paths lie in, each once, and
    /// decides about every entry on the way as the walk of <see cref="ScanAsync(string, string, CancellationToken)"/> would.
    /// </summary>
    private sealed class PartialTree
    {
        /// <summary>The full path of the root.</summary>
        private readonly string _root;

        /// <summary>The <c>.gitignore</c> files of the tree.</summary>
        private readonly TreeIgnoreRules _ignore;

        /// <summary>The builder whose filter decides.</summary>
        private readonly DefaultFileManifestBuilder _owner;

        /// <summary>The entries of the listed directories by name, or <see langword="null"/> for a directory a walk would not enter.</summary>
        private readonly Dictionary<string, Dictionary<string, FileSystemInfo>?> _listings = new(StringComparer.Ordinal);

        /// <summary>
        /// Initializes a new instance of the <see cref="PartialTree"/> class.
        /// </summary>
        /// <param name="root">The full path of the root.</param>
        /// <param name="ignore">The <c>.gitignore</c> files of the tree.</param>
        /// <param name="owner">The builder whose filter decides.</param>
        public PartialTree(string root, TreeIgnoreRules ignore, DefaultFileManifestBuilder owner)
        {
            _root = root;
            _ignore = ignore;
            _owner = owner;
        }

        /// <summary>
        /// Finds the file or symbolic link a snapshot would hold at a path.
        /// </summary>
        /// <param name="relativePath">The path relative to the root, with <c>/</c> separators.</param>
        /// <returns>The entry, or <see langword="null"/> when the path is missing, a directory, or left out.</returns>
        public FileSystemInfo? Find(string relativePath)
        {
            // Every step is a name looked up in the listing of a directory, so "..", "." or an empty step finds nothing; a
            // trailing slash is how Git names a directory (a nested repository) and is no file.
            if (relativePath.Length == 0 || relativePath.EndsWith('/'))
            {
                return null;
            }

            var listing = ListingOf(TreeIgnoreRules.ParentOf(relativePath));
            var name = relativePath[(relativePath.LastIndexOf('/') + 1)..];
            if (listing is null || !listing.TryGetValue(name, out var info) || _owner.IsExcluded(info, relativePath, _ignore))
            {
                return null;
            }

            return info is DirectoryInfo { LinkTarget: null } ? null : info;
        }

        /// <summary>
        /// Lists a directory the walk would enter.
        /// </summary>
        /// <param name="relativeDirectory">The directory relative to the root; empty for the root.</param>
        /// <returns>The entries by name, or <see langword="null"/> when the walk would not reach the directory.</returns>
        private Dictionary<string, FileSystemInfo>? ListingOf(string relativeDirectory)
        {
            if (_listings.TryGetValue(relativeDirectory, out var known))
            {
                return known;
            }

            var listing = relativeDirectory.Length == 0 ? List(new DirectoryInfo(_root)) : ListChild(relativeDirectory);
            _listings[relativeDirectory] = listing;
            return listing;
        }

        /// <summary>
        /// Lists a directory below the root when the walk would enter it: its parent is entered, and it is a real directory
        /// that is not left out.
        /// </summary>
        /// <param name="relativeDirectory">The directory relative to the root.</param>
        /// <returns>The entries by name, or <see langword="null"/>.</returns>
        private Dictionary<string, FileSystemInfo>? ListChild(string relativeDirectory)
        {
            var parent = ListingOf(TreeIgnoreRules.ParentOf(relativeDirectory));
            var name = relativeDirectory[(relativeDirectory.LastIndexOf('/') + 1)..];
            if (parent is null || !parent.TryGetValue(name, out var info) || info is not DirectoryInfo { LinkTarget: null } directory)
            {
                return null;
            }

            return _owner.IsExcluded(directory, relativeDirectory, _ignore) ? null : List(directory);
        }

        /// <summary>
        /// Lists the entries of a directory by name, as the walk sees them.
        /// </summary>
        /// <remarks>
        /// Names compare as the file system of the platform does, so a path Git spells in another case still finds its file
        /// on Windows; of two names that differ only in case (a case-sensitive folder) the first one listed wins.
        /// </remarks>
        /// <param name="directory">The directory.</param>
        /// <returns>The entries by name.</returns>
        private static Dictionary<string, FileSystemInfo> List(DirectoryInfo directory)
        {
            var entries = new Dictionary<string, FileSystemInfo>(
                PathUtility.PlatformComparison == StringComparison.OrdinalIgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var info in directory.EnumerateFileSystemInfos("*", ListingOptions))
            {
                entries.TryAdd(info.Name, info);
            }

            return entries;
        }
    }
}
