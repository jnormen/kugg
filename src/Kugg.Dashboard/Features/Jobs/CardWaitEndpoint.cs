using Microsoft.AspNetCore.Http;
using ModelContextProtocol;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>HTTP handler for <c>GET /api/card/wait</c>: returns either a single buffered turn
/// (plain text or JSON) or an unbuffered chunked text stream of live step progress lines.</summary>
internal static class CardWaitEndpoint
{
    public static async Task ServeWaitAsync(HttpContext context, McpCards? cards, CancellationToken token)
    {
        var query = context.Request.Query;
        string? board = query["board"];
        string? card = query["card"];
        if (string.IsNullOrEmpty(board) || string.IsNullOrEmpty(card) || cards == null)
        {
            await WriteRawAsync(context, Text(StatusCodes.Status400BadRequest, "Name the board and the card."), token);
            return;
        }
        // A background command that was stopped must not leave its wait running here.
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(token, context.RequestAborted);
        var limit = int.TryParse(query["seconds"], out var most) ? most : (int?)null;
        var wantsJson = context.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
        var streamFlag = query["stream"].ToString();
        var wantsStream = !wantsJson && (streamFlag == "1" || string.Equals(streamFlag, bool.TrueString, StringComparison.OrdinalIgnoreCase));
        try
        {
            if (wantsStream)
                await StreamProgressAsync(context, cards, new(board, card, limit), gone.Token);
            else
                await WriteBufferedAsync(context, cards, new(board, card, limit), wantsJson, gone.Token);
        }
        catch (McpException error)
        {
            if (!context.Response.HasStarted)
                await WriteRawAsync(context, Text(StatusCodes.Status404NotFound, error.Message), token);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // Client disconnected (e.g. background command cancelled).
        }
    }

    private sealed record WaitTarget(string Board, string Card, int? Limit);

    private static async Task WriteBufferedAsync(
        HttpContext context, McpCards cards, WaitTarget target, bool wantsJson, CancellationToken token)
    {
        var buffered = await cards.WaitAsync(target.Board, target.Card, target.Limit, token);
        var payload = wantsJson ? Json(buffered) : Text(StatusCodes.Status200OK, McpCards.Text(buffered));
        await WriteRawAsync(context, payload, token);
    }

    private static async Task StreamProgressAsync(
        HttpContext context, McpCards cards, WaitTarget target, CancellationToken token)
    {
        // Validate before starting the chunked text stream so missing cards still return HTTP 404.
        cards.EnsureExists(target.Board, target.Card);
        var response = context.Response;
        var started = false;
        var wroteProgress = false;

        void EnsureStarted()
        {
            if (started) return;
            started = true;
            response.StatusCode = StatusCodes.Status200OK;
            response.ContentType = "text/plain; charset=utf-8";
            response.Headers.CacheControl = "no-cache";
            response.Headers["X-Accel-Buffering"] = "no";
        }

        var turn = await cards.WaitAsync(target.Board, target.Card, target.Limit, token, async line =>
        {
            EnsureStarted();
            wroteProgress = true;
            await response.WriteAsync(line + "\n", token);
            await response.Body.FlushAsync(token);
        });

        EnsureStarted();
        var prefix = wroteProgress ? "\n" : "";
        await response.WriteAsync(prefix + McpCards.Text(turn), token);
        await response.Body.FlushAsync(token);
    }

    private static async Task WriteRawAsync(
        HttpContext context, (int Status, string ContentType, byte[] Body) payload, CancellationToken token)
    {
        context.Response.StatusCode = payload.Status;
        context.Response.ContentType = payload.ContentType;
        await context.Response.Body.WriteAsync(payload.Body, token);
    }
}
