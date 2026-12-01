# Database Query Translation (`Celly.Json.Query`)

`Celly.Json.Query` translates safe, user-authored CEL filter expressions into **parameterized database queries** for JSON documents — with **zero database driver dependencies** and full NativeAOT compatibility.

## Installation

```bash
dotnet add package Celly.Json.Query
```

## Supported Targets

| Target | Translator / Dialect | Output |
| :--- | :--- | :--- |
| **Azure Cosmos DB (NoSQL)** | `CelQueryDialects.Cosmos` | Parameterized Cosmos SQL (`WHERE` + `Parameters`) |
| **PostgreSQL (`jsonb`)** | `CelQueryDialects.PostgresJsonb` | Parameterized PostgreSQL `jsonb` SQL |
| **SQL Server 2022+ (`JSON` / `NVARCHAR`)** | `CelQueryDialects.SqlServer` | Parameterized `JSON_VALUE` / `OPENJSON` SQL |
| **SQLite (`json1`)** | `CelQueryDialects.Sqlite` | Parameterized `json_extract` / `json_each` SQL |
| **MySQL 8+ / MariaDB (`JSON`)** | `CelQueryDialects.MySql` | Parameterized `->>` / `JSON_CONTAINS` / `JSON_LENGTH` / `JSON_TABLE` SQL |
| **MongoDB** | `MongoFilterTranslator` | MongoDB Extended JSON filter document |
| **EF Core / `IQueryable<T>` (LINQ)** | `CelLinqExpressionTranslator` / `.WhereCel(...)` | Strongly-typed `Expression<Func<T, bool>>` (EF Core, `ToJson()`, Cosmos/Mongo LINQ, LINQ-to-Objects) |
| **Custom SQL Dialect** | Implement `ICelQueryDialect` | Any JSON-capable SQL database |

---

## Translating CEL to Parameterized SQL

All literal values are automatically extracted into parameters (`@p0`, `@p1`, ...) to prevent SQL injection:

```csharp
using Celly.Json.Query;

// Azure Cosmos DB
CelSqlQuery cosmos = CelSqlQueryTranslator.Translate(
    "user.age >= 18 && 'admin' in user.roles && items.exists(i, i.price >= 50)",
    CelQueryDialects.Cosmos,
    rootSource: "c");

// cosmos.ToSelectSql("c") ->
// SELECT * FROM c WHERE (((c.user.age >= @p0) AND ARRAY_CONTAINS(c.user.roles, @p1))
//   AND EXISTS(SELECT VALUE _e0 FROM _e0 IN c.items WHERE (_e0.price >= @p2)))
// cosmos.Parameters -> [(@p0, 18), (@p1, "admin"), (@p2, 50)]
```

### PostgreSQL `jsonb`, SQL Server, and SQLite

Swap only the dialect and column name:

```csharp
CelSqlQuery pg = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.PostgresJsonb, rootSource: "doc");
CelSqlQuery mssql = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.SqlServer, rootSource: "doc");
CelSqlQuery sqlite = CelSqlQueryTranslator.Translate(expr, CelQueryDialects.Sqlite, rootSource: "doc");
```

In `PostgresJsonbDialect`, homogeneous constant `in [...]` list literals (such as `tier in ['pro', 'enterprise']` or `age in [18, 25, 32]`) are translated to a single typed array parameter (`= ANY(@p0)` with `string[]`, `long[]`, `double[]`, or `bool[]`) for better PostgreSQL query-plan caching and fewer parameters.

For tables with a PostgreSQL `jsonb_path_ops` GIN index (`CREATE INDEX ON docs USING GIN (doc jsonb_path_ops)`), use `CelQueryDialects.PostgresJsonbGin` (or `new PostgresJsonbDialect(useGinContainment: true)`) to emit parameterized `@>` containment predicates (`(doc @> CAST(@p0 AS jsonb))`) for constant equality and constant-in-array checks.

### Combining with `JsonSchemaEnv`

Pass a schema-backed `CelEnv` to `Translate(...)` to validate field paths and resolve ambiguous functions (`size(string)` vs. `size(array)`, `'k' in map` vs. `v in array`) before hitting your database:

```csharp
CelEnv env = JsonSchemaEnv.Create(orderSchema);
CelSqlQuery query = CelSqlQueryTranslator.Translate("size(name) > 3 && size(roles) >= 1", CelQueryDialects.Cosmos, env);
```

