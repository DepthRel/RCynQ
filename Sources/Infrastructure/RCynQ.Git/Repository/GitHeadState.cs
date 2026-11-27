namespace RCynQ.Git.Repository;

/// <summary>
/// The commit HEAD of a working tree names and the branch it is on, read in one look.
/// </summary>
/// <param name="Commit">The full name of the commit.</param>
/// <param name="Branch">The short name of the checked out branch, or <see langword="null"/> when HEAD is detached.</param>
public sealed record GitHeadState(string Commit, string? Branch);
