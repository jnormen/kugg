using Kugg.Features.Repositories;
using Kugg.Infrastructure.Storage;
using Microsoft.AspNetCore.Http;

namespace Kugg.Dashboard.Infrastructure.Hosting;

/// <summary>What every part of the dashboard's API shares: the boards it shows and the address it is
/// served on, which a request that changes something must come from.</summary>
internal sealed class DashboardContext(string url, string workspaceRepo, BoardIndex index, IReadOnlyCollection<string>? localHosts = null)
{
    public string Url => url;

    /// <summary>The repository the dashboard was started in.</summary>
    public string HomeRepo => workspaceRepo;

    public BoardIndex Index => index;

    public IEnumerable<BoardSource> Boards() => index.All();

    public BoardSource? FindBoard(string? id) => index.Find(id);

    public bool SameOrigin(HttpRequest request) =>
        request.Headers.Origin is { Count: 1 } origin
        && (string.Equals(origin[0], url.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
            || (localHosts != null
                && localHosts.Contains(request.Host.Value ?? "", StringComparer.OrdinalIgnoreCase)
                && string.Equals(origin[0], $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase)));

    /// <summary>True for a request one of this dashboard's pages sent to change something:
    /// <paramref name="sender"/> is what that page puts in <see cref="DashboardServer.StopHeader"/>, which a page on
    /// another site cannot send.</summary>
    public bool FromThisPage(HttpRequest request, string sender) =>
        HttpMethods.IsPost(request.Method) && request.Headers[DashboardServer.StopHeader] == sender && SameOrigin(request);
}
