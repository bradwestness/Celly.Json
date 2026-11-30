using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Celly.Json.Query.Tests;

public sealed class CelQueryPolicyAndMappingTests : IDisposable
{
    private sealed class OrderEntity
    {
        public int Id { get; set; }
        public string InternalSecret { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public CustomerInfo Customer { get; set; } = new();
        public List<LineItemEntity> Items { get; set; } = [];
    }

    private sealed class CustomerInfo
    {
        public string FullName { get; set; } = string.Empty;
        public int Age { get; set; }
        public string? Email { get; set; }
    }

    private sealed class LineItemEntity
    {
        public int Id { get; set; }
        public int OrderId { get; set; }
        public int Price { get; set; }
    }

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        public DbSet<OrderEntity> Orders => Set<OrderEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OrderEntity>(e =>
            {
                e.OwnsOne(o => o.Customer);
                e.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId);
            });
        }
    }

    private readonly SqliteConnection _connection;
    private readonly TestDbContext _db;

    public CelQueryPolicyAndMappingTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<TestDbContext> options = new DbContextOptionsBuilder<TestDbContext>()
            .UseSqlite(_connection)
            .Options;

        _db = new TestDbContext(options);
        _db.Database.EnsureCreated();

        _db.Orders.AddRange(
            new OrderEntity
            {
                Id = 1,
                InternalSecret = "sec-1",
                Total = 150m,
                Customer = new CustomerInfo { FullName = "Alice", Age = 32, Email = "alice@example.com" },
                Items = [new LineItemEntity { Price = 50 }, new LineItemEntity { Price = 100 }],
            },
            new OrderEntity
            {
                Id = 2,
                InternalSecret = "sec-2",
                Total = 40m,
                Customer = new CustomerInfo { FullName = "Bob", Age = 19, Email = null },
                Items = [new LineItemEntity { Price = 40 }],
            });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public void QueryPolicy_EnforcesDepthListSizeComprehensionAndFieldLists()
    {
        var policy = new CelQueryPolicy
        {
            MaxAstDepth = 6,
            MaxInListSize = 3,
            MaxComprehensionDepth = 1,
            AllowedFields = new HashSet<string>(StringComparer.Ordinal) { "tier", "user.age", "items.price" },
            DeniedFields = new HashSet<string>(StringComparer.Ordinal) { "secret", "internal" },
        };

        // Allowed expressions pass
        CelSqlQuery ok = CelSqlQueryTranslator.Translate(
            "tier in ['a', 'b', 'c'] && user.age >= 18 && items.exists(i, i.price >= 50)",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            policy: policy);
        Assert.NotEmpty(ok.WhereClause);

        // MaxInListSize exceeded
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("tier in ['a', 'b', 'c', 'd']", CelQueryDialects.PostgresJsonb, policy: policy));

        // MaxAstDepth exceeded
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("((((((tier == 'a')) && tier == 'b') && tier == 'c') && tier == 'd') && tier == 'e') && tier == 'f'", CelQueryDialects.PostgresJsonb, policy: policy));

        // MaxComprehensionDepth = 0 blocks comprehensions
        var noCompPolicy = new CelQueryPolicy { MaxComprehensionDepth = 0 };
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("items.exists(i, i.price > 0)", CelQueryDialects.PostgresJsonb, policy: noCompPolicy));

        // Denied field & denied prefix
        var denyOnly = new CelQueryPolicy
        {
            DeniedFields = new HashSet<string>(StringComparer.Ordinal) { "passwordHash", "internal" },
        };
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("passwordHash == 'x'", CelQueryDialects.PostgresJsonb, policy: denyOnly));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("internal.auditNote == 'x'", CelQueryDialects.PostgresJsonb, policy: denyOnly));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("internal['auditNote'] == 'x'", CelQueryDialects.PostgresJsonb, policy: denyOnly));

        // Disallowed field in AllowedFields (including with stripRootVariable)
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("d.user.email == 'x'", CelQueryDialects.PostgresJsonb, stripRootVariable: "d", policy: policy));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateOrderBy("user.email desc", CelQueryDialects.PostgresJsonb, policy: policy));

        // Default policy allows everything
        Assert.NotEmpty(CelSqlQueryTranslator.Translate("anything == 1", CelQueryDialects.PostgresJsonb, policy: CelQueryPolicy.Default).WhereClause);
    }

    [Fact]
    public void FieldMapping_RemapsSqlOrderByAndMongoPathsAndEnforcesStrictMode()
    {
        var map = new CelFieldMapping(allowUnmapped: false)
            .Map("customerName", "user.full_name")
            .Map("customer", "user")
            .Map("plan", ["billing", "plan_tier"]);

        // SQL WHERE with exact, prefix, and explicit-segment mappings
        CelSqlQuery pg = CelSqlQueryTranslator.Translate(
            "customerName == 'Alice' && customer.age >= 18 && plan == 'pro'",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            mapping: map);

        Assert.Contains("doc #>> '{\"user\",\"full_name\"}'", pg.WhereClause, StringComparison.Ordinal);
        Assert.Contains("doc #>> '{\"user\",\"age\"}'", pg.WhereClause, StringComparison.Ordinal);
        Assert.Contains("doc #>> '{\"billing\",\"plan_tier\"}'", pg.WhereClause, StringComparison.Ordinal);

        // SQL ORDER BY with mapping
        string orderBy = CelSqlQueryTranslator.TranslateOrderBy(
            "customerName asc, customer.age desc",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc",
            mapping: map);
        Assert.Contains("{\"user\",\"full_name\"}", orderBy, StringComparison.Ordinal);
        Assert.Contains("{\"user\",\"age\"}", orderBy, StringComparison.Ordinal);

        // MongoDB filter with mapping
        string mongo = MongoFilterTranslator.Translate(
            "customerName == 'Alice' && customer.age >= 18 && plan == 'pro'",
            mapping: map);
        Assert.Contains("\"user.full_name\":\"Alice\"", mongo, StringComparison.Ordinal);
        Assert.Contains("\"user.age\":{\"$gte\":18}", mongo, StringComparison.Ordinal);
        Assert.Contains("\"billing.plan_tier\":\"pro\"", mongo, StringComparison.Ordinal);

        // Strict allowUnmapped: false rejects unmapped fields in both SQL and Mongo
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("internalSecret == 'x'", CelQueryDialects.PostgresJsonb, mapping: map));
        Assert.Throws<CelQueryTranslationException>(() =>
            MongoFilterTranslator.Translate("internalSecret == 'x'", mapping: map));

        // Immutable copy-on-write: adding a mapping does not mutate the original instance
        CelFieldMapping extended = map.Map("extra", "meta.extra");
        Assert.NotSame(map, extended);
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.Translate("extra == 'x'", CelQueryDialects.PostgresJsonb, mapping: map));
        Assert.Contains("{\"meta\",\"extra\"}", CelSqlQueryTranslator.Translate("extra == 'x'", CelQueryDialects.PostgresJsonb, rootSource: "doc", mapping: extended).WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void LinqMapping_FlattensComputedFieldsAndEnforcesStrictAllowlistOnEfCore()
    {
        var map = new CelLinqMapping<OrderEntity>()
            .Map("customerName", o => o.Customer.FullName)
            .Map("customer.email", o => o.Customer.Email)
            .Map("billing.amount", o => o.Total)
            .Map("itemCount", o => o.Items.Count)
            .Map("lineItems", o => o.Items)
            .AllowUnmappedProperties(false);

        int[] matched = _db.Orders
            .WhereCel(
                "customerName == 'Alice' && has(customer.email) && billing.amount >= 100 && itemCount == 2 && lineItems.exists(i, i.price >= 100)",
                mapping: map)
            .OrderByCel("itemCount desc, customerName asc", mapping: map)
            .Select(o => o.Id)
            .ToArray();

        Assert.Equal([1], matched);

        // Unmapped internal entity properties are blocked in strict mode
        Assert.Throws<CelQueryTranslationException>(() =>
            _db.Orders.WhereCel("internalSecret == 'sec-1'", mapping: map));
        Assert.Throws<CelQueryTranslationException>(() =>
            _db.Orders.WhereCel("customer.age >= 18", mapping: map));
        Assert.Throws<CelQueryTranslationException>(() =>
            _db.Orders.OrderByCel("internalSecret asc", mapping: map));

        // Composing policy + mapping together
        var policy = new CelQueryPolicy { MaxComprehensionDepth = 0 };
        Assert.Throws<CelQueryTranslationException>(() =>
            _db.Orders.WhereCel("lineItems.exists(i, i.price >= 50)", policy: policy, mapping: map));
    }

    private sealed class AttributedAccount
    {
        [CelPropertyName("handle")]
        [JsonPropertyName("user_name")]
        public string UserName { get; set; } = string.Empty;

        [CelIgnore]
        public string PasswordHash { get; set; } = string.Empty;
    }

    [Fact]
    public void CelPropertyNameAndCelIgnoreAttributes_AreRespected()
    {
        AttributedAccount[] accounts =
        [
            new() { UserName = "ada", PasswordHash = "hash1" },
            new() { UserName = "grace", PasswordHash = "hash2" },
        ];

        // [CelPropertyName] binds "handle"
        AttributedAccount[] matched = accounts.AsQueryable()
            .WhereCel("handle == 'ada'")
            .ToArray();
        Assert.Single(matched);
        Assert.Equal("ada", matched[0].UserName);

        // [CelIgnore] blocks querying PasswordHash
        Assert.Throws<CelQueryTranslationException>(() =>
            accounts.AsQueryable().WhereCel("passwordHash == 'hash1'"));
    }
}
