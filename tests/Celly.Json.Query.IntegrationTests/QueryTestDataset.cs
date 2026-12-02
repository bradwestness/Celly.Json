using System.Collections.Immutable;
using System.Text.Json;

namespace Celly.Json.Query.IntegrationTests;

internal static class QueryTestDataset
{
    public static readonly ImmutableArray<(string Id, string Json)> SeedDocs =
    [
        ("1", """{"id":"1","user":{"name":"Alice","age":32,"active":true,"email":"alice@example.com","roles":["admin","editor"]},"tier":"enterprise","score":95.5,"items":[{"sku":"A1","price":25,"qty":2},{"sku":"B2","price":60,"qty":1}]}"""),
        ("2", """{"id":"2","user":{"name":"Bob","age":17,"active":true,"roles":["viewer"]},"tier":"free","score":40.0,"items":[{"sku":"C3","price":10,"qty":5}]}"""),
        ("3", """{"id":"3","user":{"name":"Charlie","age":45,"active":false,"email":"charlie@example.com","roles":["editor"]},"tier":"pro","score":82.0,"items":[{"sku":"D4","price":120,"qty":0},{"sku":"E5","price":55,"qty":2}]}"""),
        ("4", """{"id":"4","user":{"name":"Diana","age":28,"active":true,"roles":["admin"]},"tier":"pro","score":88.5,"items":[{"sku":"F6","price":30,"qty":3}]}"""),
    ];

    public static IEnumerable<object[]> Expressions
    => [
        ["user.age >= 18 && user.active"],
        ["'admin' in user.roles"],
        ["has(user.email)"],
        ["!has(user.email)"],
        ["tier in ['pro', 'enterprise']"],
        ["user.name.startsWith('Al') || user.name.endsWith('na')"],
        ["user.name.contains('ar')"],
        ["size(user.roles) == 2"],
        ["score > 85.0"],
        ["score > 85"],
        ["85 < score"],
        ["score in [40, 82, 95]"],
        ["items.exists(i, i.price >= 50 && i.qty > 0)"],
        ["items.all(i, i.qty > 0)"],
    ];

    public static List<string> EvaluateOracle(string celExpression)
    {
        CelProgram oracle = CelEnv.Default.Compile(celExpression);
        List<string> expected = [];
        foreach ((string id, string json) in SeedDocs)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (oracle.EvalJsonBool(doc))
            {
                expected.Add(id);
            }
        }

        return expected;
    }
}
