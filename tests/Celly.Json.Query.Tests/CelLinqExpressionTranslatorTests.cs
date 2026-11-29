using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Celly.Json.Query.Tests;

public sealed class CelLinqExpressionTranslatorTests : IDisposable
{
    private sealed class OrderEntity
    {
        public int Id { get; set; }
        public string Tier { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public double? Score { get; set; }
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
                User = new UserInfo { Name = "Alice", Age = 32, Active = true, Email = "alice@example.com" },
                Items = [new LineItemEntity { Sku = "A1", Price = 25, Qty = 2 }, new LineItemEntity { Sku = "B2", Price = 60, Qty = 1 }],
            },
            new OrderEntity
            {
                Id = 2,
                Tier = "free",
                Total = 50.0m,
                Score = null,
                User = new UserInfo { Name = "Bob", Age = 17, Active = true, Email = null },
                Items = [new LineItemEntity { Sku = "C3", Price = 10, Qty = 5 }],
            },
            new OrderEntity
            {
                Id = 3,
                Tier = "pro",
                Total = 110.0m,
                Score = 82.0,
                User = new UserInfo { Name = "Charlie", Age = 45, Active = false, Email = "charlie@example.com" },
                Items = [new LineItemEntity { Sku = "D4", Price = 120, Qty = 0 }, new LineItemEntity { Sku = "E5", Price = 55, Qty = 2 }],
            },
            new OrderEntity
            {
                Id = 4,
                Tier = "pro",
                Total = 90.0m,
                Score = 88.5,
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

    private sealed record InMemoryDoc(string Name, int Age, bool? Flag, string[] Roles);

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
        Assert.Throws<CelQueryTranslationException>(() => CelLinqExpressionTranslator.Translate<InMemoryDoc>("name.matches('^A')"));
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
}
