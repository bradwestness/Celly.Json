using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Celly.Json.Query.Tests;

public sealed class CelLinqExpressionTranslatorTests : IDisposable
{
    private enum OrderStatus
    {
        Pending = 0,
        Shipped = 1,
        Delivered = 2,
        Cancelled = 3,
    }

    private static readonly Guid s_aliceExternalId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid s_bobExternalId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid s_charlieExternalId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly Guid s_dianaExternalId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    private sealed class OrderEntity
    {
        public int Id { get; set; }
        public string Tier { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public double? Score { get; set; }
        public OrderStatus Status { get; set; }
        public Guid ExternalId { get; set; }
        public DateTime CreatedAt { get; set; }
        public UserInfo User { get; set; } = new();
        public List<LineItemEntity> Items { get; set; } = [];
    }

    private sealed class UserInfo
    {
        [JsonPropertyName("full_name")]
        public string Name { get; set; } = string.Empty;
        public int Age { get; set; }
        public bool Active { get; set; }
        public string? Email { get; set; }
    }

    private sealed class LineItemEntity
    {
        public int Id { get; set; }
        public int OrderId { get; set; }
        public string Sku { get; set; } = string.Empty;
        public int Price { get; set; }
        public int Qty { get; set; }
    }

    private sealed class JsonOrderEntity
    {
        public int Id { get; set; }
        public JsonOrderPayload Payload { get; set; } = new();
    }

    private sealed class JsonOrderPayload
    {
        public string CustomerName { get; set; } = string.Empty;
        public int Age { get; set; }
        public bool Active { get; set; }
    }

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        public DbSet<OrderEntity> Orders => Set<OrderEntity>();
        public DbSet<JsonOrderEntity> JsonOrders => Set<JsonOrderEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OrderEntity>(e =>
            {
                e.OwnsOne(o => o.User);
                e.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId);
            });

