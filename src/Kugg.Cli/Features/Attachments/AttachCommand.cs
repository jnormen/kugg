using System.ComponentModel;
using System.Text.Json;
using Kugg.Cli.Infrastructure.Client;
using Kugg.Cli.Infrastructure.Shell;
using Kugg.Features.Attachments;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Attachments;

public sealed class AttachSettings : CommandSettings
{
    [CommandArgument(0, "<FILES>")]
    [Description("Images, PDFs or UTF-8 text files, at most 8 MiB each.")]
    public string[] Files { get; init; } = [];

    [CommandOption("--server <URL>")]
    [Description("Override configured Kugg server URL.")]
    public string? Server { get; init; }
}

/// <summary>Uploads files for a job that is about to be created. A chat cannot pass a file's bytes to
/// an MCP tool, so /factory sends the IDs printed here to create_card.</summary>
public sealed class AttachCommand : AsyncCommand<AttachSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, AttachSettings settings, CancellationToken token)
    {
        try
        {
            var files = Read(settings.Files);
            using var http = ServerConnection.CreateHttpClient();
            var (client, _, _) = await ServerConnection.ConnectAsync(AnsiConsole.Console, http, settings.Server, ct: token);
            if (client is null) return 1;
            Console.WriteLine(JsonSerializer.Serialize(await UploadAsync(client, files, token), JsonSerializerOptions.Web));
            return 0;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or HttpRequestException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    internal static IReadOnlyList<FileInfo> Read(IReadOnlyList<string> paths)
    {
        if (paths.Count > JobAttachments.MaxFiles) throw new InvalidDataException($"A job takes at most {JobAttachments.MaxFiles} files.");
        var files = paths.Select(path => new FileInfo(path)).ToList();
        foreach (var file in files)
        {
            if (!file.Exists) throw new FileNotFoundException($"No file at {file.FullName}.");
            if (file.Length > JobAttachments.MaxFileBytes) throw new InvalidDataException($"{file.Name} is larger than 8 MiB.");
        }
        return files;
    }

    // All or nothing: a refused file takes back those already uploaded.
    internal static async Task<IReadOnlyList<UploadedFile>> UploadAsync(KuggServerClient client, IReadOnlyList<FileInfo> files, CancellationToken token)
    {
        var uploaded = new List<UploadedFile>();
        try
        {
            foreach (var file in files)
                uploaded.Add(await client.UploadAttachmentAsync(file.Name, await File.ReadAllBytesAsync(file.FullName, token), token));
            return uploaded;
        }
        catch
        {
            foreach (var file in uploaded)
            {
                try { await client.DeleteAttachmentAsync(file.Id, CancellationToken.None); }
                catch (HttpRequestException) { }
            }
            throw;
        }
    }
}
