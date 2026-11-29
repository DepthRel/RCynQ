namespace RCynQ.Core.IO;

/// <summary>
/// Deletes folders of the node's own data together with everything in them, read-only files included.
/// </summary>
/// <remarks>
/// <para>
/// Git writes its objects and packs read-only, and so does RCynQ with the copies it hands to external tools. Windows
/// refuses to delete a read-only file, so a plain recursive delete of such a folder fails half-way and leaves the rest
/// behind. Here the read-only mark is taken off first when the delete is refused, and the delete is made again.
/// </para>
/// <para>
/// A link inside the folder is removed as a link: what it points to is not the node's, and its attributes are not
/// touched.
/// </para>
/// </remarks>
public static class DirectoryRemoval
{
    /// <summary>
    /// Deletes a folder with everything in it; a missing folder is left as it is.
    /// </summary>
    /// <param name="directory">The folder.</param>
    /// <exception cref="IOException">A file is in use.</exception>
    /// <exception cref="UnauthorizedAccessException">The node may not delete an entry.</exception>
    public static void Delete(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        var folder = new DirectoryInfo(directory);
        if (!folder.Exists)
        {
            return;
        }

        try
        {
            folder.Delete(recursive: true);
        }
        catch (UnauthorizedAccessException) when (folder.LinkTarget is null)
        {
            ClearReadOnly(folder);
            folder.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Deletes a folder with everything in it, as <see cref="Delete"/> does, without failing.
    /// </summary>
    /// <param name="directory">The folder.</param>
    /// <returns><see langword="true"/> when the folder is gone; <see langword="false"/> when something in it is in use or may not be deleted.</returns>
    public static bool TryDelete(string directory)
    {
        try
        {
            Delete(directory);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Takes the read-only mark off every file and folder below a folder and off the folder itself, without entering links.
    /// </summary>
    /// <param name="folder">The folder.</param>
    private static void ClearReadOnly(DirectoryInfo folder)
    {
        // A recursive listing does not descend into links, so only the node's own entries change.
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (var entry in folder.EnumerateFileSystemInfos("*", options))
        {
            if (entry.LinkTarget is null && entry.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
            }
        }

        folder.Attributes &= ~FileAttributes.ReadOnly;
    }
}
