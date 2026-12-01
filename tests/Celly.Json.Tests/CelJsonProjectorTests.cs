using System.Text;
using System.Text.Json;
using Celly.Interpreter;

namespace Celly.Json.Tests;

public sealed class CelJsonProjectorTests
{
    private const string SampleOrderJson = """
        {
          "id": 42,
          "status": "paid",
          "total": 125.5,
          "active": true,
          "notes": null,
          "user": {
            "name": "Alice",
            "email": "alice@example.com",
            "ssn": "123-45-6789"
          },
          "items": [
            { "sku": "A1", "price": 50, "secretCost": 10 },
            { "sku": "B2", "price": 75.5, "secretCost": 20 }
          ]
        }
        """;

    [Fact]
    public void ProjectToString_IncludesNestedPathsRedactsPiiAndAddsComputedFields()
    {
        using var doc = JsonDocument.Parse(SampleOrderJson);
        CelProgram highValue = CelEnv.Default.Compile("total >= 100.0");
        CelProgram itemCount = CelEnv.Default.Compile("size(items)");

        var options = new CelJsonProjectionOptions
        {
            IncludePaths = ["id", "user.name", "user.ssn", "items.sku", "items.price", "items.secretCost"],
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn", "items.secretCost" },
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["isHighValue"] = highValue,
                ["itemCount"] = itemCount,
            },
            EvalLimits = new EvalLimits { MaxIterations = 100 },
        };

        string projected = CelJsonProjector.ProjectToString(doc.RootElement, options);
        using var result = JsonDocument.Parse(projected);
        JsonElement root = result.RootElement;

        Assert.Equal(42, root.GetProperty("id").GetInt32());
        Assert.False(root.TryGetProperty("status", out _));
        Assert.Equal("Alice", root.GetProperty("user").GetProperty("name").GetString());
        Assert.Equal("[REDACTED]", root.GetProperty("user").GetProperty("ssn").GetString());
        Assert.False(root.GetProperty("user").TryGetProperty("email", out _));

