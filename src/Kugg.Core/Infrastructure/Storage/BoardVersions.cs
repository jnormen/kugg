using System.Security.Cryptography;
using System.Text;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Skills;
using Kugg.Infrastructure.Home;

namespace Kugg.Infrastructure.Storage;

/// <summary>
/// The versions of a board that cards run on. A version is the board's files as they were, saved once
/// under the hash of their content in the board's store (<c>versions/&lt;version&gt;/</c>), like a commit.
/// A card records the version of each board it runs on (<see cref="Card.BoardVersions"/>), so a
/// change to the board reaches new cards and never one that has started.
/// </summary>
internal static class BoardVersions
{
    /// <summary>The version of board <paramref name="key"/> as its files and resolved skills are now, saved when it is new.</summary>
    public static string Save(string repo, string key)
    {
        var board = BoardFolders.DirectoryFor(repo, key);
        var definition = BoardDefinition.Load(board);
        var stagingRoot = Path.Combine(BoardFolders.StateFolder(repo, key), "versions");
        Directory.CreateDirectory(stagingRoot);
        var staging = Path.Combine(stagingRoot, $".staging-{Guid.NewGuid():N}");
        try
        {
            BoardFolders.Snapshot(board, staging);
            SkillCatalog.MaterializeSnapshotSkills(definition, staging);
            var version = Hash(staging);
            var folder = FolderOf(repo, key, version);
            if (Directory.Exists(folder))
            {
                if (Hash(folder) == version) return version;
                // Something changed the saved version. The board's files still are this version: save it again.
                Directory.Delete(folder, recursive: true);
            }
            BoardDefinition.Load(staging);
            // Two cards that start at once may save the same version: the first one in place is it.
            try { BoardFolders.MoveDirectory(staging, folder); }
            catch (IOException) when (Directory.Exists(folder)) { }
            return version;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
    }

    /// <summary>The folder of a version a card runs on, once its files still are that version. Every card
    /// on a version reads the same files, so one changed on disk must stop the card, not steer it.</summary>
    public static string Checked(string repo, string key, string version)
        => CheckedFolder(FolderOf(repo, key, version), key, version);

    internal static string CheckedFolder(string folder, string key, string version)
    {
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException($"Saved version {version} of board '{key}' is missing.");
        if (Hash(folder) != version)
            throw new InvalidDataException($"Version {version} of board '{key}' was changed on disk ({folder}). Cancel the card and start a new one.");
        return folder;
    }

    /// <summary>Where version <paramref name="version"/> of board <paramref name="key"/> is kept.</summary>
    public static string FolderOf(string repo, string key, string version) =>
        Path.Combine(BoardFolders.StateFolder(repo, key), "versions", version);

    /// <summary>The first 12 hex digits of a hash over every file's path and content, in path order.</summary>
    internal static string Hash(string folder)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                     .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(file + "\n"));
            hash.AppendData(File.ReadAllBytes(Path.Combine(folder, file)));
            hash.AppendData("\n"u8);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..12];
    }
}
