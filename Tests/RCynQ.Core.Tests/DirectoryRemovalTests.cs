using FluentAssertions;
using RCynQ.Core.IO;

namespace RCynQ.Core.Tests;

/// <summary>
/// Tests of <see cref="DirectoryRemoval"/>: a folder of the node goes with everything in it, read-only entries included.
/// </summary>
public sealed class DirectoryRemovalTests : IDisposable
{
    /// <summary>The temporary directory.</summary>
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rcynq-directory-removal", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>
    /// Verifies that read-only files and folders deep inside, as Git leaves its objects, do not stop the delete.
    /// </summary>
    [Fact]
    public void Read_Only_Entries_Are_Removed_Too()
    {
        var folder = Path.Combine(_root, "patch-file-1");
        var objects = Path.Combine(folder, "objects", "8d");
        Directory.CreateDirectory(objects);
        var gitObject = Path.Combine(objects, "7274abaa443cb50a542125a2fe92c0fa22358f");
        File.WriteAllText(gitObject, "object");
        File.WriteAllText(Path.Combine(folder, "index"), "index");
        File.SetAttributes(gitObject, FileAttributes.ReadOnly);
        new DirectoryInfo(objects).Attributes |= FileAttributes.ReadOnly;

        DirectoryRemoval.Delete(folder);

        Directory.Exists(folder).Should().BeFalse();
    }

    /// <summary>
    /// Verifies that a missing folder is no failure, and that the quiet form tells whether the folder is gone.
    /// </summary>
    [Fact]
    public void Missing_Folder_Is_No_Failure()
    {
        var missing = Path.Combine(_root, "missing");

        DirectoryRemoval.Delete(missing);

        DirectoryRemoval.TryDelete(missing).Should().BeTrue();
    }

    /// <summary>
    /// Verifies that a file in use keeps its folder, and the quiet form says so instead of failing (Windows only: other
    /// systems delete a file that is open).
    /// </summary>
    [Fact]
    public void A_File_In_Use_Is_Reported_By_The_Quiet_Form()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Path.Combine(_root, "busy");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "held.txt");
        File.WriteAllText(file, "held");

        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            DirectoryRemoval.TryDelete(folder).Should().BeFalse();
        }

        DirectoryRemoval.TryDelete(folder).Should().BeTrue();
        Directory.Exists(folder).Should().BeFalse();
    }

    /// <summary>
    /// Deletes the temporary directory.
    /// </summary>
    public void Dispose() => DirectoryRemoval.TryDelete(_root);
}
