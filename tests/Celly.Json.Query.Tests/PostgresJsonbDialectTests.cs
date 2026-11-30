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

    [Fact]
    public void TranslatesInListLiteralsToAnyArrayParameter()
    {
        CelSqlQuery strQuery = CelSqlQueryTranslator.Translate(
            "tier in ['pro', 'enterprise']",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Equal("((doc #>> '{\"tier\"}') = ANY(@p0))", strQuery.WhereClause);
        Assert.Single(strQuery.Parameters);
        Assert.Equal("@p0", strQuery.Parameters[0].Name);
        Assert.Equal(["pro", "enterprise"], Assert.IsType<string[]>(strQuery.Parameters[0].Value));

        CelSqlQuery intQuery = CelSqlQueryTranslator.Translate(
            "user.age in [18, 25, 32]",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Equal("(((doc #>> '{\"user\",\"age\"}')::bigint) = ANY(@p0))", intQuery.WhereClause);
        Assert.Single(intQuery.Parameters);
        Assert.Equal([18L, 25L, 32L], Assert.IsType<long[]>(intQuery.Parameters[0].Value));

        CelSqlQuery doubleQuery = CelSqlQueryTranslator.Translate(
            "score in [1, 2.5]",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Equal("(((doc #>> '{\"score\"}')::double precision) = ANY(@p0))", doubleQuery.WhereClause);
        Assert.Single(doubleQuery.Parameters);
        Assert.Equal([1.0, 2.5], Assert.IsType<double[]>(doubleQuery.Parameters[0].Value));

        CelSqlQuery boolQuery = CelSqlQueryTranslator.Translate(
            "active in [true, false]",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Equal("(((doc #>> '{\"active\"}')::boolean) = ANY(@p0))", boolQuery.WhereClause);
        Assert.Single(boolQuery.Parameters);
        Assert.Equal([true, false], Assert.IsType<bool[]>(boolQuery.Parameters[0].Value));
    }

    [Fact]
    public void MixedOrNonConstantInList_FallsBackToStandardInClause()
    {
        CelSqlQuery mixedQuery = CelSqlQueryTranslator.Translate(
            "tier in ['pro', 1]",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Contains(" IN (@p0, @p1)", mixedQuery.WhereClause, StringComparison.Ordinal);
        Assert.Equal(2, mixedQuery.Parameters.Count);

        CelSqlQuery dynamicQuery = CelSqlQueryTranslator.Translate(
            "tier in [otherTier, 'pro']",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");

        Assert.Contains(" IN (", dynamicQuery.WhereClause, StringComparison.Ordinal);
        Assert.Single(dynamicQuery.Parameters);
    }

    [Fact]
    public void TranslateOrderBy_EmitsSchemaTypedCastsAndValidatesClauses()
    {
        CelEnv env = JsonSchemaEnv.Create("""
            {
              "type": "object",
              "properties": {
                "user": {
                  "type": "object",
                  "properties": {
                    "age": { "type": "integer" },
                    "name": { "type": "string" }
                  }
                }
              }
            }
            """);

        string orderBy = CelSqlQueryTranslator.TranslateOrderBy(
            "user.age desc, user.name asc",
            CelQueryDialects.PostgresJsonb,
            env,
            rootSource: "doc");

        Assert.Equal("((doc #>> '{\"user\",\"age\"}')::bigint) DESC, (doc #>> '{\"user\",\"name\"}') ASC", orderBy);

        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateOrderBy("user.missing desc", CelQueryDialects.PostgresJsonb, env, rootSource: "doc"));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateOrderBy("user.age >=", CelQueryDialects.PostgresJsonb, rootSource: "doc"));
        Assert.Throws<CelQueryTranslationException>(() =>
            CelSqlQueryTranslator.TranslateOrderBy("user.age + 1 desc", CelQueryDialects.PostgresJsonb, rootSource: "doc"));
    }

    [Fact]
    public void PostgresJsonbGin_EmitsContainmentPredicatesForEqualityAndArrayContains()
    {
        CelSqlQuery eq = CelSqlQueryTranslator.Translate(
            "tier == 'pro' && 32 == user.age && user.active == true && 'admin' in user.roles",
            CelQueryDialects.PostgresJsonbGin,
            rootSource: "doc");

        Assert.Contains("(doc @> CAST(@p0 AS jsonb))", eq.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(doc @> CAST(@p1 AS jsonb))", eq.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(doc @> CAST(@p2 AS jsonb))", eq.WhereClause, StringComparison.Ordinal);
        Assert.Contains("(doc @> CAST(@p3 AS jsonb))", eq.WhereClause, StringComparison.Ordinal);
        Assert.Equal("{\"tier\":\"pro\"}", eq.Parameters[0].Value);
        Assert.Equal("{\"user\":{\"age\":32}}", eq.Parameters[1].Value);
        Assert.Equal("{\"user\":{\"active\":true}}", eq.Parameters[2].Value);
        Assert.Equal("{\"user\":{\"roles\":[\"admin\"]}}", eq.Parameters[3].Value);

        // Non-equality, null checks, and standard PostgresJsonb dialect still use #>> / IS NULL
        CelSqlQuery range = CelSqlQueryTranslator.Translate(
            "user.age >= 18 && user.email != null",
            CelQueryDialects.PostgresJsonbGin,
            rootSource: "doc");
        Assert.DoesNotContain("@>", range.WhereClause, StringComparison.Ordinal);

        CelSqlQuery standard = CelSqlQueryTranslator.Translate(
            "tier == 'pro'",
            CelQueryDialects.PostgresJsonb,
            rootSource: "doc");
        Assert.DoesNotContain("@>", standard.WhereClause, StringComparison.Ordinal);
        Assert.NotEqual(CelQueryDialects.PostgresJsonb.Name, CelQueryDialects.PostgresJsonbGin.Name);
    }
}
