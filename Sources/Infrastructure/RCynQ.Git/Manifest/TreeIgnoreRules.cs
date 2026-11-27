namespace RCynQ.Git.Manifest;

/// <summary>
/// The <c>.gitignore</c> files of one tree: which entries of the tree they leave out of a snapshot.
/// </summary>
/// <remarks>
/// <para>
/// The file of every directory is read once, when an entry of that directory is first asked about, so an instance sees the
/// files as they were then: it belongs to one look at the tree. A deeper <c>.gitignore</c> overrides a shallower one.
/// </para>
/// <para>
/// Only the <c>.gitignore</c> files decide here. The names a <see cref="SnapshotFilter"/> excludes are the caller's to check,
/// because a walk asks about them before it knows whether an entry is a link.
/// </para>
/// </remarks>
public sealed class TreeIgnoreRules
{
    /// <summary>The rules that apply where no <c>.gitignore</c> was found.</summary>
    private static readonly IReadOnlyList<ScopedRules> _none = Array.Empty<ScopedRules>();

    /// <summary>The filter: whether <c>.gitignore</c> files count at all, and how they compare names.</summary>
    private readonly SnapshotFilter _filter;

    /// <summary>The directory whose <c>.gitignore</c> files are read.</summary>
    private readonly string _rulesRoot;

    /// <summary>The rules that apply to the entries of a directory, by the directory relative to the root ("" for the root).</summary>
    private readonly Dictionary<string, IReadOnlyList<ScopedRules>> _byDirectory = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="TreeIgnoreRules"/> class.
    /// </summary>
    /// <param name="filter">The filter: whether <c>.gitignore</c> files count at all, and how they compare names.</param>
    /// <param name="rulesRoot">The directory whose <c>.gitignore</c> files are read.</param>
    public TreeIgnoreRules(SnapshotFilter filter, string rulesRoot)
    {
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
        _rulesRoot = Path.GetFullPath(rulesRoot);
    }

    /// <summary>
    /// Tells whether the <c>.gitignore</c> files leave an entry out, the directories above it taken as included.
    /// </summary>
    /// <param name="relativePath">The path relative to the root, with <c>/</c> separators.</param>
    /// <param name="isDirectory">Whether the entry is a directory (a symbolic link is not).</param>
    /// <returns><see langword="true"/> when the entry is left out.</returns>
    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var rules = RulesOf(ParentOf(relativePath));
        for (var i = rules.Count - 1; i >= 0; i--)
        {
            var scoped = rules[i];
            var local = scoped.Directory.Length == 0 ? relativePath : relativePath[(scoped.Directory.Length + 1)..];
            if (scoped.Rules.Match(local, isDirectory) is { } ignored)
            {
                return ignored;
            }
        }

        return false;
    }

    /// <summary>
    /// Tells whether a file, or a directory above it, is left out by the filter or by the <c>.gitignore</c> files.
    /// </summary>
    /// <remarks>
    /// For a path that is only known by name, such as the one a change of the file system reports: the path is taken for a
    /// file, so a pattern that describes directories only does not leave it out. The answer errs towards "included".
    /// </remarks>
    /// <param name="relativePath">The path relative to the root, with <c>/</c> separators.</param>
    /// <returns><see langword="true"/> when the path is surely left out.</returns>
    public bool IsExcludedFile(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var segments = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length - 1; i++)
        {
            if (_filter.IsDirectoryExcluded(segments[i]) || IsIgnored(string.Join('/', segments, 0, i + 1), true))
            {
                return true;
            }
        }

        return segments.Length > 0 && (_filter.IsFileExcluded(segments[^1]) || IsIgnored(string.Join('/', segments), false));
    }

    /// <summary>
    /// Gets the directory of a relative path.
    /// </summary>
    /// <param name="relativePath">The path relative to the root, with <c>/</c> separators.</param>
    /// <returns>The directory relative to the root; empty for an entry of the root.</returns>
    public static string ParentOf(string relativePath)
    {
        var slash = relativePath.LastIndexOf('/');
        return slash < 0 ? string.Empty : relativePath[..slash];
    }

    /// <summary>
    /// Gets the rules that apply to the entries of a directory, reading its <c>.gitignore</c> and those above it once.
    /// </summary>
    /// <param name="relativeDirectory">The directory relative to the root; empty for the root.</param>
    /// <returns>The rules, outermost first.</returns>
    private IReadOnlyList<ScopedRules> RulesOf(string relativeDirectory)
    {
        if (_byDirectory.TryGetValue(relativeDirectory, out var known))
        {
            return known;
        }

        var parents = relativeDirectory.Length == 0 ? _none : RulesOf(ParentOf(relativeDirectory));
        var rules = Extend(parents, relativeDirectory);
        _byDirectory[relativeDirectory] = rules;
        return rules;
    }

    /// <summary>
    /// Adds the <c>.gitignore</c> of a directory to the rules that apply above it.
    /// </summary>
    /// <param name="parents">The rules of the parent directories, outermost first.</param>
    /// <param name="relativeDirectory">The directory relative to the root; empty for the root.</param>
    /// <returns>The rules that apply to the entries of the directory.</returns>
    private IReadOnlyList<ScopedRules> Extend(IReadOnlyList<ScopedRules> parents, string relativeDirectory)
    {
        if (!_filter.RespectGitIgnore)
        {
            return parents;
        }

        var file = Path.Combine(_rulesRoot, relativeDirectory.Replace('/', Path.DirectorySeparatorChar), ".gitignore");
        if (!File.Exists(file))
        {
            return parents;
        }

        var rules = GitIgnoreRules.Parse(File.ReadAllText(file), _filter.GitIgnoreIgnoreCase);
        return rules.IsEmpty ? parents : parents.Append(new ScopedRules(relativeDirectory, rules)).ToArray();
    }

    /// <summary>
    /// The rules of one <c>.gitignore</c> file and the directory they are relative to.
    /// </summary>
    /// <param name="Directory">The directory of the file relative to the root; empty for the root.</param>
    /// <param name="Rules">The rules.</param>
    private sealed record ScopedRules(string Directory, GitIgnoreRules Rules);
}
