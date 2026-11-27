using FluentAssertions;
using RCynQ.Core.Config;
using RCynQ.Core.Data.Storage;
using RCynQ.Git.Manifest;
using RCynQ.Sync.Paths;
using RCynQ.Sync.Tests.Fakes;
using RCynQ.Sync.Tests.Fixtures;
using RCynQ.Sync.Watching;

namespace RCynQ.Sync.Tests;

/// <summary>
/// Tests of <see cref="WorkingTreeWatcher"/>: a batch of changes is told once the tree rested, changes that do not count
/// are not told, and the watch follows the repository the node works with.
/// </summary>
public sealed class WorkingTreeWatcherTests : IDisposable
{
    /// <summary>The fixture whose folders are watched.</summary>
    private readonly SyncFixture _fixture = new();

    /// <summary>The clock of the waits.</summary>
    private readonly ManualTimers _time = new();

    /// <summary>Starts the fake watches.</summary>
    private readonly FakeWatchers _watchers = new();

    /// <summary>The repository the node works with; the tests switch it.</summary>
    private readonly SwitchableRepository _repository;

    /// <summary>The watcher under test.</summary>
    private readonly WorkingTreeWatcher _watcher;

    /// <summary>Stops the waits of a test that failed.</summary>
    private readonly CancellationTokenSource _stop = new(TimeSpan.FromSeconds(30));

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkingTreeWatcherTests"/> class: the node works with the working tree
    /// of the Origin, which ignores <c>bin/</c>.
    /// </summary>
    public WorkingTreeWatcherTests()
    {
        SyncFixture.Write(_fixture.OriginWork, ".gitignore", "bin/\n");
        _repository = new SwitchableRepository(_fixture.OriginWork);
        var appData = new AppDataFactory(AppDataPaths.FromRoot(Path.Combine(_fixture.Root, "watch-data")));
        var paths = new SyncPaths(TestTexts.English, appData, _fixture.OriginNode, _repository);
        _watcher = new WorkingTreeWatcher(paths, appData, new SnapshotFilter(), _watchers, _time);
    }

    /// <summary>
    /// Verifies that a change is told only after the tree rested for the quiet period, and that a further change within it
    /// holds the batch back.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task A_Batch_Of_Changes_Is_Told_Once_The_Tree_Rested()
    {
        var wait = _watcher.WaitForChangesAsync(_stop.Token);
        await UntilAsync(() => _watchers.Current is not null && Rechecking());
        _watchers.Current!.Directory.Should().Be(_fixture.OriginWork);

        _watchers.Current.Raise("src/a.cs");
        await UntilAsync(Resting);
        _watchers.Current.Raise("src/b.cs");
        _time.Advance(WorkingTreeWatcher.QuietPeriod);
        await UntilAsync(Resting);
        wait.IsCompleted.Should().BeFalse("a change came within the quiet period");

        _time.Advance(WorkingTreeWatcher.QuietPeriod);
        await wait.WaitAsync(_stop.Token);
    }

    /// <summary>
    /// Verifies that changes of ignored files and of the inner files of Git are not told, and a new commit is.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Changes_That_Do_Not_Count_Are_Not_Told()
    {
        var wait = _watcher.WaitForChangesAsync(_stop.Token);
        await UntilAsync(() => _watchers.Current is not null && Rechecking());

        _watchers.Current!.Raise("bin/Debug/app.dll");
        _watchers.Current.Raise(".git/index");
        _time.Advance(WorkingTreeWatcher.RecheckPeriod);
        await UntilAsync(Rechecking);
        wait.IsCompleted.Should().BeFalse();

        _watchers.Current.Raise(".git/refs/heads/main");
        await UntilAsync(Resting);
        _time.Advance(WorkingTreeWatcher.QuietPeriod);
        await wait.WaitAsync(_stop.Token);
    }

    /// <summary>
    /// Verifies that changes that keep coming (a long build) are told after the longest delay anyway.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Changes_That_Keep_Coming_Are_Told_After_The_Longest_Delay()
    {
        var wait = _watcher.WaitForChangesAsync(_stop.Token);
        await UntilAsync(() => _watchers.Current is not null && Rechecking());
        _watchers.Current!.Raise("src/a.cs");

        var waited = TimeSpan.Zero;
        while (!wait.IsCompleted)
        {
            await UntilAsync(() => wait.IsCompleted || Resting());
            _watchers.Current.Raise("src/a.cs");
            _time.Advance(WorkingTreeWatcher.QuietPeriod);
            waited += WorkingTreeWatcher.QuietPeriod;
            await UntilAsync(() => wait.IsCompleted || Resting());
        }

        await wait;
        waited.Should().Be(WorkingTreeWatcher.LongestDelay);
    }

    /// <summary>
    /// Verifies that the watch moves to the repository the node switched to, and that a watch that broke is made again and
    /// tells the changes it may have missed.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task The_Watch_Follows_The_Repository_And_Is_Made_Again_When_It_Broke()
    {
        var wait = _watcher.WaitForChangesAsync(_stop.Token);
        await UntilAsync(() => _watchers.Current is not null && Rechecking());
        var first = _watchers.Current!;

        _repository.Path = _fixture.WorkstationWork;
        _time.Advance(WorkingTreeWatcher.RecheckPeriod);
        await UntilAsync(() => _watchers.Current != first && Rechecking());
        first.IsDisposed.Should().BeTrue();
        _watchers.Current!.Directory.Should().Be(_fixture.WorkstationWork);
        _watcher.Watched.Should().Be(_fixture.WorkstationWork);
        wait.IsCompleted.Should().BeFalse("whoever switched the repository looks at it");

        var second = _watchers.Current;
        second.Break();
        _time.Advance(WorkingTreeWatcher.RecheckPeriod);
        await UntilAsync(() => _watchers.Current != second && Resting());
        second.IsDisposed.Should().BeTrue();
        _time.Advance(WorkingTreeWatcher.QuietPeriod);
        await wait.WaitAsync(_stop.Token);
    }

