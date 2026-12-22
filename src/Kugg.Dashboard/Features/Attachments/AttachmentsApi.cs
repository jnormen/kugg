using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Attachments;
using Microsoft.AspNetCore.Http;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Attachments;

/// <summary>Files added to a job before it is created, and the files a job has.</summary>
internal sealed class AttachmentsApi(DashboardContext context)
{
    public async Task<(int, string, byte[])> UploadAsync(HttpRequest request, string? name, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        var length = BodyLength(request);
        if (length < 1) return Text(400, "The file is empty.");
        if (length > JobAttachments.MaxFileBytes) return Text(413, "A file can be at most 8 MiB.");
        var content = new byte[length];
        await request.Body.ReadExactlyAsync(content, token);
        try { return Json(JobAttachments.Save(name, content)); }
        catch (InvalidDataException e) { return Text(415, e.Message); }
        catch (InvalidOperationException e) { return Text(409, e.Message); }
    }

    public (int, string, byte[]) Discard(HttpRequest request, string? id)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        JobAttachments.Discard(id ?? "");
        return Text(200, "File removed.");
    }

    public (int, string, byte[]) Read(string? repo, string? job, string? file)
    {
        var board = context.FindBoard(repo);
        if (board == null || string.IsNullOrEmpty(job)) return Text(404, "Unknown file.");
        var card = context.Index.RecordedCard(board, job, out var error);
        if (error != null) return Text(500, error);
        if (card == null || JobAttachments.Resolve(card.Store.JobDirectory(card.Job.Id), file) is not { } path) return Text(404, "Unknown file.");
        if (new FileInfo(path).Length > JobAttachments.MaxFileBytes) return Text(413, "The file is too large to show.");
        return (200, JobAttachments.ContentType(path)!, File.ReadAllBytes(path));
    }
}
