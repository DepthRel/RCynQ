using FluentAssertions;
using NSubstitute;
using RCynQ.Core.Abstractions.Ssh;
using RCynQ.Core.Api;
using RCynQ.Core.Config;
using RCynQ.Core.Data.Storage;
using RCynQ.Core.Enums;
using RCynQ.Core.Exceptions;
using RCynQ.Core.Ids;
using RCynQ.Sync.Enrollment;
using RCynQ.Sync.Transfer;

namespace RCynQ.Sync.Tests;

/// <summary>
/// Tests of <see cref="EnrollmentChannel"/> on a stubbed SSH client.
/// </summary>
public sealed class EnrollmentChannelTests : IDisposable
{
    /// <summary>The temporary data directory.</summary>
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rcynq-enrollment-channel", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>The stubbed SSH client.</summary>
    private readonly ISshExecutor _ssh = Substitute.For<ISshExecutor>();

    /// <summary>
    /// Regression (joining failed after a node was removed and invited again): the SSH server did not take the one-time
    /// key, let the node in with its own forward-only key, and its forced <c>exit 1</c> ended the joining with an empty
    /// reason. The message must say what happened and what to do.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Login_With_The_Forward_Only_Key_Is_Explained()
    {
        Answer(new SshResult(1, string.Empty, string.Empty));

        var send = () => Channel().SendAsync(Chain(), Ticket(), Request());

        (await send.Should().ThrowAsync<SyncBridgeException>())
            .WithMessage(TestTexts.English.Format("Join.InvitationKeyNotTaken", "relay-1"));
    }

    /// <summary>
    /// Verifies that any other refusal still carries what the SSH client reported.
    /// </summary>
    /// <returns>A task representing the test.</returns>
    [Fact]
    public async Task Other_Refusals_Keep_The_Reason_Of_Ssh()
    {
        Answer(new SshResult(255, string.Empty, "Permission denied (publickey)."));

        var send = () => Channel().SendAsync(Chain(), Ticket(), Request());

        (await send.Should().ThrowAsync<SyncBridgeException>())
            .WithMessage(TestTexts.English.Format("Join.SshRefused", "relay-1", "Permission denied (publickey)."));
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
    /// Makes the stubbed SSH client answer every command with a result.
    /// </summary>
    /// <param name="result">The result.</param>
    private void Answer(SshResult result)
        => _ssh.ExecuteWithKeyAsync(Arg.Any<SshEndpoint>(), Arg.Any<IReadOnlyList<SshEndpoint>>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(result);

    /// <summary>
    /// Creates the channel.
    /// </summary>
    /// <returns>The channel.</returns>
    private EnrollmentChannel Channel()
        => new(
            TestTexts.English,
            new PeerLinkFactory(new HttpClientHandler(), Substitute.For<ILocalForwardManager>()),
            _ssh,
            new AppDataFactory(AppDataPaths.FromRoot(_root)));

    /// <summary>
    /// Builds the chain to a Relay with an SSH server.
    /// </summary>
    /// <returns>The chain.</returns>
    private static IReadOnlyList<ChainLinkConfig> Chain()
    {
        var relay = new PeerDescriptor(new NodeId("relay-1"), "relay-1", NodeRole.Relay, "203.0.113.4", 22, "user");
        return new[] { new ChainLinkConfig(Guid.NewGuid(), "relay-1", TransportKind.Direct, relay, 0, 22, 10) };
    }

    /// <summary>
    /// Builds a ticket with a one-time key.
    /// </summary>
    /// <returns>The ticket.</returns>
    private static InvitationTicket Ticket()
        => new(Guid.NewGuid(), "secret", NodeRole.Origin, new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero),"-----BEGIN OPENSSH PRIVATE KEY-----\nkey\n-----END OPENSSH PRIVATE KEY-----\n");

    /// <summary>
    /// Builds an enrollment without its card, which the channel does not read.
    /// </summary>
    /// <returns>The enrollment.</returns>
    private static EnrollmentRequest Request() => new(Guid.Empty, string.Empty, null!, "en");
}