        JsonElement items = root.GetProperty("items");
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal("A1", items[0].GetProperty("sku").GetString());
        Assert.Equal("[REDACTED]", items[0].GetProperty("secretCost").GetString());
        Assert.True(root.GetProperty("isHighValue").GetBoolean());
        Assert.Equal(2, root.GetProperty("itemCount").GetInt32());
    }

    [Fact]
    public void ProjectToUtf8Bytes_SupportsOmitRedactedAndNullReplacement()
    {
        using var doc = JsonDocument.Parse(SampleOrderJson);

        byte[] omittedBytes = CelJsonProjector.ProjectToUtf8Bytes(doc.RootElement, new CelJsonProjectionOptions
        {
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn" },
            OmitRedacted = true,
        });

        using (var omittedDoc = JsonDocument.Parse(omittedBytes))
        {
            Assert.False(omittedDoc.RootElement.GetProperty("user").TryGetProperty("ssn", out _));
            Assert.Equal("Alice", omittedDoc.RootElement.GetProperty("user").GetProperty("name").GetString());
        }

        string nullReplaced = CelJsonProjector.ProjectToString(doc.RootElement, new CelJsonProjectionOptions
        {
            IncludePaths = ["user.ssn", "  "],
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn" },
            RedactionReplacement = null,
        });

        using var nullDoc = JsonDocument.Parse(nullReplaced);
        Assert.Equal(JsonValueKind.Null, nullDoc.RootElement.GetProperty("user").GetProperty("ssn").ValueKind);
    }

    [Fact]
    public void ProjectToString_ThrowsOnNonObjectRootOrComputedError()
    {
        using var arrDoc = JsonDocument.Parse("[1, 2, 3]");
        Assert.Throws<ArgumentException>(() => CelJsonProjector.ProjectToString(arrDoc.RootElement, new CelJsonProjectionOptions()));

        using var objDoc = JsonDocument.Parse("""{"x": 1}""");
        CelProgram divZero = CelEnv.Default.Compile("x / 0");
        Assert.Throws<CelEvaluationException>(() => CelJsonProjector.ProjectToString(objDoc.RootElement, new CelJsonProjectionOptions
        {
            ComputedFields = new Dictionary<string, CelProgram> { ["boom"] = divZero },
        }));
    }

    [Fact]
    public void CreateMergePatchString_EmitsOnlyChangedFieldsAndExplicitRemovals()
    {
        using var doc = JsonDocument.Parse(SampleOrderJson);

        var expressions = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
        {
            ["id"] = CelEnv.Default.Compile("id"), // unchanged int
            ["status"] = CelEnv.Default.Compile("'shipped'"), // changed string
            ["total"] = CelEnv.Default.Compile("total"), // unchanged double
            ["active"] = CelEnv.Default.Compile("active"), // unchanged bool
            ["notes"] = CelEnv.Default.Compile("null"), // unchanged null
            ["discountedTotal"] = CelEnv.Default.Compile("total * 0.9"), // new field
        };

        string patch = CelJsonProjector.CreateMergePatchString(
            doc.RootElement,
            expressions,
            removeFields: ["notes", "nonExistent"],
            evalLimits: new EvalLimits { MaxIterations = 100 });

        using var patchDoc = JsonDocument.Parse(patch);
        JsonElement root = patchDoc.RootElement;

        Assert.False(root.TryGetProperty("id", out _));
        Assert.False(root.TryGetProperty("total", out _));
        Assert.False(root.TryGetProperty("active", out _));
        Assert.False(root.TryGetProperty("nonExistent", out _));
        Assert.Equal("shipped", root.GetProperty("status").GetString());
        Assert.Equal(112.95, root.GetProperty("discountedTotal").GetDouble(), precision: 2);
    }

    [Fact]
    public void CreateMergePatchString_RemovesExistingFieldAndHandlesErrors()
    {
        using var doc = JsonDocument.Parse("""{"a": 1, "b": "keep", "c": "drop"}""");

        string patch = CelJsonProjector.CreateMergePatchString(
            doc.RootElement,
            new Dictionary<string, CelProgram>
            {
                ["b"] = CelEnv.Default.Compile("'keep'"),
                ["u"] = CelEnv.Default.Compile("1u"),
            },
            removeFields: ["c"]);

        using var patchDoc = JsonDocument.Parse(patch);
        Assert.False(patchDoc.RootElement.TryGetProperty("b", out _));
        Assert.Equal(JsonValueKind.Null, patchDoc.RootElement.GetProperty("c").ValueKind);
        Assert.Equal(1UL, patchDoc.RootElement.GetProperty("u").GetUInt64());

        using var arrDoc = JsonDocument.Parse("[1]");
        Assert.Throws<ArgumentException>(() => CelJsonProjector.CreateMergePatchString(arrDoc.RootElement, new Dictionary<string, CelProgram>()));

        Assert.Throws<CelEvaluationException>(() => CelJsonProjector.CreateMergePatchString(
            doc.RootElement,
            new Dictionary<string, CelProgram> { ["bad"] = CelEnv.Default.Compile("a / 0") }));
    }

    [Fact]
    public void WriteArrayProjection_ProjectsObjectsAndPreservesNonObjects()
    {
        using var doc = JsonDocument.Parse("""[{"id": 1, "secret": "a"}, 42, {"id": 2, "secret": "b"}]""");
        var options = new CelJsonProjectionOptions { IncludePaths = ["id"] };

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            CelJsonProjector.WriteArrayProjection(writer, doc.RootElement, options);
        }

        using var outDoc = JsonDocument.Parse(stream.ToArray());
        Assert.Equal(3, outDoc.RootElement.GetArrayLength());
        Assert.Equal(1, outDoc.RootElement[0].GetProperty("id").GetInt32());
        Assert.False(outDoc.RootElement[0].TryGetProperty("secret", out _));
        Assert.Equal(42, outDoc.RootElement[1].GetInt32());
        Assert.Equal(2, outDoc.RootElement[2].GetProperty("id").GetInt32());

        using var objDoc = JsonDocument.Parse("""{"id": 1}""");
        using var badStream = new MemoryStream();
        using var badWriter = new Utf8JsonWriter(badStream);
        Assert.Throws<ArgumentException>(() => CelJsonProjector.WriteArrayProjection(badWriter, objDoc.RootElement, options));
    }
}
