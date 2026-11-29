# Celly.Json.Query

Zero-dependency CEL-to-database query translator for **[Celly.Json](https://github.com/bradwestness/Celly.Json)**: compiles Google Common Expression Language (CEL) predicates into parameterized SQL, MongoDB filters, or strongly-typed EF Core / LINQ expression trees — with no database driver or ORM dependencies.

## Install

```bash
dotnet add package Celly.Json.Query
```

## Quick Start

### Entity Framework Core & LINQ (`IQueryable<T>.WhereCel`)

```csharp
using Celly.Json.Query;

// Works with EF Core relational tables, OwnsOne(...).ToJson() owned JSON columns,
// Cosmos/Mongo LINQ providers, and LINQ-to-Objects.
var highValueOrders = await db.Orders
    .WhereCel("order.total >= 100 && order.status == 'paid' && order.items.exists(i, i.qty > 1)", stripRootVariable: "order")
    .ToListAsync();
```

### Parameterized SQL Dialects (PostgreSQL JSONB, Cosmos DB, SQL Server, SQLite)

```csharp
using Celly.Json.Query;

// PostgreSQL jsonb
CelSqlQuery pg = CelSqlQueryTranslator.Translate(
    "user.age >= 18 && 'admin' in user.roles",
    CelQueryDialects.PostgresJsonb,
    rootSource: "doc");

// Azure Cosmos DB NoSQL
CelSqlQuery cosmos = CelSqlQueryTranslator.Translate(
    "user.age >= 18 && items.exists(i, i.price >= 50)",
    CelQueryDialects.Cosmos,
    rootSource: "c");

// SQL Server JSON (JSON_VALUE / OPENJSON) & SQLite JSON (json_extract / json_each)
CelSqlQuery sqlServer = CelSqlQueryTranslator.Translate("user.active == true", CelQueryDialects.SqlServer, rootSource: "doc");
CelSqlQuery sqlite = CelSqlQueryTranslator.Translate("user.active == true", CelQueryDialects.Sqlite, rootSource: "doc");
```

### MongoDB Filter JSON

```csharp
using Celly.Json.Query;

string mongoFilter = MongoFilterTranslator.Translate(
    "user.age >= 18 && 'admin' in user.roles && items.exists(i, i.price >= 50)");
```

## Documentation

- Query Translation Guide: **[Database Query Translation](https://github.com/bradwestness/Celly.Json/wiki/Database-Query-Translation)**
- Full Wiki: **[Celly.Json Wiki](https://github.com/bradwestness/Celly.Json/wiki)**
- Release History: **[CHANGELOG.md](https://github.com/bradwestness/Celly.Json/blob/main/CHANGELOG.md)**
- Source & Issues: **[github.com/bradwestness/Celly.Json](https://github.com/bradwestness/Celly.Json)**

## License

Licensed under the [MIT License](https://github.com/bradwestness/Celly.Json/blob/main/LICENSE).
