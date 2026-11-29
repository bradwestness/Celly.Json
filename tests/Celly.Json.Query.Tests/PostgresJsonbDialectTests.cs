namespace Celly.Json.Query.Tests;

public sealed class PostgresJsonbDialectTests
{
    [Fact]
    public void TranslatesJsonbOperatorsAndCasts()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "user.age >= 18 && has(user.email) && user.name.startsWith('Al')",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Contains("((doc #>> '{\"user\",\"age\"}')::bigint) >= @p0", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("((doc #> '{\"user\"}') ? 'email')", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("starts_with((doc #>> '{\"user\",\"name\"}'), @p1)", q.WhereClause, StringComparison.Ordinal);
    }

    [Fact]
    public void TranslatesExistsAndAllComprehensions()
    {
        CelSqlQuery q = CelSqlQueryTranslator.Translate(
            "items.exists(i, i.price >= 50) && items.all(i, i.qty > 0)",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Contains("EXISTS (SELECT 1 FROM jsonb_array_elements(doc #> '{\"items\"}') AS _e0", q.WhereClause, StringComparison.Ordinal);
        Assert.Contains("NOT EXISTS (SELECT 1 FROM jsonb_array_elements(doc #> '{\"items\"}') AS _e1 WHERE NOT", q.WhereClause, StringComparison.Ordinal);
    }
}
