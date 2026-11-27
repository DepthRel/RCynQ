using RCynQ.Core.Abstractions.Storage;
using RCynQ.Core.Ids;

namespace RCynQ.Sync.Configuration.Access;

/// <summary>
/// Remembers the SSH keys of forgotten neighbours whose lines may still be in <c>authorized_keys</c>, until a write of
/// the file takes them out.
/// </summary>
/// <remarks>
/// A neighbour is forgotten at once, but its line can only be removed by a process that may write the file: on Windows
/// the file of the administrators needs an elevated <c>rcynq ssh allow</c>, which runs in another process. The key is
/// kept here, in the database both processes share, so that process still knows which line to take out.
/// </remarks>
public sealed class RevokedAccessStore
{
    /// <summary>The start of the name of the secret; the identifier of the forgotten node follows.</summary>
    private const string SECRET_PREFIX = "revoked-access:";

    /// <summary>The encrypted store.</summary>
    private readonly ISecretStore _secrets;

    /// <summary>
    /// Initializes a new instance of the <see cref="RevokedAccessStore"/> class.
    /// </summary>
    /// <param name="secrets">The encrypted store.</param>
    public RevokedAccessStore(ISecretStore secrets)
    {
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
    }

    /// <summary>
    /// Remembers the key of a forgotten node.
    /// </summary>
    /// <param name="nodeId">The forgotten node.</param>
    /// <param name="publicKey">Its SSH public key line.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    public Task AddAsync(NodeId nodeId, string publicKey, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKey);

        return _secrets.SetAsync(SECRET_PREFIX + nodeId.Value, publicKey, cancellationToken);
    }

    /// <summary>
    /// Lists the remembered keys.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The keys by the name they are stored under.</returns>
    public async Task<IReadOnlyDictionary<string, string>> ListAsync(CancellationToken cancellationToken = default)
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in await _secrets.ListAsync(cancellationToken))
        {
            if (!name.StartsWith(SECRET_PREFIX, StringComparison.Ordinal))
            {
                continue;
            }

            if (await _secrets.GetAsync(name, cancellationToken) is { Length: > 0 } key)
            {
                keys[name] = key;
            }
        }

        return keys;
    }

    /// <summary>
    /// Forgets keys whose lines are gone.
    /// </summary>
    /// <param name="names">The names the keys are stored under, as <see cref="ListAsync"/> gave them.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A task representing the operation.</returns>
    public async Task RemoveAsync(IEnumerable<string> names, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(names);

        foreach (var name in names)
        {
            await _secrets.DeleteAsync(name, cancellationToken);
        }
    }
}
