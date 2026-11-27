using FluentAssertions;
using RCynQ.Core.Abstractions.Repositories;
using RCynQ.Core.Config;
using RCynQ.Core.Enums;
using RCynQ.Core.Ids;
using RCynQ.Ssh.Keys.AuthorizedKeys;
using RCynQ.Sync.Configuration;
using RCynQ.Sync.Configuration.Access;
using RCynQ.Sync.Enrollment;
using RCynQ.Sync.Tests.Fakes;

namespace RCynQ.Sync.Tests;

/// <summary>
/// Tests of <see cref="NodeRemovalService"/> together with <see cref="PeerAccessService"/>: a removed node loses what it
/// was given.
/// </summary>
public sealed class NodeRemovalTests : IDisposable
{
    /// <summary>The SSH key of the Workstation.</summary>
    private const string WORKSTATION_KEY = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIOMqqnkVzrm0SdG6UOoqKLsabgH5C9okWi0dh2l9GKJl rcynq:workstation-1";

    /// <summary>The SSH key of the Origin.</summary>
    private const string ORIGIN_KEY = "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIPBzgtLuBSnvmhyPyE/aR3fT7G5Ynge9cP0KZC9vUVUb rcynq:origin-1";

    /// <summary>The temporary directory.</summary>
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rcynq-node-removal", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>The Relay this test plays.</summary>
    private readonly NodeConfig _relay = new(new NodeId("relay-1"), "Relay", NodeRole.Relay, null, null);

    /// <summary>The links and the known nodes of the Relay.</summary>
    private readonly InMemoryChainStore _store = new();

    /// <summary>The secrets of the Relay.</summary>
    private readonly InMemorySecretStore _secrets = new();

    /// <summary>The Workstation, as the Relay knows it.</summary>
    private readonly PeerDescriptor _workstation = Peer("workstation-1", NodeRole.Workstation, "10.8.1.3", WORKSTATION_KEY);

    /// <summary>The Origin, as the Relay knows it.</summary>
    private readonly PeerDescriptor _origin = Peer("origin-1", NodeRole.Origin, "192.168.10.20", ORIGIN_KEY);

    /// <summary>
    /// Regression (reported as critical): the Origin was removed on the Relay, yet the Workstation and the Origin kept
    /// working with each other through it. The removal deleted the link only: the Origin stayed known, its line stayed in
    /// <c>authorized_keys</c>, and the line of the Workstation still let it forward to the Origin.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Removed_Origin_Loses_Its_Access_And_Nobody_Reaches_It_Through_The_Relay()
    {
        var path = Path.Combine(_root, "authorized_keys");
        var access = Access(new AuthorizedKeysManager(new SshClientOptions { AuthorizedKeysPath = path }));
        await LinkAsync(_workstation);
        var originLink = await LinkAsync(_origin);
        (await access.ApplyAsync()).EntryCount.Should().Be(2);

        var removed = await Removal().RemoveAsync(originLink.Id);
        var result = await access.ApplyAsync();

        removed!.Id.Should().Be(_origin.Id);
        (await ((IPeerRepository)_store).GetAsync(_origin.Id)).Should().BeNull("a removed node is forgotten with its keys");
        result.Applied.Should().BeTrue();
        result.RevokedCount.Should().Be(2, "the line of the Origin goes, and the Workstation has nothing left to reach");
        result.PeersWaitingForCounterpart.Should().Equal("workstation-1");
        (await File.ReadAllTextAsync(path)).Should().NotContain(KeyBlob(ORIGIN_KEY)).And.NotContain(KeyBlob(WORKSTATION_KEY));
        (await new RevokedAccessStore(_secrets).ListAsync()).Should().BeEmpty("the lines are gone, nothing is left to revoke");
    }

    /// <summary>
    /// Verifies that a line in the file of the administrators, which this process may not write, is taken out by the
    /// elevated run of another process, which learns the key of the forgotten node from the shared store.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Key_Of_A_Removed_Node_Waits_For_A_Process_That_May_Write_The_File()
    {
        var path = Path.Combine(_root, "admin", AuthorizedKeysLocation.ADMINISTRATORS_FILE_NAME);
        await LinkAsync(_workstation);
        var originLink = await LinkAsync(_origin);
        var lines = PeerAccessPlanner.Plan(_relay, 18443, new[] { _workstation, _origin }).Entries.Select(entry => entry.Line).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllLinesAsync(path, lines);

        await Removal().RemoveAsync(originLink.Id);
        var denied = await Access(new AuthorizedKeysManager(new AuthorizedKeysTarget(path, true), () => false)).ApplyAsync();

        denied.RequiresElevation.Should().BeTrue("the line of the removed node is still in the file");
        denied.RevokedCount.Should().BeGreaterThan(0);
        (await File.ReadAllLinesAsync(path)).Should().Equal(lines);

        // The elevated "rcynq ssh allow" is another process with the same database; it may write the file.
        var elevated = await Access(new AuthorizedKeysManager(new AuthorizedKeysTarget(path, false), () => true)).ApplyAsync();

        elevated.RevokedCount.Should().Be(2);
        (await File.ReadAllTextAsync(path)).Should().NotContain(KeyBlob(ORIGIN_KEY)).And.NotContain(KeyBlob(WORKSTATION_KEY));
    }