            modelBuilder.Entity<JsonOrderEntity>(e =>
            {
                e.OwnsOne(o => o.Payload, b => b.ToJson());
            });
        }
    }

    private readonly SqliteConnection _connection;
    private readonly TestDbContext _db;

    public CelLinqExpressionTranslatorTests()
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
                Tier = "enterprise",
                Total = 110.0m,
                Score = 95.5,
                Status = OrderStatus.Shipped,
                ExternalId = s_aliceExternalId,
                CreatedAt = new DateTime(2026, 3, 15, 10, 0, 0, DateTimeKind.Utc),
                User = new UserInfo { Name = "Alice", Age = 32, Active = true, Email = "alice@example.com" },
                Items = [new LineItemEntity { Sku = "A1", Price = 25, Qty = 2 }, new LineItemEntity { Sku = "B2", Price = 60, Qty = 1 }],
            },
            new OrderEntity
            {
                Id = 2,
                Tier = "free",
                Total = 50.0m,
                Score = null,
                Status = OrderStatus.Pending,
                ExternalId = s_bobExternalId,
                CreatedAt = new DateTime(2025, 11, 1, 8, 30, 0, DateTimeKind.Utc),
                User = new UserInfo { Name = "Bob", Age = 17, Active = true, Email = null },
                Items = [new LineItemEntity { Sku = "C3", Price = 10, Qty = 5 }],
            },
            new OrderEntity
            {
                Id = 3,
                Tier = "pro",
                Total = 110.0m,
                Score = 82.0,
                Status = OrderStatus.Delivered,
                ExternalId = s_charlieExternalId,
                CreatedAt = new DateTime(2026, 6, 20, 14, 0, 0, DateTimeKind.Utc),
                User = new UserInfo { Name = "Charlie", Age = 45, Active = false, Email = "charlie@example.com" },
                Items = [new LineItemEntity { Sku = "D4", Price = 120, Qty = 0 }, new LineItemEntity { Sku = "E5", Price = 55, Qty = 2 }],
            },
            new OrderEntity
            {
                Id = 4,
                Tier = "pro",
                Total = 90.0m,
                Score = 88.5,
                Status = OrderStatus.Cancelled,
                ExternalId = s_dianaExternalId,
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                User = new UserInfo { Name = "Diana", Age = 28, Active = true, Email = null },
                Items = [new LineItemEntity { Sku = "F6", Price = 30, Qty = 3 }],
            });

        _db.JsonOrders.AddRange(
            new JsonOrderEntity { Id = 1, Payload = new JsonOrderPayload { CustomerName = "Alice", Age = 32, Active = true } },
            new JsonOrderEntity { Id = 2, Payload = new JsonOrderPayload { CustomerName = "Bob", Age = 17, Active = true } },
            new JsonOrderEntity { Id = 3, Payload = new JsonOrderPayload { CustomerName = "Charlie", Age = 45, Active = false } });

        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData("user.age >= 18 && user.active", new[] { 1, 4 })]
    [InlineData("has(user.email)", new[] { 1, 3 })]
    [InlineData("!has(user.email)", new[] { 2, 4 })]
    [InlineData("tier in ['pro', 'enterprise']", new[] { 1, 3, 4 })]
    [InlineData("user.full_name.startsWith('Al') || user.full_name.endsWith('na')", new[] { 1, 4 })]
    [InlineData("user.name.contains('ar')", new[] { 3 })]
    [InlineData("size(items) == 2", new[] { 1, 3 })]
    [InlineData("score != null && score > 85.0", new[] { 1, 4 })]
    [InlineData("total + 10 > 115", new[] { 1, 3 })]
    [InlineData("items.exists(i, i.price >= 50 && i.qty > 0)", new[] { 1, 3 })]
    [InlineData("items.all(i, i.qty > 0)", new[] { 1, 2, 4 })]
    [InlineData("(tier == 'pro' ? total >= 100 : total >= 100)", new[] { 1, 3 })]
    [InlineData("status == 'Shipped'", new[] { 1 })]
    [InlineData("status == 'shipped' || status == 2", new[] { 1, 3 })]
    [InlineData("status in ['Shipped', 'Delivered']", new[] { 1, 3 })]
    [InlineData("status >= 'Delivered'", new[] { 3, 4 })]
    [InlineData("externalId == '11111111-1111-1111-1111-111111111111'", new[] { 1 })]
    [InlineData("externalId in ['11111111-1111-1111-1111-111111111111', '33333333-3333-3333-3333-333333333333']", new[] { 1, 3 })]
    [InlineData("createdAt >= '2026-01-01T00:00:00Z'", new[] { 1, 3, 4 })]
    [InlineData("createdAt > timestamp('2026-01-01T00:00:00Z')", new[] { 1, 3 })]
    public void EfCoreSqlite_WhereCel_TranslatesToSqlAndMatchesExpected(string expression, int[] expectedIds)
    {
        int[] actualIds = _db.Orders
            .WhereCel(expression)
            .OrderBy(o => o.Id)
            .Select(o => o.Id)
            .ToArray();

        Assert.Equal(expectedIds, actualIds);
    }

    [Fact]
    public void EfCoreSqlite_ToJsonOwnedColumn_WhereCel_Works()
    {
        int[] actualIds = _db.JsonOrders
            .WhereCel("payload.age >= 18 && payload.active && payload.customerName.startsWith('Al')")
            .Select(o => o.Id)
            .ToArray();

        Assert.Equal([1], actualIds);
    }

    private sealed record InMemoryDoc(string Name, int Age, bool? Flag, IReadOnlyList<string> Roles);

    [Fact]
    public void LinqToObjects_CoversArrayInSizeUnaryNegateStripRootAndErrors()
    {
        InMemoryDoc[] docs =
        [
            new("Alice", 30, true, ["admin", "editor"]),
            new("Bob", 20, false, ["viewer"]),
        ];

        InMemoryDoc[] matched = docs.AsQueryable()
            .WhereCel("d.flag && 'admin' in d.roles && size(d.roles) == 2 && size(d.name) == 5 && -d.age < -25 && !(d.name in [])", stripRootVariable: "d")
            .ToArray();

        Assert.Single(matched);
        Assert.Equal("Alice", matched[0].Name);

        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<InMemoryDoc>("nonExistent == 1"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<InMemoryDoc>("roles.map(r, r)"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<InMemoryDoc>("name.unknownFunc('^A')"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<InMemoryDoc>("age >="));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<InMemoryDoc>("age"));
    }

    private sealed record ExtendedDoc(string Name, int Age, long Big, double? Score, IEnumerable<int> Nums);

    [Fact]
    public void LinqToObjects_CoversArithmeticNullChecksIndexingSchemaAndEnumerableSize()
    {
        ExtendedDoc[] docs =
        [
            new("Alice", 20, 100L, 10.5, Enumerable.Range(1, 3)),
            new("Bob", 10, 50L, null, Enumerable.Range(1, 1)),
        ];

        var ast = CelEnv.Default.Parse(
            "d['name'] == 'Alice' && has(d.age) && (d.age * 2 - 10) / 5 % 4 == 2 && 10 < d.age && d.age <= 20 && null != d.score && d.big > d.age && size(d.nums) == 3").Ast!;

        ExtendedDoc[] matched = docs.AsQueryable().WhereCel(ast, stripRootVariable: "d").ToArray();
        Assert.Single(matched);
        Assert.Equal("Alice", matched[0].Name);

        CelEnv env = JsonSchemaEnv.Create("""{"type":"object","properties":{"age":{"type":"integer"}}}""");
        Assert.Single(docs.AsQueryable().WhereCel("age == 20", env).ToArray());
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<ExtendedDoc>("age == 'bad'", env));
    }

    private sealed record RichScalarDoc(
        int Id,
        OrderStatus Status,
        OrderStatus? NullableStatus,
        Guid ExternalId,
        Guid? CorrelationId,
        DateTime CreatedAt,
        DateTimeOffset UpdatedAt,
        DateOnly BirthDate,
        TimeOnly AlarmTime);

    [Fact]
    public void LinqToObjects_RichScalarCoercion_HandlesEnumsGuidsDatesAndErrors()
    {
        RichScalarDoc[] docs =
        [
            new(
                1,
                OrderStatus.Shipped,
                OrderStatus.Delivered,
                s_aliceExternalId,
                s_bobExternalId,
                new DateTime(2026, 3, 15, 10, 0, 0, DateTimeKind.Utc),
                new DateTimeOffset(2026, 3, 15, 10, 0, 0, TimeSpan.Zero),
                new DateOnly(1990, 5, 20),
                new TimeOnly(8, 30, 0)),
            new(
                2,
                OrderStatus.Pending,
                null,
                s_bobExternalId,
                null,
                new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateOnly(2000, 1, 1),
                new TimeOnly(6, 0, 0)),
        ];

        RichScalarDoc[] matched = docs.AsQueryable()
            .WhereCel(
                "status == 'Shipped' && nullableStatus == 'Delivered' && nullableStatus >= 2 " +
                "&& externalId == '11111111-1111-1111-1111-111111111111' && correlationId != null " +
                "&& createdAt >= '2026-03-15T12:00:00+02:00' && updatedAt == '2026-03-15T10:00:00Z' " +
                "&& updatedAt >= timestamp('2026-01-01T00:00:00Z') " +
                "&& birthDate == '1990-05-20' && alarmTime >= '08:00:00'")
            .ToArray();

        Assert.Single(matched);
        Assert.Equal(1, matched[0].Id);

        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("status == 'UnknownStatus'"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("status == 999999999999999999"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("externalId == 'not-a-guid'"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("createdAt >= 'not-a-date'"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("updatedAt >= 'not-a-dto'"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("updatedAt >= timestamp('not-a-ts')"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("birthDate == 'bad-date'"));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<RichScalarDoc>("alarmTime == 'bad-time'"));
    }

    [Fact]
    public void EfCoreSqlite_OrderByCelAndThenByCel_TranslatesAndSorts()
    {
        // Multi-clause AIP-160 ordering: total DESC (110, 110, 90, 50), tie-break by user.age ASC (32 < 45)
        int[] multiClause = _db.Orders
            .OrderByCel("total desc, user.age asc")
            .Select(o => o.Id)
            .ToArray();
        Assert.Equal([1, 3, 4, 2], multiClause);

        // Chained OrderByDescendingCel + ThenByDescendingCel using [JsonPropertyName]
        int[] chained = _db.Orders
            .OrderByDescendingCel("total")
            .ThenByDescendingCel("user.full_name")
            .Select(o => o.Id)
            .ToArray();
        Assert.Equal([3, 1, 4, 2], chained);

        // OrderByCel + ThenByCel with multi-clause ThenByCel
        int[] thenMulti = _db.Orders
            .OrderByCel("user.active desc")
            .ThenByCel("total desc, user.age asc")
            .Select(o => o.Id)
            .ToArray();
        Assert.Equal([1, 4, 2, 3], thenMulti);

        // Owned ToJson() column sorting
        int[] jsonOrdered = _db.JsonOrders
            .OrderByCel("payload.age desc")
            .Select(o => o.Id)
            .ToArray();
        Assert.Equal([3, 1, 2], jsonOrdered);

        // Error cases
        Assert.Throws<CelQueryTranslationException>(() => _db.Orders.OrderByCel("total desc, "));
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.TranslateKeySelector<OrderEntity>("missingProp"));
    }
}