---

## Translating CEL to MongoDB Filter JSON

```csharp
string filterJson = MongoFilterTranslator.Translate(
    "user.age >= 18 && 'admin' in user.roles && items.exists(i, i.price >= 50)");

// {"\$and":[{"\$and":[{"user.age":{"\$gte":18}},{"user.roles":"admin"}]},{"items":{"\$elemMatch":{"price":{"\$gte":50}}}}]}
```

Pass `filterJson` directly to `new JsonFilterDefinition<BsonDocument>(filterJson)` in `MongoDB.Driver` (or any MongoDB client).

---

## Translating CEL to Entity Framework Core & `IQueryable<T>` LINQ

Translate CEL expressions into strongly-typed `Expression<Func<T, bool>>` trees with zero ORM dependencies — works with EF Core (relational tables, navigation collections, and `OwnsOne(...).ToJson()` JSON columns), Cosmos LINQ, MongoDB LINQ, Marten, and LINQ-to-Objects:

```csharp
using Celly.Json.Query;

// Extension methods on any IQueryable<T> (AIP-160 style filtering + sorting)
var matchingOrders = await dbContext.Orders
    .WhereCel("user.age >= 18 && user.active && items.exists(i, i.price >= 50 && i.qty > 0)")
    .OrderByCel("total desc, user.age asc")
    .ToListAsync();

// Or chain OrderByDescendingCel / ThenByCel / ThenByDescendingCel:
var sorted = dbContext.Orders
    .OrderByDescendingCel("total")
    .ThenByCel("user.name");

// SQL ORDER BY translation pairs with CelSqlQuery.ToSelectSql:
string orderBySql = CelSqlQueryTranslator.TranslateOrderBy("user.age desc, user.name asc", CelQueryDialects.PostgresJsonb, env, rootSource: "doc");
string fullSql = pg.ToSelectSql("docs", "id", orderBySql);

// Or get the compiled Expression<Func<Order, bool>> directly:
Expression<Func<Order, bool>> predicate =
    CelLinqExpressionTranslator.Translate<Order>("tier in ['pro', 'enterprise'] && total >= 100");
```

- Property binding checks `CelLinqMapping<T>` first, then `[CelPropertyName]` (skipping `[CelIgnore]`), then `[JsonPropertyName]`, then case-insensitive CLR property names.
- Automatically aligns CEL literals with C# `int`, `decimal`, `double`, `Enum` (by string name or numeric value), `Guid`, `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `timestamp(...)`, and `Nullable<T>` properties so EF Core generates index-friendly SQL.
- Annotated with `[RequiresUnreferencedCode]` / `[RequiresDynamicCode]` so `CelSqlQueryTranslator` and `MongoFilterTranslator` remain 100% NativeAOT-clean.

---

## Field Mapping & Query Safety Guardrails

When exposing CEL filters or sorting directly to API callers, decouple your public CEL field names from your internal entity/document schema and bound query complexity:

```csharp
// Strongly-typed LINQ mapper (flattening, computed expressions, strict allowlist)
var map = new CelLinqMapping<OrderEntity>(allowUnmapped: false)
    .Map("customerName", o => o.Customer.FullName)
    .Map("billing.amount", o => o.Total)
    .Map("itemCount", o => o.Items.Count);

// AST safety policy (works across LINQ, SQL, and MongoDB translators)
var policy = new CelQueryPolicy
{
    MaxAstDepth = 12,
    MaxInListSize = 50,
    MaxComprehensionDepth = 1,
    DeniedFields = new HashSet<string> { "passwordHash", "internal" },
};

var orders = await dbContext.Orders
    .WhereCel("customerName == 'Alice' && itemCount >= 2", policy: policy, mapping: map)
    .OrderByCel("itemCount desc", policy: policy, mapping: map)
    .ToListAsync();
```

For `CelSqlQueryTranslator` and `MongoFilterTranslator`, pass a `CelFieldMapping(allowUnmapped: false)` (supports exact path and prefix remapping, 100% NativeAOT-safe) alongside `CelQueryPolicy`:

