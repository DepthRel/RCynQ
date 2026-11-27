using FluentAssertions;
using NSubstitute;
using RCynQ.Core.Api;
using RCynQ.Core.Diagnostics;
using RCynQ.Core.Enums;
using RCynQ.Core.Events;
using RCynQ.Core.State;
using RCynQ.UI.Enums;
using RCynQ.UI.Services.Api;
using RCynQ.UI.Services.Dialogs;
using RCynQ.UI.Services.Events;
using RCynQ.UI.Services.Hosting;
using RCynQ.UI.Tests.Support;
using RCynQ.UI.ViewModels;
using RCynQ.UI.ViewModels.Navigation;
using RCynQ.UI.ViewModels.Pages;
using RCynQ.UI.ViewModels.Setup;

namespace RCynQ.UI.Tests.ViewModels;

/// <summary>
/// Tests of <see cref="MainViewModel"/>: service start, setup, role adaptation and routing of live hub events.
/// </summary>
public sealed class MainViewModelTests : IDisposable
{
    /// <summary>The API substitute.</summary>
    private readonly IServiceApiClient _api = Substitute.For<IServiceApiClient>();

    /// <summary>The event stream substitute.</summary>
    private readonly INodeEventStream _events = Substitute.For<INodeEventStream>();

    /// <summary>The service controller substitute.</summary>
    private readonly IServiceController _controller = Substitute.For<IServiceController>();

    /// <summary>The temporary directory.</summary>
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rcynq-main-tests", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>The configuration file.</summary>
    private readonly string _configPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainViewModelTests"/> class.
    /// </summary>
    public MainViewModelTests()
    {
        _configPath = Path.Combine(_root, "syncbridge.json");
        File.WriteAllText(_configPath, """{ "SyncBridge": { "NodeId": "node-1", "Role": "Relay" } }""");
        _controller.ConfigPath.Returns(_configPath);
        _controller.EnsureRunningAsync(Arg.Any<CancellationToken>()).Returns(new ServiceStartResult(ServiceStartOutcome.AlreadyRunning, "running"));
    }

    /// <summary>
    /// Verifies that a Relay hides synchronization and branches and selects the overview.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Relay_Hides_Sync_And_Branches()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Relay));
        var main = Create();

        await main.InitializeAsync();

