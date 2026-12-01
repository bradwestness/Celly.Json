# ASP.NET Core Integration (`Celly.Json.AspNetCore`)

`Celly.Json.AspNetCore` integrates `Celly.Json` into ASP.NET Core with zero third-party dependencies beyond `Celly.Json` and `Microsoft.AspNetCore.App` (fully NativeAOT and trimming compatible).

## Installation

```bash
dotnet add package Celly.Json.AspNetCore
```

## Service Registration

Register `CelEnv`, `CelJsonOptions`, `ICelProgramCache`, and `CelAuthorizationHandler` in `Program.cs`:

```csharp
builder.Services.AddCellyJson(options =>
{
    options.MaxCachedPrograms = 1024;
    options.MaxJsonBodyBytes = 1024 * 1024; // 1 MiB cap when buffering JSON bodies
});
```

---

## Lazy `HttpContextActivation`

Expressions evaluated in authorization policies and endpoint filters receive a lazy `HttpContextActivation` with three root variables:

| Root Variable | Fields / Indexing |
| :--- | :--- |
| `request` | `method`, `path`, `scheme`, `host`, `contentType`, `headers['X-Tenant']`, `query['page']`, `route['id']` |
| `user` | `authenticated`, `name`, `authenticationType`, `roles` (supports `'admin' in user.roles`), `claims['dept']` |
| `body` | Lazily adapted JSON request body (when `parseJsonBody: true`; automatically buffered and rewound so downstream handlers can still read it) |

---

## CEL Authorization Policies (`AddCelPolicy`)

```csharp
builder.Services.AddAuthorizationBuilder()
    .AddCelPolicy(
        "CanRefund",
        "user.authenticated && ('admin' in user.roles || (body.amount < 100 && user.claims['dept'] == 'support'))",
        parseJsonBody: true);

app.MapPost("/refunds", HandleRefund).RequireAuthorization("CanRefund");
```

---

## Minimal API Endpoint Filters (`.RequireCel(...)`)

Guard any endpoint or route group with a boolean CEL expression:

```csharp
app.MapPost("/orders", CreateOrder)
   .RequireCel(
       "body.total > 0 && body.items.all(i, i.qty > 0)",
       failureStatusCode: StatusCodes.Status400BadRequest,
       failureMessage: "Order total and item quantities must be positive.");
```

---

## Zero-Copy `CelValue` JSON Responses (`Results.Extensions.CelJson`)

Stream any `CelValue` directly to `HttpResponse.BodyWriter` via `Utf8JsonWriter` without allocating intermediate strings or byte arrays:

```csharp
app.MapPost("/eval", (CelProgram program, JsonDocument payload) =>
{
    var result = program.EvalJson(payload);
    return Results.Extensions.CelJson(result);
});
```

---

## Minimal API Query Binders (`CelFilter`, `CelOrderBy`) & `ProblemDetails`

Bind `?filter=...` and `?orderBy=...` (or `?order_by=...`) directly in Minimal API handler signatures via `BindAsync`, with automatic `400 Bad Request` validation against your DI-registered `CelEnv` (and attach `.WithCelProblemDetails()` to turn binding, evaluation, or `Celly.Json.Query` translation errors into RFC 9457 `ProblemDetails`):

```csharp
app.MapGet("/orders", (CelFilter filter, CelOrderBy orderBy, AppDbContext db) =>
{
    IQueryable<Order> q = db.Orders;
    if (filter.HasValue) q = q.WhereCel(filter.Ast!);
    if (orderBy.HasValue) q = q.OrderByCel(orderBy.RawExpression!);
    return q.ToListAsync();
}).WithCelProblemDetails();
```

---

## Built-in Observability (Metrics & Tracing)

`Celly.Json.AspNetCore` emits zero-dependency `System.Diagnostics.Metrics.Meter` metrics and `ActivitySource` spans that work natively with OpenTelemetry:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter(CellyAspNetCoreTelemetry.MeterName))
    .WithTracing(t => t.AddSource(CellyAspNetCoreTelemetry.ActivitySourceName));
```

| Signal | Name | Tags |
| :--- | :--- | :--- |
| Counter | `celly.aspnetcore.evaluations` | `celly.source` (`authorization` / `endpoint_filter`), `celly.outcome` (`allowed` / `denied` / `error`) |
| Histogram | `celly.aspnetcore.evaluation.duration` (`ms`) | `celly.source`, `celly.outcome` |
| Counter | `celly.aspnetcore.program_cache.lookups` | `celly.cache.result` (`hit` / `miss`) |
| Counter | `celly.aspnetcore.limit_rejections` | `celly.source`, `celly.limit_type` (`eval_limits` / `cost_budget`) |
| Activity | `celly.eval` | `celly.source`, `celly.parse_json_body`, `celly.outcome` |

## Static Cost-Budget Endpoint Filter (`WithCelCostLimit`)

Protect Minimal API endpoints accepting user-supplied `?filter=` or `?orderBy=` expressions by estimating static CEL cost with `JsonSchemaTypeProvider.CostEstimator` before execution:

```csharp
var provider = JsonSchemaTypeProvider.FromJson(schemaJson);
CelEnv schemaEnv = JsonSchemaEnv.Create(schemaJson);

builder.Services.AddSingleton(schemaEnv);
builder.Services.AddSingleton(provider.CostEstimator);

app.MapGet("/orders", (CelFilter filter, CelOrderBy orderBy) => Results.Ok())
    .WithCelProblemDetails()
    .WithCelCostLimit(maxCost: 150);
```

Over-budget or unbounded expressions are rejected with an RFC 9457 `422 Unprocessable Entity` `ProblemDetails` response containing `maxAllowedCost`, `estimatedMaxCost`, and `isUnbounded` extensions, and increment the `celly.aspnetcore.limit_rejections` metric with `celly.limit_type = "cost_budget"`.

## Declarative Response Shaping with `CelFields`

Bind AIP-157 `?fields=id,user.name,items.price` directly in Minimal API handlers and stream projected or role-redacted JSON straight to `HttpResponse.BodyWriter` via `CelJsonProjectedHttpResult` (zero intermediate DOM allocation):

```csharp
var piiFields = new HashSet<string> { "user.ssn", "payment.cardNumber" };

app.MapGet("/orders/{id}", (string id, CelFields fields, ClaimsPrincipal user) =>
{
    using JsonDocument orderDoc = LoadOrderJson(id);
    CelJsonProjectionOptions projection = fields.ToProjectionOptionsForUser(
        user,
        redactPaths: piiFields,
        unredactedRoles: ["admin", "compliance"]);

    return Results.Extensions.CelProjectedJson(orderDoc.RootElement, projection);
}).WithCelProblemDetails();
```

Use `fields.Intersect(allowedPaths)` or `fields.Except(deniedPaths)` to enforce per-role field allowlists/denylists before projection. `CelJsonProjectedHttpResult` clones the source `JsonElement` defensively so callers can safely dispose `JsonDocument` immediately.

## Built-in OpenAPI Parameter Metadata

`CelFilter`, `CelOrderBy`, and `CelFields` all implement `IEndpointParameterMetadataProvider`, automatically attaching `CelQueryParameterMetadata` (`ParameterName`, `Kind`, `SchemaType`, `Description`, `Example`) to Minimal API endpoint metadata for .NET 10 OpenAPI document transformers.
