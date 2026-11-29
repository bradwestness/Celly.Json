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
| **MongoDB** | `MongoFilterTranslator` | MongoDB Extended JSON filter document |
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
