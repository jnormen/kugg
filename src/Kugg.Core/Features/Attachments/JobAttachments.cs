using System.Text;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Attachments;

/// <summary>A file the owner sent along. <paramref name="Id"/> names an upload until a job takes it.</summary>
internal sealed record Attachment(string Id, string Name, long Size);

/// <summary>
/// Files the owner adds to a request. An upload waits in the factory folder under an ID nobody can guess.
/// The job that names the ID takes the file into its own folder, which every runner step receives.
/// </summary>
internal static class JobAttachments
{
    internal const string FolderName = "attachments";
    internal const int MaxFiles = 10;
    internal const long MaxFileBytes = RunnerLimits.MaxFileBytes;
    /// <summary>Leaves room in a runner transfer for the job's own reports.</summary>
    internal const long MaxTotalBytes = 20 * 1024 * 1024;
    private const int MaxWaiting = 200;
    private const int MaxStem = 80;
    private static readonly TimeSpan WaitingLimit = TimeSpan.FromDays(1);
    private static readonly Lock Gate = new();

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain", [".log"] = "text/plain", [".md"] = "text/plain", [".csv"] = "text/plain",
        [".json"] = "text/plain", [".yaml"] = "text/plain", [".yml"] = "text/plain",
    };

    private static string Waiting => Path.Combine(KuggHome.Directory, "uploads");

    internal static string? ContentType(string name) => Types.GetValueOrDefault(Path.GetExtension(name));

    /// <summary>Check an upload and keep it until a job takes it or a day has passed.</summary>
    internal static Attachment Save(string? name, byte[] content)
    {
        var clean = CleanName(name);
        if (content.Length == 0) throw new InvalidDataException($"{clean} is empty.");
        if (content.Length > MaxFileBytes) throw new InvalidDataException($"{clean} is larger than 8 MiB.");
        if (ContentType(clean) is not { } type)
            throw new InvalidDataException($"{clean} cannot be attached. Use PNG, JPEG, GIF, WebP, PDF or a text file (txt, log, md, csv, json, yaml).");
        if (!Matches(type, content))
            throw new InvalidDataException(type == "text/plain" ? $"{clean} is not UTF-8 text. Save it as UTF-8 and try again."
                : $"The contents of {clean} do not match its file type.");
        lock (Gate)
        {
            RemoveExpired();
            if (Directory.Exists(Waiting) && Directory.EnumerateDirectories(Waiting).Take(MaxWaiting).Count() == MaxWaiting)
                throw new InvalidOperationException("Too many uploads are waiting for a job. Try again later.");
            var id = Guid.NewGuid().ToString("N");
            var folder = Directory.CreateDirectory(Path.Combine(Waiting, id)).FullName;
            File.WriteAllBytes(Path.Combine(folder, clean), content);
            return new(id, clean, content.Length);
        }
    }

    /// <summary>Remove an upload no job has taken. An unknown ID is already gone.</summary>
    internal static void Discard(string id)
    {
        if (!ValidId(id)) return;
        lock (Gate)
        {
            var folder = Path.Combine(Waiting, id);
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The uploaded files a new job names, in that order, or why it cannot have them.</summary>
    internal static IReadOnlyList<string> Find(IReadOnlyList<string> ids)
    {
        if (ids.Count > MaxFiles) throw new InvalidDataException($"A job takes at most {MaxFiles} files.");
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw new InvalidDataException("The same file is attached twice.");
        var files = ids.Select(id => (ValidId(id) && Directory.Exists(Path.Combine(Waiting, id))
            ? Directory.EnumerateFiles(Path.Combine(Waiting, id)).SingleOrDefault() : null)
            ?? throw new InvalidDataException("An attached file is no longer available. Remove it and add it again.")).ToList();
        if (files.Sum(file => new FileInfo(file).Length) > MaxTotalBytes)
            throw new InvalidDataException("The attached files are larger than 20 MiB together.");
        return files;
    }

    /// <summary>Copy the uploads into a new job's folder. Two files with one name both stay.</summary>
    internal static void CopyTo(string jobDirectory, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        var folder = Directory.CreateDirectory(Path.Combine(jobDirectory, FolderName)).FullName;
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            for (var copy = 2; !taken.Add(name); copy++)
                name = $"{Path.GetFileNameWithoutExtension(file)}-{copy}{Path.GetExtension(file)}";
            File.Copy(file, Path.Combine(folder, name));
        }
    }

    /// <summary>The files attached to the job in <paramref name="jobDirectory"/>, by name.</summary>
    internal static IReadOnlyList<FileInfo> In(string jobDirectory)
    {
        var folder = new DirectoryInfo(Path.Combine(jobDirectory, FolderName));
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) return [];
        return [.. folder.EnumerateFiles().Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && ContentType(file.Name) != null)
            .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>One attached file, or null when the job has none by that name.</summary>
    internal static string? Resolve(string jobDirectory, string? name) =>
        name == null || name != Path.GetFileName(name) || name.Contains('\\') || ContentType(name) == null ? null
            : ConfinedFile.Resolve(jobDirectory, $"{FolderName}/{name}");

    private static bool ValidId(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigitLower);

    private static void RemoveExpired()
    {
        if (!Directory.Exists(Waiting)) return;
        foreach (var folder in new DirectoryInfo(Waiting).EnumerateDirectories())
            if (DateTime.UtcNow - folder.LastWriteTimeUtc > WaitingLimit) folder.Delete(recursive: true);
    }

    // The name becomes a path on every runner, whatever its operating system.
    private static string CleanName(string? name)
    {
        var last = (name ?? "").Replace('\\', '/').Split('/')[^1].Normalize(NormalizationForm.FormC);
        var safe = string.Concat(last.Select(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-'));
        var extension = Path.GetExtension(safe).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(safe).Trim('.', '-');
        if (stem.Length > MaxStem) stem = stem[..MaxStem];
        var device = stem.Split('.')[0].ToUpperInvariant();
        if (stem.Length == 0 || device is "CON" or "PRN" or "AUX" or "NUL" ||
            device.Length == 4 && device[..3] is "COM" or "LPT" && char.IsAsciiDigit(device[3])) stem = "file-" + stem;
        return stem.TrimEnd('-') + extension;
    }

    // A file is what its first bytes say, whatever its name claims.
    private static bool Matches(string type, ReadOnlySpan<byte> content) => type switch
    {
        "image/png" => content.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]),
        "image/jpeg" => content.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]),
        "image/gif" => content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8),
        "image/webp" => content.Length > 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8),
        "application/pdf" => content.StartsWith("%PDF-"u8),
        _ => !content.Contains((byte)0) && System.Text.Unicode.Utf8.IsValid(content),
    };
}
