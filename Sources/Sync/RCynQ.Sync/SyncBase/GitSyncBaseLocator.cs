using RCynQ.Core.Config;
using RCynQ.Core.Enums;
using RCynQ.Git.Repository;
using RCynQ.Localization;
using RCynQ.Sync.GitChannel;

namespace RCynQ.Sync.SyncBase;

/// <summary>
/// Default <see cref="IGitSyncBaseLocator"/>: the commit both nodes are known to have.
/// </summary>
/// <remarks>
/// <para>
/// On Origin it is <c>HEAD</c>: what Origin shares with Workstation is its own repository, and Workstation gets every commit of it by Pull.
/// </para>
/// <para>
/// On Workstation it is the common ancestor of <c>HEAD</c> and <c>refs/remotes/rcynq/&lt;current branch&gt;</c>: the newest commit of
/// Origin that the working tree is built on. Not the tracking ref itself: a Fetch moves the tracking ref without touching the working
/// tree, and comparing the tree against a newer commit of Origin would offer to send the reverse of Origin's new commits.
/// </para>
/// <para>
/// When the branch has commits right on top of the commit of Origin, those are delivered as commits: the changes of the working
/// tree are then counted from <c>HEAD</c> (<see cref="GitSyncBaseTarget.ChangesSince"/>), while the base stays what Origin has.
/// </para>
/// </remarks>
public sealed class GitSyncBaseLocator : IGitSyncBaseLocator
{
    /// <summary>The local node.</summary>
    private readonly NodeConfig _node;

    /// <summary>The repository service.</summary>
    private readonly IGitRepositoryService _git;

    /// <summary>The localizer of the messages.</summary>
    private readonly ILocalizer _localizer;

    /// <summary>Renames the remote-tracking namespace of an earlier version, or <see langword="null"/>.</summary>
    private readonly LegacyRemoteMigration? _legacyRemote;

    /// <summary>Tells which repository the node works with now.</summary>
    private readonly IActiveRepository _repository;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitSyncBaseLocator"/> class.
    /// </summary>
    /// <param name="localizer">The localizer of the messages.</param>
    /// <param name="node">The local node.</param>
    /// <param name="git">The repository service.</param>
    /// <param name="legacyRemote">Renames the remote-tracking namespace of an earlier version; <see langword="null"/> leaves it alone.</param>
    /// <param name="repository">Tells which repository the node works with now; <see langword="null"/> for the one the node started with.</param>
    public GitSyncBaseLocator(ILocalizer localizer, NodeConfig node, IGitRepositoryService git, LegacyRemoteMigration? legacyRemote = null, IActiveRepository? repository = null)
    {
        _localizer = localizer ?? throw new ArgumentNullException(nameof(localizer));
        _node = node;
        _git = git;
        _legacyRemote = legacyRemote;
        _repository = repository ?? FixedRepository.FromNode(node);
    }

    /// <inheritdoc />
    public async Task<GitSyncBaseTarget> LocateAsync(CancellationToken cancellationToken = default)
    {
        var workdir = _repository.Current?.Path;
        var isWorkstation = _node.Role == NodeRole.Workstation;
        if (workdir is null)
        {
            return new GitSyncBaseTarget(false, null, null, _localizer.Get(isWorkstation ? "SyncBase.Workstation.NoRepository" : "SyncBase.Origin.NoRepository"));
        }

        // Runs on every look at the working tree: the usual case, a repository with a commit, is read with one command.
        string head;
        string? branch;
        if (await _git.TryReadHeadAsync(workdir, cancellationToken) is { } state)
        {
            head = state.Commit;
            branch = state.Branch;
        }
        else
        {
            if (!await _git.IsWorkTreeAsync(workdir, cancellationToken))
            {
                return new GitSyncBaseTarget(false, null, null, _localizer.Get(isWorkstation ? "SyncBase.Workstation.NoRepository" : "SyncBase.Origin.NoRepository"));
            }

            if (await _git.GetHeadCommitAsync(workdir, cancellationToken) is not { } commit)
            {
                return new GitSyncBaseTarget(true, null, null, _localizer.Get(isWorkstation ? "SyncBase.Workstation.NoCommits" : "SyncBase.Origin.NoCommits"));
            }

            head = commit;
            branch = await _git.GetCurrentBranchAsync(workdir, cancellationToken);
        }

        if (!isWorkstation)
        {
            return new GitSyncBaseTarget(true, branch, head, null);
        }

        if (branch is null)
        {
            return new GitSyncBaseTarget(true, null, null, _localizer.Get("SyncBase.Workstation.Detached"));
        }

        if (_legacyRemote is not null)
        {
            await _legacyRemote.EnsureAsync(workdir, cancellationToken);
        }

        // Runs on every status refresh, so only the two lookups it needs: no divergence counting.
        var tracking = $"refs/remotes/{GitChannelService.REMOTE_NAME}/{branch}";
        var originCommit = await _git.ResolveCommitAsync(workdir, tracking, cancellationToken);
        if (originCommit is null)
        {
            return new GitSyncBaseTarget(true, branch, null, _localizer.Format("SyncBase.Workstation.NotFetched", branch));
        }

        // Against the commit just resolved, not the name: a fetch does not wait for the working tree and may move the ref.
        var common = await _git.GetMergeBaseAsync(workdir, head, originCommit, cancellationToken);
        if (common is null)
        {
            return new GitSyncBaseTarget(true, branch, null, _localizer.Format("SyncBase.Workstation.Unrelated", branch));
        }

        // Commits right on top of the commit of the Origin are delivered as commits, so what is changed counts from HEAD;
        // the commits of a branch that diverged cannot go that way and stay among the files to send.
        return new GitSyncBaseTarget(true, branch, common, null, common == originCommit && head != common ? head : null);
    }
}
