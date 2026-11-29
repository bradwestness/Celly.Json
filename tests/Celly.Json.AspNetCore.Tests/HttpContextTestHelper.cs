using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace Celly.Json.AspNetCore.Tests;

internal static class HttpContextTestHelper
{
    public static DefaultHttpContext Create(
        string method = "POST",
        string path = "/orders/42",
        string? jsonBody = null,
        string? tenantHeader = "acme",
        string? userName = "alice",
        string[]? roles = null,
        (string Type, string Value)[]? claims = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("api.example.com");
        context.Request.Path = path;
        context.Request.QueryString = new QueryString("?page=2&sort=desc");
        context.Request.RouteValues["id"] = "42";

        if (tenantHeader is not null)
        {
            context.Request.Headers["X-Tenant"] = tenantHeader;
        }

        if (jsonBody is not null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(jsonBody);
            context.Request.ContentType = "application/json; charset=utf-8";
            context.Request.ContentLength = bytes.Length;
            context.Request.Body = new MemoryStream(bytes);
        }

        if (userName is not null)
        {
            var identityClaims = new List<Claim> { new(ClaimTypes.Name, userName) };
            if (roles is not null)
            {
                foreach (string r in roles)
                {
                    identityClaims.Add(new Claim(ClaimTypes.Role, r));
                }
            }

            if (claims is not null)
            {
                foreach ((string type, string val) in claims)
                {
                    identityClaims.Add(new Claim(type, val));
                }
            }

            context.User = new ClaimsPrincipal(new ClaimsIdentity(identityClaims, "Bearer"));
        }

        return context;
    }
}