    /// <summary>
    /// Verifies that a node an earlier version left known after its link was removed gets no line, is no target of a
    /// forward, and is forgotten once its line is gone.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Node_Left_Without_A_Link_By_An_Earlier_Version_Is_Cleaned_Up()
    {
        var path = Path.Combine(_root, "authorized_keys");
        await LinkAsync(_workstation);
        await ((IPeerRepository)_store).UpsertAsync(_origin);
        var stale = PeerAccessPlanner.Plan(_relay, 18443, new[] { _workstation, _origin }).Entries.Select(entry => entry.Line).ToArray();
        await File.WriteAllLinesAsync(path, stale);

        var plan = PeerAccessPlanner.Plan(_relay, 18443, new[] { _workstation, _origin }, _store.Links.ToArray());
        var result = await Access(new AuthorizedKeysManager(new SshClientOptions { AuthorizedKeysPath = path })).ApplyAsync();

        plan.Entries.Should().BeEmpty("only the nodes a link leads to count");
        result.RevokedCount.Should().Be(2);
        (await File.ReadAllTextAsync(path)).Should().NotContain(KeyBlob(ORIGIN_KEY)).And.NotContain(KeyBlob(WORKSTATION_KEY));
        (await ((IPeerRepository)_store).GetAsync(_origin.Id)).Should().BeNull();
        (await ((IPeerRepository)_store).GetAsync(_workstation.Id)).Should().NotBeNull("a node a link leads to stays");
    }

    /// <summary>
    /// Verifies that a node another link still leads to stays known and keeps its access.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Node_Reached_By_Another_Link_Stays()
    {
        var first = await LinkAsync(_origin);
        await LinkAsync(_origin, "origin-2");

        var removed = await Removal().RemoveAsync(first.Id);

        removed.Should().NotBeNull();
        (await ((IPeerRepository)_store).GetAsync(_origin.Id)).Should().NotBeNull();
        (await new RevokedAccessStore(_secrets).ListAsync()).Should().BeEmpty();
        (await Removal().RemoveAsync(Guid.NewGuid())).Should().BeNull("there is no such link");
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
    /// Creates the removal of nodes of the Relay.
    /// </summary>
    /// <returns>The service.</returns>
    private NodeRemovalService Removal() => new(_store, _store, new RevokedAccessStore(_secrets), new RelayTicketStore(_secrets));

    /// <summary>
    /// Creates the writer of <c>authorized_keys</c> of the Relay.
    /// </summary>
    /// <param name="keys">The file.</param>
    /// <returns>The service.</returns>
    private PeerAccessService Access(AuthorizedKeysManager keys)
        => new(TestTexts.English, _relay, new SyncBridgeOptions { ListenPort = 18443 }, _store, keys, _store, revoked: new RevokedAccessStore(_secrets));

    /// <summary>
    /// Stores a node and a link to it, as an import does.
    /// </summary>
    /// <param name="peer">The node.</param>
    /// <param name="name">The name of the link; the identifier of the node when <see langword="null"/>.</param>
    /// <returns>The link.</returns>
    private async Task<ChainLinkConfig> LinkAsync(PeerDescriptor peer, string? name = null)
    {
        await ((IPeerRepository)_store).UpsertAsync(peer);
        return await ((IChainLinkRepository)_store).UpsertAsync(new ChainLinkConfig(Guid.NewGuid(), name ?? peer.Id.Value, TransportKind.Direct, peer, 0, 22, 10));
    }

    /// <summary>
    /// Gets the blob of a public key line.
    /// </summary>
    /// <param name="key">The line.</param>
    /// <returns>The blob.</returns>
    private static string KeyBlob(string key) => key.Split(' ')[1];

    /// <summary>
    /// Creates a node.
    /// </summary>
    /// <param name="id">The identifier.</param>
    /// <param name="role">The role.</param>
    /// <param name="host">The host.</param>
    /// <param name="key">The SSH public key line.</param>
    /// <returns>The node.</returns>
    private static PeerDescriptor Peer(string id, NodeRole role, string host, string key)
        => new(new NodeId(id), id, role, host, 22, "user", sshPublicKey: key);
}
