using System.Net.Http.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;

namespace Kugg.Features.Runners;

/// <summary>Answers what the dashboard asks about a repository's ignore file, with this computer's own sign-in to Git.</summary>
internal sealed partial class RemoteRunner
{
    private Task _ignoreFiles = Task.CompletedTask;

    private async Task AnswerIgnoreFilesAsync(Dictionary<string, string> repositories, RunnerCall call, CancellationToken token)
    {
        try
        {
            using var response = await PostAsync("ignore-file", call, token);
            response.EnsureSuccessStatusCode();
            // A repository's own hooks can take minutes, so the answers never hold up the next job.
            foreach (var request in await response.Content.ReadFromJsonAsync<List<IgnoreFileRequest>>(BoardJson.Options, token) ?? [])
                _ignoreFiles = AnswerAsync(_ignoreFiles, repositories, request, token);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            log.IgnoreFilesFailed(error);
        }
    }

    // One at a time: two answers about the same repository would fetch over each other.
    private async Task AnswerAsync(Task before, Dictionary<string, string> repositories, IgnoreFileRequest request, CancellationToken token)
    {
        // Give up before the person does, so a change is never pushed after they were told that it failed.
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(0, request.Seconds - 5)));
        try
        {
            await before;
            var answer = await AnswerAsync(repositories, request, limit.Token, token);
            using var accepted = await PostAsync("ignore-file", new RunnerCall(Team: Team) { IgnoreFile = answer }, token);
            accepted.EnsureSuccessStatusCode();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException) { log.IgnoreFilesFailed(error); }
    }

    private async Task<IgnoreFileReply> AnswerAsync(Dictionary<string, string> repositories, IgnoreFileRequest request, CancellationToken limit, CancellationToken token)
    {
        try
        {
            limit.ThrowIfCancellationRequested();
            var checkout = repositories.FirstOrDefault(known => string.Equals(known.Key, request.Repository, StringComparison.OrdinalIgnoreCase)).Value;
            if (checkout == null && Clones != null && !RepoAddress.IsCheckoutPath(request.Repository))
                checkout = await Clones.EnsureAsync(request.Repository, limit);
            if (checkout == null) throw new InvalidOperationException("This computer no longer has the repository.");
            return await IgnoreFile.AnswerAsync(processes, checkout, request, limit);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return new(request.Id, Error: "The repository took too long to answer. Try again.");
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            log.IgnoreFilesFailed(error);
            return new(request.Id, Error: error.Message);
        }
    }
}