```csharp
var fieldMap = new CelFieldMapping(allowUnmapped: false)
    .Map("customerName", "user.full_name")
    .Map("customer", "user");

CelSqlQuery pg = CelSqlQueryTranslator.Translate(
    "customerName == 'Alice' && customer.age >= 18",
    CelQueryDialects.PostgresJsonb,
    rootSource: "doc",
    policy: policy,
    mapping: fieldMap);
```

### Property Attributes & Binding Precedence

For simple model-level renames or hiding sensitive properties without affecting JSON serialization, annotate CLR properties directly with `[CelPropertyName]` and `[CelIgnore]`:

```csharp
public sealed class AccountEntity
{
    [CelPropertyName("handle")]
    [JsonPropertyName("user_name")]
    public string UserName { get; set; } = string.Empty;

    [CelIgnore]
    public string PasswordHash { get; set; } = string.Empty;
}

// Queries "handle" -> AccountEntity.UserName; referencing "passwordHash" throws CelQueryTranslationException.
var results = dbContext.Accounts.WhereCel("handle == 'ada'").ToList();
```

In `CelLinqExpressionTranslator`, resolution follows this exact precedence order:

1. **`CelQueryPolicy`** — validated first against the raw CEL AST before any mapping or binding.
2. **`CelLinqMapping<T>`** — checked before reflection/attributes; an explicit `.Map(...)` always wins (even over `[CelIgnore]` or `[CelPropertyName]`). When `allowUnmapped: false`, unmapped fields fail here.
3. **`[CelIgnore]`** — excludes the property from automatic reflection binding.
4. **`[CelPropertyName("...")]`** — exact ordinal match.
5. **`[JsonPropertyName("...")]`** — exact ordinal match.
6. **CLR property name** — case-insensitive fallback.

---

## Query & Expression Caching (`CelQueryCache`)

String-based translation APIs (`CelSqlQueryTranslator.Translate`, `TranslateOrderBy`, `MongoFilterTranslator.Translate`, `CelLinqExpressionTranslator.Translate`, `WhereCel`, `OrderByCel`, `ThenByCel`) automatically cache results in a bounded, thread-safe LRU cache (`CelQueryCache.Default`, 1,024 entries). Because `CelFieldMapping` and `CelLinqMapping<T>` are immutable, passing a new mapping instance always gets a distinct cache key and can never serve stale results.

You can pass a dedicated `CelQueryCache` instance (e.g., per-tenant or custom capacity), opt out with `CelQueryCache.Disabled`, or call `CelQueryCache.Default.Clear()`:

```csharp
// Cached automatically via CelQueryCache.Default:
var orders = await dbContext.Orders
    .WhereCel("tier in ['pro', 'enterprise'] && total >= 100", policy: policy, mapping: map)
    .ToListAsync();

// Opt out for high-cardinality one-off filters:
var oneOff = await dbContext.Orders
    .WhereCel($"externalId == '{requestId}'", cache: CelQueryCache.Disabled)
    .ToListAsync();

// Or use a dedicated bounded LRU cache:
var customCache = new CelQueryCache(maxEntries: 2048);
CelSqlQuery pg = CelSqlQueryTranslator.Translate("tier == 'pro'", CelQueryDialects.PostgresJsonb, rootSource: "doc", cache: customCache);
```


## Dynamic `SELECT` / AIP-157 Field-Mask Projection

Pair `Translate(...)` and `TranslateOrderBy(...)` with `CelSqlQueryTranslator.TranslateSelect(...)` to project only requested JSON paths from the database while enforcing `CelQueryPolicy` and `CelFieldMapping`:

```csharp
string selectList = CelSqlQueryTranslator.TranslateSelect(
    "id, user.name, user.age as age",
    CelQueryDialects.PostgresJsonb,
    env: schemaEnv,
    rootSource: "doc",
    policy: policy);

CelSqlQuery where = CelSqlQueryTranslator.Translate("user.age >= 18", CelQueryDialects.PostgresJsonb, schemaEnv, rootSource: "doc");
string orderBy = CelSqlQueryTranslator.TranslateOrderBy("user.age desc", CelQueryDialects.PostgresJsonb, schemaEnv, rootSource: "doc");

string sql = where.ToSelectSql("orders", selectList, orderBy);
```

## Case-Insensitive Search & Regex (`matches`)