    /// <summary>
    /// Verifies that a tree that cannot be watched is told once, tried again at every recheck, and watched once it can be.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task A_Tree_That_Cannot_Be_Watched_Is_Told_Once_And_Tried_Again()
    {
        var failures = new List<string>();
        _watcher.WatchFailed += (workdir, _) => failures.Add(workdir);
        _watchers.Failure = new IOException("The configured user limit on the number of inotify watches was reached.");

        var wait = _watcher.WaitForChangesAsync(_stop.Token);
        await UntilAsync(() => _watchers.Attempts == 1 && Rechecking());
        _time.Advance(WorkingTreeWatcher.RecheckPeriod);
        await UntilAsync(() => _watchers.Attempts == 2 && Rechecking());
        failures.Should().Equal(_fixture.OriginWork);
        _watcher.Watched.Should().BeNull();

        _watchers.Failure = null;
        _time.Advance(WorkingTreeWatcher.RecheckPeriod);
        await UntilAsync(() => _watchers.Current is not null && Rechecking());
        _watcher.Watched.Should().Be(_fixture.OriginWork);
        wait.IsCompleted.Should().BeFalse();
    }

    /// <summary>
    /// Stops the waits and deletes the fixture.
    /// </summary>
    public void Dispose()
    {
        _stop.Cancel();
        _watcher.Dispose();
        _stop.Dispose();
        _fixture.Dispose();
    }

    /// <summary>
    /// Tells whether the watcher waits for a change until its next recheck.
    /// </summary>
    /// <returns><see langword="true"/> while it waits.</returns>
    private bool Rechecking() => _time.IsDueIn(WorkingTreeWatcher.RecheckPeriod);

    /// <summary>
    /// Tells whether the watcher waits for the tree to rest.
    /// </summary>
    /// <returns><see langword="true"/> while it waits.</returns>
    private bool Resting() => _time.IsDueIn(WorkingTreeWatcher.QuietPeriod);

    /// <summary>
    /// Waits until a condition holds; the watcher moves on its own threads.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <returns>A task that completes when the condition holds.</returns>
    private async Task UntilAsync(Func<bool> condition)
    {
        while (!condition())
        {
            _stop.Token.ThrowIfCancellationRequested();
            await Task.Delay(5);
        }
    }

    /// <summary>
    /// A repository whose folder the test changes.
    /// </summary>
    private sealed class SwitchableRepository : IActiveRepository
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SwitchableRepository"/> class.
        /// </summary>
        /// <param name="path">The folder of the repository.</param>
        public SwitchableRepository(string path) => Path = path;

        /// <summary>Gets or sets the folder of the repository.</summary>
        public string Path { get; set; }

        /// <inheritdoc />
        public RepositoryEntry? Current => new(RepositoryEntry.DefaultId, "repo", Path);

        /// <inheritdoc />
        public IReadOnlyList<RepositoryEntry> Entries => new[] { Current! };
    }

    /// <summary>
    /// Starts fake watches, or fails as the system would.
    /// </summary>
    private sealed class FakeWatchers : IDirectoryWatcherFactory
    {
        /// <summary>Gets the last watch started, or <see langword="null"/>.</summary>
        public FakeWatch? Current { get; private set; }

        /// <summary>Gets or sets the failure of the next watches, or <see langword="null"/> to start them.</summary>
        public Exception? Failure { get; set; }

        /// <summary>Gets the number of watches asked for.</summary>
        public int Attempts { get; private set; }

        /// <inheritdoc />
        public IDirectoryWatcher Watch(string directory)
        {
            Attempts++;
            if (Failure is { } failure)
            {
                throw failure;
            }

            return Current = new FakeWatch(directory);
        }
    }

    /// <summary>
    /// A watch whose changes the test reports.
    /// </summary>
    private sealed class FakeWatch : IDirectoryWatcher
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="FakeWatch"/> class.
        /// </summary>
        /// <param name="directory">The watched directory.</param>
        public FakeWatch(string directory) => Directory = directory;

        /// <inheritdoc />
        public event Action<string?>? Changed;

        /// <summary>Gets the watched directory.</summary>
        public string Directory { get; }

        /// <inheritdoc />
        public bool IsBroken { get; private set; }

        /// <summary>Gets a value indicating whether the watch was stopped.</summary>
        public bool IsDisposed { get; private set; }

        /// <summary>
        /// Reports a change.
        /// </summary>
        /// <param name="relativePath">The changed path relative to the directory.</param>
        public void Raise(string relativePath) => Changed?.Invoke(relativePath);

        /// <summary>
        /// Breaks the watch, as the system reports when it gives up.
        /// </summary>
        public void Break() => IsBroken = true;

        /// <inheritdoc />
        public void Dispose() => IsDisposed = true;
    }
}