        main.IsSetupVisible.Should().BeFalse();
        main.Tabs.Single(tab => tab.Key == TabKey.Sync).IsAvailable.Should().BeFalse();
        main.Tabs.Single(tab => tab.Key == TabKey.Branches).IsAvailable.Should().BeFalse();
        main.SelectedTab!.Key.Should().Be(TabKey.Overview);
        main.CurrentPage.Should().BeSameAs(main.Overview);
        await _controller.Received(1).EnsureRunningAsync(Arg.Any<CancellationToken>());
        await _events.Received(1).ConnectAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Verifies that the start waits for the data of the page on screen, so the window never opens on an empty overview,
    /// and that the page is asked for its data only once.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Start_Waits_For_The_Overview_Data()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        _api.GetLinksAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<LinkDto>());
        _api.GetLinkStatusAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<LinkState>());
        var summary = new TaskCompletionSource<NodeSyncStatus>();
        _api.GetStateSummaryAsync(Arg.Any<CancellationToken>()).Returns(summary.Task);
        var main = Create();

        var start = main.InitializeAsync();
        await Task.Yield();
        start.IsCompleted.Should().BeFalse("the overview still waits for its data");

        summary.SetResult(TestData.Status());
        await start;

        main.CurrentPage.Should().BeSameAs(main.Overview);
        main.Overview.NodeName.Should().Contain("node-1");
        await _api.Received(1).GetStateSummaryAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Verifies that the start does not wait for the check of the links, which goes over the network: the overview shows
    /// the links at once and their state when the check answers.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Start_Does_Not_Wait_For_The_Check_Of_The_Links()
    {
        var link = TestData.Link("relay", "relay-1", NodeRole.Relay, "203.0.113.4");
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        _api.GetStateSummaryAsync(Arg.Any<CancellationToken>()).Returns(TestData.Status());
        _api.GetLinksAsync(Arg.Any<CancellationToken>()).Returns(new[] { link });
        var check = new TaskCompletionSource<IReadOnlyList<LinkState>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _api.GetLinkStatusAsync(Arg.Any<CancellationToken>()).Returns(check.Task);
        var main = Create();

        var start = main.InitializeAsync();
        (await Task.WhenAny(start, Task.Delay(TimeSpan.FromSeconds(10)))).Should().BeSameAs(start, "the start does not wait for the network");
        main.Overview.Links.Should().ContainSingle().Which.IsOnline.Should().BeFalse("the check has not answered yet");

        check.SetResult(new[] { TestData.State(link, LinkStatus.Ready) });

        (await WaitUntilAsync(() => main.Overview.Links.Single().IsOnline)).Should().BeTrue("the state is shown when the check answers");
    }

    /// <summary>
    /// Verifies that the window listens to the live events before the first page asks for its data, so what the service
    /// tells meanwhile (the end of the look at the working tree, the state of a link) is not lost.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Start_Listens_To_Events_Before_The_First_Page_Loads()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        var listening = false;
        _api.GetStateSummaryAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            listening = _events.ReceivedCalls().Any(call => call.GetMethodInfo().Name == nameof(INodeEventStream.ConnectAsync));
            return Task.FromResult(TestData.Status());
        });
        var main = Create();

        await main.InitializeAsync();

        listening.Should().BeTrue("the events were connected before the overview asked for its data");
    }

    /// <summary>
    /// Verifies that the overview of the start, made before the node looked at its working tree, shows no missing sync
    /// base, and that the end of the look brings the full summary.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task End_Of_The_Look_At_The_Working_Tree_Completes_The_Overview()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        _api.GetStateSummaryAsync(Arg.Any<CancellationToken>()).Returns(
            TestData.Status() with { SyncBase = SyncBaseStatus.NotChecked, IsPreliminary = true },
            TestData.Status() with { SyncBase = SyncBaseStatus.NotReady("no commit", canCreateManual: false) });
        var main = Create();
        await main.InitializeAsync();
        main.Overview.Problems.Should().BeEmpty("the sync base has not been looked at yet");

        _events.StateCaptured += Raise.Event<EventHandler<StateCapturedEvent>>(new object(), new StateCapturedEvent(DateTimeOffset.UtcNow));

        (await WaitUntilAsync(() => main.Overview.Problems.Count > 0)).Should().BeTrue("the full summary tells the sync base is missing");
        await _api.Received(2).GetStateSummaryAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Verifies that a look the node made by itself (it watches the working tree) shows the changed files on the
    /// Synchronization tab from the captured state, without asking the node to look again: that look would be told as
    /// captured too, and the tab would ask forever. Another tab in view leaves the reading until the tab is opened.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task A_Captured_State_Shows_The_Changes_Without_Another_Look()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        _api.GetStateAsync(Arg.Any<CancellationToken>()).Returns(TestData.Status());
        _api.GetStateSummaryAsync(Arg.Any<CancellationToken>()).Returns(TestData.Status());
        _api.GetUnsentCommitsAsync(Arg.Any<CancellationToken>()).Returns(TestData.UnsentCommits());
        var main = Create();
        await main.InitializeAsync();
        main.SelectedTab = main.Tabs.Single(tab => tab.Key == TabKey.Sync);
        await main.Sync.EnsureLoadedAsync();
        _api.ClearReceivedCalls();

        RaiseStateCaptured();

        (await WaitUntilAsync(() => SummaryRequests() > 0)).Should().BeTrue("the tab on screen reads the captured state");
        await main.Sync.EnsureLoadedAsync();
        await _api.DidNotReceive().GetStateAsync(Arg.Any<CancellationToken>());

        main.SelectedTab = main.Tabs.Single(tab => tab.Key == TabKey.Overview);
        await main.Sync.EnsureLoadedAsync();
        _api.ClearReceivedCalls();

        RaiseStateCaptured();
        (await WaitUntilAsync(() => !main.Sync.IsCurrent)).Should().BeTrue("the tab out of view is marked as outdated");
        await _api.DidNotReceive().GetStateAsync(Arg.Any<CancellationToken>());

        await main.Sync.EnsureLoadedAsync();
        await _api.Received(1).GetStateAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Tells the view model that the node has looked at its working tree.
    /// </summary>
    private void RaiseStateCaptured()
        => _events.StateCaptured += Raise.Event<EventHandler<StateCapturedEvent>>(new object(), new StateCapturedEvent(DateTimeOffset.UtcNow));

    /// <summary>
    /// Counts the requests of the summary of the state since the calls were last cleared.
    /// </summary>
    /// <returns>The number of requests.</returns>
    private int SummaryRequests()
        => _api.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IServiceApiClient.GetStateSummaryAsync));

    /// <summary>
    /// Verifies that without a configuration file the setup is shown and no service is started.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Missing_Config_Shows_Setup()
    {
        File.Delete(_configPath);
        var main = Create();

        await main.InitializeAsync();

        main.IsSetupVisible.Should().BeTrue();
        main.Setup.NodeId.Should().NotBeNullOrEmpty();
        await _controller.DidNotReceive().EnsureRunningAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// Verifies that a configuration rejected by the service opens the setup with the service message.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Rejected_Config_Shows_Setup_With_Error()
    {
        _controller.EnsureRunningAsync(Arg.Any<CancellationToken>()).Returns(new ServiceStartResult(ServiceStartOutcome.Failed, "Invalid configuration: Chain[0] ...", 2));
        var main = Create();

        await main.InitializeAsync();

        main.IsSetupVisible.Should().BeTrue();
        main.Setup.Error.Should().Contain("Chain[0]");
        main.Setup.NodeId.Should().Be("node-1");
        main.Setup.SelectedRole.Should().Be(NodeRole.Relay);
    }

    /// <summary>
    /// Verifies that completing the setup starts the service and shows the tabs.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Completed_Setup_Starts_Service()
    {
        File.Delete(_configPath);
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Relay));
        var main = Create();
        await main.InitializeAsync();

        main.Setup.SelectedRole = NodeRole.Relay;
        await main.Setup.SaveCommand.ExecuteAsync(null);

        await Eventually.WaitUntilAsync(() => !main.IsSetupVisible && main.SelectedTab is not null);
        File.Exists(_configPath).Should().BeTrue();
        await _controller.Received(1).EnsureRunningAsync(Arg.Any<CancellationToken>());
        main.Tabs.Single(tab => tab.Key == TabKey.Sync).IsAvailable.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that the page area shows the start in progress while the service starts after the setup, and stops
    /// showing it once the configuration has been read.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Service_Start_After_Setup_Is_Shown_As_Starting()
    {
        File.Delete(_configPath);
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Relay));
        var start = new TaskCompletionSource<ServiceStartResult>();
        _controller.EnsureRunningAsync(Arg.Any<CancellationToken>()).Returns(start.Task);
        var main = Create();
        await main.InitializeAsync();

        main.Setup.SelectedRole = NodeRole.Relay;
        await main.Setup.SaveCommand.ExecuteAsync(null);

        await Eventually.WaitUntilAsync(() => !main.IsSetupVisible && main.IsStarting);
        start.SetResult(new ServiceStartResult(ServiceStartOutcome.Started, "started"));
        await Eventually.WaitUntilAsync(() => main.SelectedTab is not null);
        main.IsStarting.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that a configuration rejected at the start does not leave the start shown as in progress.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Rejected_Config_Ends_Starting()
    {
        _controller.EnsureRunningAsync(Arg.Any<CancellationToken>()).Returns(new ServiceStartResult(ServiceStartOutcome.Failed, "Invalid configuration: Chain[0] ...", 2));
        var main = Create();

        await main.InitializeAsync();

        main.IsSetupVisible.Should().BeTrue();
        main.IsStarting.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that saving a new role restarts the service and adapts the tabs to the new role.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Role_Change_Restarts_Service()
    {
        var role = NodeRole.Workstation;
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(_ => TestData.Config(role));
        _api.SetRoleAsync(Arg.Any<SetRoleRequest>(), Arg.Any<CancellationToken>()).Returns(new RoleChangeResult(true, true, "saved"));
        _controller.RestartAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            role = NodeRole.Relay;
            return new ServiceStartResult(ServiceStartOutcome.Started, "restarted");
        });
        var main = Create();
        await main.InitializeAsync();
        main.Tabs.Single(tab => tab.Key == TabKey.Sync).IsAvailable.Should().BeTrue();

        main.RoleAndNodes.SelectedRole = NodeRole.Relay;
        await main.RoleAndNodes.ApplyRoleCommand.ExecuteAsync(null);

        await Eventually.WaitUntilAsync(() => !main.Tabs.Single(tab => tab.Key == TabKey.Sync).IsAvailable);
        await _controller.Received(1).RestartAsync(Arg.Any<CancellationToken>());
        await Eventually.WaitUntilAsync(() => main.RoleAndNodes.InfoMessage == "Роль применена: сервис перезапущен.");
    }

    /// <summary>
    /// Verifies that a failed link event updates the tunnel page and marks the tab.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Link_Event_Updates_Pages_And_Marks_Tunnel()
    {
        var link = TestData.Link("relay", "relay-1", NodeRole.Relay, "203.0.113.4");
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        _api.GetLinksAsync(Arg.Any<CancellationToken>()).Returns(new[] { link });
        _api.GetLinkStatusAsync(Arg.Any<CancellationToken>()).Returns(new[] { TestData.State(link, LinkStatus.Ready) });
        var main = Create();
        await main.InitializeAsync();
        await main.Tunnel.RefreshAsync();

        _events.LinkStateChanged += Raise.Event<EventHandler<LinkStateChangedEvent>>(new object(), new LinkStateChangedEvent(TestData.State(link, LinkStatus.Failed)));

        main.Tunnel.Links.Single().IsOffline.Should().BeTrue();
        main.Tabs.Single(tab => tab.Key == TabKey.Tunnel).HasAttention.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that failed diagnostics are routed to the diagnostics page and the overview problems.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Diagnostics_Event_Is_Routed()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Origin));
        var main = Create();
        await main.InitializeAsync();

        var run = new DiagnosticsEvent(NodeRole.Origin, new[] { new DiagnosticResult("GitInstalled", false, "git not found", "install git") }, DateTimeOffset.UtcNow);
        _events.DiagnosticsCompleted += Raise.Event<EventHandler<DiagnosticsEvent>>(new object(), run);

        main.Diagnostics.Results.Should().ContainSingle().Which.CanFix.Should().BeFalse();
        main.Overview.Problems.Should().Contain(problem => problem.Target == TabKey.Diagnostics);
        main.Tabs.Single(tab => tab.Key == TabKey.Diagnostics).HasAttention.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that selecting a tab clears its attention mark.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Selecting_Tab_Clears_Attention()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(TestData.Config(NodeRole.Workstation));
        var main = Create();
        await main.InitializeAsync();
        var diagnostics = main.Tabs.Single(tab => tab.Key == TabKey.Diagnostics);
        diagnostics.HasAttention = true;

        main.SelectTabCommand.Execute(diagnostics);

        main.SelectedTab.Should().BeSameAs(diagnostics);
        diagnostics.IsSelected.Should().BeTrue();
        diagnostics.HasAttention.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that refreshing retries initialization when the service was down at startup.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Refresh_Retries_Initialization_After_Startup_Failure()
    {
        _api.GetConfigAsync(Arg.Any<CancellationToken>()).Returns(
            _ => Task.FromException<NodeConfigurationDto>(new HttpRequestException("service down")),
            _ => Task.FromResult(TestData.Config(NodeRole.Relay)));
        var main = Create();

        await main.InitializeAsync();
        main.ConnectionText.Should().Contain("service down");
        await _events.DidNotReceive().ConnectAsync(Arg.Any<CancellationToken>());

        await main.RefreshCommand.ExecuteAsync(null);

        main.NodeTitle.Should().Contain("Relay");
        main.Tabs.Single(tab => tab.Key == TabKey.Sync).IsAvailable.Should().BeFalse();
        await _events.Received(1).ConnectAsync(Arg.Any<CancellationToken>());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    /// <summary>
    /// Waits until a condition holds, for a work that goes on in the background.
    /// </summary>
    /// <param name="condition">The condition.</param>
    /// <returns><see langword="true"/> when the condition held within ten seconds.</returns>
    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        const int ATTEMPTS = 200;

        for (var attempt = 0; attempt < ATTEMPTS && !condition(); attempt++)
        {
            await Task.Delay(50);
        }

        return condition();
    }

    /// <summary>
    /// Creates the view model under test.
    /// </summary>
    /// <returns>The view model.</returns>
    private MainViewModel Create()
    {
        var dialogs = Substitute.For<IDialogService>();
        return new MainViewModel(
            TestTexts.Russian,
            _api,
            _events,
            new ImmediateUiDispatcher(),
            new RoleAdapter(),
            _controller,
            new SetupViewModel(TestTexts.Russian, _configPath, dialogs),
            new OverviewViewModel(TestTexts.Russian, _api),
            new RoleAndNodesViewModel(TestTexts.Russian, _api, dialogs),
            new SyncViewModel(TestTexts.Russian, _api, dialogs),
            new TunnelViewModel(TestTexts.Russian, _api),
            new DiagnosticsViewModel(TestTexts.Russian, _api, dialogs),
            new BranchViewModel(TestTexts.Russian, _api, dialogs),
            new LogsViewModel(TestTexts.Russian, _api, dialogs),
            new SettingsViewModel(TestTexts.Russian, new LanguageViewModel(TestTexts.Russian, new FakeLanguageService()), _api, dialogs));
    }
}
