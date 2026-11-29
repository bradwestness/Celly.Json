# Celly.Json.AspNetCore

ASP.NET Core integration for **[Celly.Json](https://github.com/bradwestness/Celly.Json)**: lazy `HttpContext` CEL activations, authorization policies, Minimal API endpoint filters, compiled expression caching, and zero-copy `Utf8JsonWriter` `IResult` responses.

## Install

```bash
dotnet add package Celly.Json.AspNetCore
```

## Quick Start

```csharp
using Celly.Json.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddCellyJson();
builder.Services.AddAuthorizationBuilder()
    .AddCelPolicy("AdminRegion", "user.authenticated && 'admin' in user.roles && route.region == 'us'");

var app = builder.Build();

// Authorization policy backed by CEL
app.MapGet("/regions/{region}/orders", () => Results.Ok())
    .RequireAuthorization("AdminRegion");

// Inline Minimal API endpoint filter
app.MapGet("/admin/metrics", () => Results.Ok())
    .RequireCel("user.authenticated && 'admin' in user.roles");

// Zero-copy CelValue JSON response
app.MapGet("/eval", (ICelProgramCache cache) =>
{
    var program = cache.GetOrCompile("{'ok': true, 'count': 42}");
    var value = program.Eval(new Dictionary<string, object?>());
    return Results.Extensions.CelJson(value);
});

app.Run();
```

## Documentation

- ASP.NET Core Guide: **[ASP.NET Core Integration](https://github.com/bradwestness/Celly.Json/wiki/ASP.NET-Core-Integration)**
- Full Wiki: **[Celly.Json Wiki](https://github.com/bradwestness/Celly.Json/wiki)**
- Release History: **[CHANGELOG.md](https://github.com/bradwestness/Celly.Json/blob/main/CHANGELOG.md)**
- Source & Issues: **[github.com/bradwestness/Celly.Json](https://github.com/bradwestness/Celly.Json)**

## License

Licensed under the [MIT License](https://github.com/bradwestness/Celly.Json/blob/main/LICENSE).
