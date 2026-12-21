using System.Security.Claims;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Runners;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Dashboard.Features.Access;

/// <summary>One trust domain per server. Never infer identity from a forwarded header or a runner's JSON.</summary>
internal static class SharedIdentity
{
    private const string Bearer = JwtBearerDefaults.AuthenticationScheme;
    private const string Cookie = CookieAuthenticationDefaults.AuthenticationScheme;
    private const string Oidc = OpenIdConnectDefaults.AuthenticationScheme;
    private static readonly object Verified = new();

    internal static SharedAccess AccessFor(HttpContext? context) =>
        context?.Items[Verified] as SharedAccess ?? throw new InvalidOperationException("No authenticated request.");

    internal static McpRequestHandler<CallToolRequestParams, CallToolResult> ProtectTools(IHttpContextAccessor caller,
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) => (request, token) =>
    {
        if (!AccessFor(caller.HttpContext).AllowsTool(request.Params?.Name ?? ""))
            throw new ModelContextProtocol.McpException("This tool requires write access.");
        return next(request, token);
    };

    internal static void Configure(WebApplicationBuilder builder, bool anyAddress, string? ingress, bool session)
    {
        var config = builder.Configuration;
        if (ingress == null)
        {
            if (config.GetSection("Identity").Exists())
                throw new InvalidOperationException("Protected hosting requires KUGG_INGRESS_HOST.");
            if (anyAddress && !(session && config["DOTNET_RUNNING_IN_CONTAINER"] is "true" or "1"))
                throw new InvalidOperationException("--any-address requires a protected TLS ingress or a loopback-published local container session.");
            return;
        }

        string Required(string key)
        {
            var value = config["Identity:" + key];
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException($"Missing Identity__{key} for shared hosting.");
            return value;
        }
        if (Required("Provider") is not ("Keycloak" or "Entra"))
            throw new InvalidOperationException("Identity__Provider must be Keycloak or Entra.");
        var authority = Required("Authority");
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || uri.UserInfo.Length + uri.Query.Length + uri.Fragment.Length != 0)
            throw new InvalidOperationException("Identity__Authority must be an HTTPS issuer URL.");
        var audience = Required("Audience");
        var client = Required("ClientId");
        var secret = Required("ClientSecret");
        if (audience == client) throw new InvalidOperationException("Use a separate API audience and browser client ID.");

