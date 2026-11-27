using RCynQ.Core.Abstractions.Repositories;
using RCynQ.Core.Config;
using RCynQ.Core.Enums;
using RCynQ.Sync.Configuration.Access;
using RCynQ.Sync.Enrollment;

namespace RCynQ.Sync.Configuration;

/// <summary>
/// Removes a node from the chain of this node: its link, and when no other link leads to it, the node itself with
/// everything that trusted it.
/// </summary>
/// <remarks>
/// <para>
/// A removed node must lose what it was given: its signing key is no longer accepted, its SSH key no longer opens this
/// computer, and on a Relay the other nodes may no longer reach it through here. The node and its keys are forgotten at
/// once; its SSH key is kept apart until <see cref="PeerAccessService.ApplyAsync"/> has taken its line out of
/// <c>authorized_keys</c>, which on Windows may need administrator rights and so another process.
/// </para>
/// <para>
/// To connect the node again, its card is imported again or it joins with an invitation, as the first time.
/// </para>
/// </remarks>
public sealed class NodeRemovalService
{
    /// <summary>The links.</summary>
    private readonly IChainLinkRepository _links;

    /// <summary>The known nodes.</summary>
    private readonly IPeerRepository _peers;

    /// <summary>The keys whose lines still have to leave <c>authorized_keys</c>.</summary>
    private readonly RevokedAccessStore _revoked;

    /// <summary>The tickets Relays handed to this node.</summary>
    private readonly RelayTicketStore _relayTickets;

    /// <summary>
    /// Initializes a new instance of the <see cref="NodeRemovalService"/> class.
    /// </summary>
    /// <param name="links">The links.</param>
    /// <param name="peers">The known nodes.</param>
    /// <param name="revoked">The keys whose lines still have to leave <c>authorized_keys</c>.</param>
    /// <param name="relayTickets">The tickets Relays handed to this node.</param>
    public NodeRemovalService(IChainLinkRepository links, IPeerRepository peers, RevokedAccessStore revoked, RelayTicketStore relayTickets)
    {
        _links = links ?? throw new ArgumentNullException(nameof(links));
        _peers = peers ?? throw new ArgumentNullException(nameof(peers));
        _revoked = revoked ?? throw new ArgumentNullException(nameof(revoked));
        _relayTickets = relayTickets ?? throw new ArgumentNullException(nameof(relayTickets));
    }

    /// <summary>
    /// Removes a link, and forgets its node when no other link leads to it.
    /// </summary>
    /// <param name="linkId">The link.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>
    /// The node the link led to, or <see langword="null"/> when there is no such link. The lines of
    /// <c>authorized_keys</c> are brought up to date by <see cref="PeerAccessService.ApplyAsync"/> afterwards.
    /// </returns>
    public async Task<PeerDescriptor?> RemoveAsync(Guid linkId, CancellationToken cancellationToken = default)
    {
        var link = await _links.GetAsync(linkId, cancellationToken);
        if (link is null || !await _links.DeleteAsync(linkId, cancellationToken))
        {
            return null;
        }

        var peer = link.Peer;
        if ((await _links.GetAllAsync(cancellationToken)).Any(other => other.Peer.Id == peer.Id))
        {
            // Another link still leads to the node: it stays known and trusted.
            return peer;
        }

        // The key is set aside before the node is forgotten, so its line can still be found if the process ends here.
        var stored = await _peers.GetAsync(peer.Id, cancellationToken) ?? peer;
        if (!string.IsNullOrWhiteSpace(stored.SshPublicKey))
        {
            await _revoked.AddAsync(peer.Id, stored.SshPublicKey, cancellationToken);
        }

        await _peers.DeleteUnlinkedAsync(peer.Id, cancellationToken);
        if (peer.Role == NodeRole.Relay)
        {
            await _relayTickets.DeleteAsync(peer.Id.Value, cancellationToken);
        }

        return peer;
    }
}