| CEL Construct | PostgreSQL `jsonb` | Cosmos DB NoSQL | SQL Server / SQLite | MongoDB | EF Core / LINQ |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `s.containsIgnoreCase('x')` | `ILIKE ('%' \|\| escaped \|\| '%') ESCAPE '\'` | `CONTAINS(s, @p0, true)` | `LOWER(...)` + `CHARINDEX` / `instr` | `{"$regex":"...","$options":"i"}` | `s.ToLower().Contains(x.ToLower())` |
| `s.startsWithIgnoreCase('x')` | `ILIKE (escaped \|\| '%') ESCAPE '\'` | `STARTSWITH(s, @p0, true)` | `LOWER(...)` + prefix check | `{"$regex":"^...","$options":"i"}` | `s.ToLower().StartsWith(x.ToLower())` |
| `s.endsWithIgnoreCase('x')` | `ILIKE ('%' \|\| escaped) ESCAPE '\'` | `ENDSWITH(s, @p0, true)` | `LOWER(...)` + suffix check | `{"$regex":"...$","$options":"i"}` | `s.ToLower().EndsWith(x.ToLower())` |
| `s.lowerAscii()` / `s.toLower()` | `LOWER(s)` | `LOWER(s)` | `LOWER(s)` | — | `s.ToLower()` |
| `s.matches('^Ali.*')` | `(s ~ @p0)` | `RegexMatch(s, @p0)` | Throws `CelQueryTranslationException` | `{"$regex":"^Ali.*"}` | `Regex.IsMatch(s, pattern)` |

*(On MySQL 8+ / MariaDB, `s.matches('^Ali.*')` translates to `REGEXP_LIKE(s, @p0)`.)*

---

## Partial Evaluation & ABAC-to-SQL Pushdown

Use `CelPartialEvaluator` (`Celly.Json`) with `CelSqlQueryTranslator.TranslatePartial` (`Celly.Json.Query`) to fold known runtime context (such as `user.tenantId` and `user.roles`) into a simplified residual CEL AST and compose authorization policies with user `?filter=` expressions into a single parameterized SQL `WHERE` clause:

```csharp
using JsonDocument userCtx = JsonDocument.Parse("""{"user":{"tenantId":"acme","roles":["member"]}}""");

CelAbstractSyntax policyAst = CelEnv.Default.Parse("'admin' in user.roles || doc.tenantId == user.tenantId").Ast!;
CelAbstractSyntax filterAst = CelEnv.Default.Parse("doc.status == 'open' && doc.total >= 50").Ast!;
CelAbstractSyntax combined = CelPartialEvaluator.CombineAnd(policyAst, filterAst);

// Fold user context and push the residual predicate straight into PostgreSQL / MySQL / SQL Server / SQLite / Cosmos:
CelSqlQuery query = CelSqlQueryTranslator.TranslatePartial(
    combined,
    new JsonElementActivation(userCtx.RootElement),
    CelQueryDialects.PostgresJsonb,
    rootSource: "doc",
    stripRootVariable: "doc");
// Admin users short-circuit the tenant check away completely; non-admins get parameterized tenant + filter SQL!
```

---

## Keyset / Cursor Pagination from `ORDER BY`

Replace slow `OFFSET` scans on large tables with deterministic keyset `WHERE` predicates generated directly from AIP-160 ordering clauses:

```csharp
CelSqlQuery filter = CelSqlQueryTranslator.Translate("status == 'active'", CelQueryDialects.PostgresJsonb, rootSource: "doc");

// Uniform direction on PostgreSQL / MySQL / SQLite emits index-friendly row-value tuples:
// (((doc #>> '{"createdAt"}'), ((doc #>> '{"id"}')::bigint)) < (@p1, @p2))
// Mixed directions (e.g. "priority desc, id asc") or SQL Server / Cosmos emit the equivalent lexicographic disjunction.
CelSqlQuery keyset = CelSqlQueryTranslator.TranslateKeyset(
    "createdAt desc, id desc",
    cursorValues: [lastCreatedAt, lastId],
    CelQueryDialects.PostgresJsonb,
    direction: CelKeysetDirection.After,
    rootSource: "doc",
    parameterStartIndex: filter.Parameters.Count);

CelSqlQuery combined = filter.CombineAnd(keyset);
string orderBy = CelSqlQueryTranslator.TranslateOrderBy("createdAt desc, id desc", CelQueryDialects.PostgresJsonb, rootSource: "doc");
string sql = combined.ToSelectSql("orders", "*", orderBy);
```
