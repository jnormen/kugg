using System.Net.Http.Headers;

namespace Kugg.Features.Runners;

/// <summary>Read a renewable access token only for the configured HTTPS origin. Card files
/// and command-line server overrides can select a destination but never grant it credentials.</summary>
internal static class ServerAccess
{
    internal static HttpClient CreateClient(Uri server) => new(Handler()) { BaseAddress = server };

    internal static HttpMessageHandler Handler(HttpMessageHandler? inner = null) =>
        new Credentials(Environment.GetEnvironmentVariable("KUGG_AUTH_SERVER"),
            Environment.GetEnvironmentVariable("KUGG_TOKEN_FILE"), inner ?? new HttpClientHandler { AllowAutoRedirect = false });

    internal sealed class Credentials(string? server, string? path, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (path != null && request.RequestUri is { } destination && Trusted(destination))
            {
                var bearer = await ReadBearerAsync(path, token);
                request.Headers.Authorization = bearer;
                if (request.Options.TryGetValue(RunnerAdvertisement.Poll, out var poll))
                    RunnerAdvertisement.Narrow(request, poll, bearer.Parameter!);
            }
            else if (request.RequestUri is { } local && LocalAccess.Read(local) is { } key)
            {
                request.Headers.Remove(LocalAccess.Header);
                request.Headers.Add(LocalAccess.Header, LocalAccess.Proof(key, request.Method.Method + " " + local.PathAndQuery));
            }
            return await base.SendAsync(request, token);
        }

        private bool Trusted(Uri destination)
        {
            if (!Uri.TryCreate(server, UriKind.Absolute, out var origin) || origin.Scheme != "https") return false;
            if (origin.PathAndQuery != "/" || origin.UserInfo.Length != 0 || origin.Fragment.Length != 0) return false;
            return destination.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority);
        }

        private static async Task<AuthenticationHeaderValue> ReadBearerAsync(string path, CancellationToken token)
        {
            if (!Path.IsPathFullyQualified(path)) throw new HttpRequestException(HttpRequestError.UserAuthenticationError, "KUGG_TOKEN_FILE requires an absolute path.");
            try
            {
                var value = (await File.ReadAllTextAsync(path, token)).Trim();
                if (value.Length == 0 || value.Any(char.IsWhiteSpace)) throw new HttpRequestException(HttpRequestError.UserAuthenticationError, "Invalid Kugg access token file.");
                return new AuthenticationHeaderValue("Bearer", value);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
            {
                throw new HttpRequestException(HttpRequestError.UserAuthenticationError, "Cannot read the Kugg access token file.", error);
            }
        }
    }
}