        builder.Services.AddDataProtection().SetApplicationName($"Kugg|{ingress}|{authority}|{client}");
        var revocations = config["Identity:RevocationsFile"];
        if (revocations != null && !Path.IsPathFullyQualified(revocations))
            throw new InvalidOperationException("Identity__RevocationsFile must be an absolute path.");
        builder.Services.AddSingleton(new RevokedSubjects(revocations));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RevokedSubjects>());
        var auth = builder.Services.AddAuthentication();
        ConfigureBrowser(auth, authority, client, secret);
        auth.AddJwtBearer(Bearer, options =>
        {
            options.Authority = authority;
            options.Audience = audience;
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
        });
    }

    private static void ConfigureBrowser(AuthenticationBuilder auth, string authority, string client, string secret)
    {
        auth
            .AddCookie(Cookie, options =>
            {
                options.Cookie.Name = "__Host-kugg";
                options.Cookie.Path = "/";
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.ExpireTimeSpan = TimeSpan.FromHours(1);
                options.SlidingExpiration = false;
            })
            .AddOpenIdConnect(Oidc, options =>
            {
                options.SignInScheme = Cookie;
                options.Authority = authority;
                options.ClientId = client;
                options.ClientSecret = secret;
                options.ResponseType = "code";
                options.UsePkce = true;
                options.MapInboundClaims = false;
            });
    }

    internal static async Task AuthorizeAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method) && request.Path.Value is "/health" or "/alive")
        {
            await next(context);
            return;
        }
        var runner = request.Path.StartsWithSegments("/api/runner");
        var bearer = runner || request.Path.StartsWithSegments(DashboardServer.McpPath) || request.Headers.ContainsKey("Authorization");
        var ticket = await context.AuthenticateAsync(bearer ? Bearer : Cookie);
        if (!ticket.Succeeded || ticket.Principal is not { } user)
        {
            if (!bearer && HttpMethods.IsGet(request.Method) && request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
                await context.ChallengeAsync(Oidc);
            else await context.ChallengeAsync(Bearer);
            return;
        }
        var access = SharedAccess.For(user, runner);
        if (access == null || !access.Allows(request))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        context.User = user;
        context.Features.Set<IAuthenticateResultFeature>(new Session { AuthenticateResult = ticket });
        context.Items[Verified] = access;
        await context.RequestServices.GetRequiredService<RevokedSubjects>()
            .ServeAsync(context, access, ticket.Properties?.ExpiresUtc, next);
    }

    private sealed class Session : IAuthenticateResultFeature
    {
        public AuthenticateResult? AuthenticateResult { get; set; }
    }

    internal static string? Starter(HttpContext? context)
    {
        if (context?.Items[Verified] is not SharedAccess) return null;
        var user = context.User;
        var owner = user.FindFirst("kugg_owner")?.Value;
        return string.IsNullOrWhiteSpace(owner) ? user.FindFirst("sub")!.Value : owner;
    }

    internal static string? VerifiedHome(HttpContext context, RunnerCall call) =>
        context.Items.ContainsKey(Verified) ? call.Home : null;

    internal static string? RunnerHint(HttpContext? context)
    {
        var id = context?.Request.Headers[RunnerLimits.RunnerHeader].ToString();
        return context?.Items[Verified] is SharedAccess && !string.IsNullOrEmpty(id)
            ? RunnerLimits.RoutingId(BoundHome(context.User, id)) : id;
    }

    private static string BoundHome(ClaimsPrincipal user, string id)
    {
        // A token with reduced authority cannot renew an earlier grant or acknowledge its cleanup.
        var grants = user.Claims.Where(c => c.Type is "kugg_workspace" or "kugg_repository" or "kugg_owner")
            .OrderBy(c => c.Type, StringComparer.Ordinal).ThenBy(c => c.Value, StringComparer.Ordinal)
            .Select(c => new { c.Type, c.Value });
        var key = System.Text.Json.JsonSerializer.Serialize(new
        {
            Issuer = user.FindFirst("iss")?.Value, Subject = user.FindFirst("sub")!.Value, id,
            Team = user.HasClaim("roles", "Kugg.TeamRunner"), grants
        });
        return "worker:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
    }

    internal static bool BindRunner(HttpContext context, RunnerCall call, out RunnerCall bound)
    {
        bound = call;
        if (context.Items[Verified] is not SharedAccess access) return true;
        var user = context.User;
        var owners = user.FindAll("kugg_owner").Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).ToArray();
        var repos = user.FindAll("kugg_repository").Select(c => c.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var team = user.HasClaim("roles", "Kugg.TeamRunner");
        if (string.IsNullOrWhiteSpace(call.Home) || call.Team && !team) return false;
        if (!team && owners.Length == 0) return false;
        if ((call.Owners ?? []).Any(name => !owners.Contains(name))) return false;
        if ((call.Repositories ?? []).Any(repo => !repos.Contains(repo))) return false;
        if (call.CheckoutOwners?.Any(pair => !owners.Contains(pair.Value) || !repos.Contains(pair.Key)) == true) return false;

        // A caller can distinguish its own machines, but cannot address another subject's grant
        // or impersonate the server's local filesystem. Reports omit take-only fields.
        var home = BoundHome(user, RunnerLimits.RoutingId(call.Home));
        bound = call with { AllowedWorkspaces = access.Workspaces, Home = home, Team = team, Owners = team ? [] : owners, Repositories = call.Repositories ?? [] };
        return call.Assignment == null || context.RequestServices.GetRequiredService<RunnerQueue>().OwnsGrant(call.Assignment, home);
    }
}
