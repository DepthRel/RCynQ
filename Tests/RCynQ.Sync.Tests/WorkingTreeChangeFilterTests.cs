using FluentAssertions;
using RCynQ.Git.Manifest;
using RCynQ.Sync.Tests.Fixtures;
using RCynQ.Sync.Watching;

namespace RCynQ.Sync.Tests;

/// <summary>
/// Tests of <see cref="WorkingTreeChangeFilter"/>: which changes of a working tree make the node look at it again.
/// </summary>
public sealed class WorkingTreeChangeFilterTests : IDisposable
{
    /// <summary>The fixture whose working tree of the Origin is used.</summary>
    private readonly SyncFixture _fixture = new();

    /// <summary>
    /// Verifies that changes of files a snapshot holds count, and that ignored files and excluded folders do not.
    /// </summary>
    [Fact]
    public void Files_Of_The_Snapshot_Count_And_Ignored_Ones_Do_Not()
    {
        SyncFixture.Write(_fixture.OriginWork, ".gitignore", "bin/\n*.log\n");
        var filter = Create();

        filter.Counts("src/a.cs").Should().BeTrue();
        filter.Counts("a.txt").Should().BeTrue();
        filter.Counts(null).Should().BeTrue("lost changes may be anything");
        filter.Counts("src/bin/Debug/app.dll").Should().BeFalse("a build writes ignored files");
        filter.Counts("trace.log").Should().BeFalse();
        filter.Counts("web/node_modules/x/index.js").Should().BeFalse("the folder is excluded by name");
        filter.Counts(string.Empty).Should().BeFalse("the folder itself changed only its time");
    }

    /// <summary>
    /// Verifies that inside the folder of Git only the branch and the refs count (a commit, a checkout, a fetch), and not
    /// the index, the objects or the files Git locks while it writes.
    /// </summary>
    [Fact]
    public void In_The_Folder_Of_Git_Only_The_Refs_Count()
    {
        var filter = Create();

        filter.Counts(".git/HEAD").Should().BeTrue();
        filter.Counts(".git/refs/heads/main").Should().BeTrue();
        filter.Counts(".git/refs/remotes/rcynq/main").Should().BeTrue();
        filter.Counts(".git/packed-refs").Should().BeTrue();
        filter.Counts(".git").Should().BeFalse();
        filter.Counts(".git/index").Should().BeFalse();
        filter.Counts(".git/index.lock").Should().BeFalse();
        filter.Counts(".git/refs/heads/main.lock").Should().BeFalse();
        filter.Counts(".git/objects/ab/cdef").Should().BeFalse();
        filter.Counts(".git/logs/HEAD").Should().BeFalse();
    }

    /// <summary>
    /// Verifies that a changed <c>.gitignore</c> counts and is read again, so the files it no longer ignores count from then on.
    /// </summary>
    [Fact]
    public void A_Changed_GitIgnore_Counts_And_Is_Read_Again()
    {
        SyncFixture.Write(_fixture.OriginWork, ".gitignore", "dist/\n");
        var filter = Create();
        filter.Counts("dist/bundle.js").Should().BeFalse();

        SyncFixture.Write(_fixture.OriginWork, ".gitignore", "\n");

        filter.Counts(".gitignore").Should().BeTrue();
        filter.Counts("dist/bundle.js").Should().BeTrue("the rule is gone");
    }

    /// <summary>
    /// Verifies that the data of RCynQ kept inside the working tree (a portable installation in it) does not count: every
    /// look writes there, and would make the node look again and again.
    /// </summary>
    [Fact]
    public void Data_Of_RCynQ_Inside_The_Tree_Does_Not_Count()
    {
        var filter = new WorkingTreeChangeFilter(new SnapshotFilter(), _fixture.OriginWork, Path.Combine(_fixture.OriginWork, "tools", "rcynq-data"));

        filter.Counts("tools/rcynq-data/rcynq.db").Should().BeFalse();
        filter.Counts("tools/rcynq-data").Should().BeFalse();
        filter.Counts("tools/rcynq-database.txt").Should().BeTrue("only the folder of the data is left out");
        new WorkingTreeChangeFilter(new SnapshotFilter(), _fixture.OriginWork, _fixture.Root).Counts("a.txt").Should().BeTrue("data outside the tree changes nothing");
    }

    /// <summary>
    /// Deletes the fixture.
    /// </summary>
    public void Dispose() => _fixture.Dispose();

    /// <summary>
    /// Creates the filter of the working tree of the Origin, with the data kept outside it.
    /// </summary>
    /// <returns>The filter.</returns>
    private WorkingTreeChangeFilter Create()
        => new(new SnapshotFilter(new[] { "node_modules" }), _fixture.OriginWork, Path.Combine(_fixture.Root, "origin-data"));
}
