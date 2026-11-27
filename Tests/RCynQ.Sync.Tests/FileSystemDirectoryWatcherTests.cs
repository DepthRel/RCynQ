using System.Collections.Concurrent;
using FluentAssertions;
using RCynQ.Sync.Tests.Fixtures;
using RCynQ.Sync.Watching;

namespace RCynQ.Sync.Tests;

/// <summary>
/// Integration tests of <see cref="FileSystemDirectoryWatcher"/> on the real file system of the platform.
/// </summary>
public sealed class FileSystemDirectoryWatcherTests : IDisposable
{
    /// <summary>The fixture whose working tree of the Origin is watched.</summary>
    private readonly SyncFixture _fixture = new();

    /// <summary>
    /// Verifies that a file written deep in the tree, both names of a renamed file and a new folder are reported relative
    /// to the watched folder with <c>/</c> separators, and that nothing is reported after the watch stopped.
    /// </summary>
    /// <remarks>
    /// The deep folder exists before the watch starts: on Linux a folder created later is watched a moment after it
    /// appears, so a file written into it at once may go unreported. Its creation is reported, and that alone makes the
    /// node look at the whole tree.
    /// </remarks>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Changes_Are_Reported_Relative_To_The_Folder()
    {
        Directory.CreateDirectory(Path.Combine(_fixture.OriginWork, "src", "deep"));
        var seen = new ConcurrentQueue<string?>();
        var watch = new FileSystemDirectoryWatcher(_fixture.OriginWork);
        watch.Changed += seen.Enqueue;

        SyncFixture.Write(_fixture.OriginWork, "src/deep/a.cs", "code");
        File.Move(Path.Combine(_fixture.OriginWork, "b.txt"), Path.Combine(_fixture.OriginWork, "c.txt"));
        Directory.CreateDirectory(Path.Combine(_fixture.OriginWork, "fresh"));

        var all = new[] { "src/deep/a.cs", "b.txt", "c.txt", "fresh" };
        (await UntilAsync(() => all.All(seen.Contains))).Should().BeTrue(string.Join(", ", seen));
        watch.IsBroken.Should().BeFalse();

        watch.Dispose();
        seen.Clear();
        SyncFixture.Write(_fixture.OriginWork, "after.txt", "x");
        await Task.Delay(200);
        seen.Should().BeEmpty();
    }

    /// <summary>
    /// Deletes the fixture.
    /// </summary>
    public void Dispose() => _fixture.Dispose();

    /// <summary>
    /// Waits until a condition holds, at most half a minute: the system reports changes on its own thread, late when the
    /// machine is busy.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <returns><see langword="true"/> when it held in time.</returns>
    private static async Task<bool> UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        return condition();
    }
}
