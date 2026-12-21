using Kugg.Domain.Cards;
using Kugg.Features.Repositories;
using Kugg.Features.Runners;
using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;

namespace Kugg.Dashboard.Infrastructure.Hosting;

public sealed partial class DashboardServer
{
    private readonly LocalAccess _access = new();
    private readonly string _cookieValue = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    private async Task<bool> LocalAuthorizedAsync(HttpContext context, string key)
    {
        var request = context.Request;
        var response = context.Response;
        if (request.Path.Value is "/health" or "/alive" && HttpMethods.IsGet(request.Method)) return true;
        var cookie = "kugg-local-" + port;
        var proof = request.Headers[LocalAccess.Header].ToString();
        if (request.Path == "/local-login")
        {
            response.Headers.CacheControl = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            if (HttpMethods.IsGet(request.Method))
            {
                response.ContentType = "text/html;charset=utf-8";
                await response.WriteAsync("""
                    <!doctype html><meta charset="utf-8"><title>Open Kugg</title>
                    <p>Open this dashboard with <code>kugg dashboard</code> to sign in.</p>
                    <script>
                    const [ticket,next] = location.hash.slice(1).split('&')
                    history.replaceState(null,'','/local-login')
                    if(ticket) fetch('/local-login',{method:'POST',headers:{'X-Kugg-Local':ticket}}).then(r=>{
                      if (!r.ok) return
                      const url = new URL(decodeURIComponent(next||'/'),location.origin)
                      location.replace(url.origin===location.origin && url.protocol===location.protocol ? url.href : '/')
                    })
                    </script>
                    """);
            }
            else if (HttpMethods.IsPost(request.Method) && _access.Accept(key, "browser", proof))
            {
                response.Cookies.Append(cookie, _cookieValue, new CookieOptions
                    { HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/" });
                response.StatusCode = StatusCodes.Status204NoContent;
            }
            else response.StatusCode = StatusCodes.Status401Unauthorized;
            return false;
        }
        if (_access.Accept(key, request.Method + " " + request.Path + request.QueryString, proof)) return true;
        if (proof.Length == 0 && request.Cookies[cookie] == _cookieValue &&
            (request.Headers.Origin.Count == 0 || Context.SameOrigin(request))) return true;
        response.StatusCode = StatusCodes.Status401Unauthorized;
        await response.WriteAsync("Open this local server with kugg dashboard to sign in.");
        return false;
    }
}
