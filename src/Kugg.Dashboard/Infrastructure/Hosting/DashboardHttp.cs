using System.Collections.Specialized;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Microsoft.AspNetCore.Http;

namespace Kugg.Dashboard.Infrastructure.Hosting;

/// <summary>What every part of the dashboard's API answers with and reads requests by: plain text,
/// JSON, the embedded pages, and a request's body length, query and accepted types.</summary>
internal static class DashboardHttp
{
    internal static (int, string, byte[]) Text(int status, string message) => (status, "text/plain", Encoding.UTF8.GetBytes(message));
    internal static (int, string, byte[]) Json(object value) => (200, "application/json", JsonSerializer.SerializeToUtf8Bytes(value, BoardJson.Options));
    /// <summary>The body's declared length, or -1 when it has none (a chunked body): a request that
    /// does not say how large it is gets refused like an empty one.</summary>
    internal static long BodyLength(HttpRequest request) => request.ContentLength ?? -1;
    /// <summary>The query string as the handlers read it: a parameter given twice keeps both values.</summary>
    internal static NameValueCollection Query(HttpRequest request)
    {
        var values = new NameValueCollection();
        foreach (var (key, items) in request.Query)
            foreach (var item in items)
                values.Add(key, item);
        return values;
    }
    internal static bool AcceptsHtml(HttpRequest request) =>
        request.Headers.Accept.SelectMany(value => (value ?? "").Split(','))
            .Any(type => type.Trim().StartsWith("text/html", StringComparison.OrdinalIgnoreCase));
    internal static string DashboardHtml(string name = "dashboard.html")
    {
        using var reader = new StreamReader(EmbeddedResource(name));
        return reader.ReadToEnd();
    }
    internal static Stream EmbeddedResource(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream("Kugg.Dashboard." + name)
            ?? throw new InvalidOperationException($"Missing dashboard resource {name}.");
}
