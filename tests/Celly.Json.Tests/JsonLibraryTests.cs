using System.Text.Json;
using Celly.Values;

namespace Celly.Json.Tests;

public sealed class JsonLibraryTests
{
    [Fact]
    public void Parse_DecodesEmbeddedJsonStringsLazily()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            Libraries = [JsonLibrary.Instance],
        });

        CelProgram parseProg = env.Compile("json.parse(rawBody).user.id == 42 && json.parse(rawBody).user.name == 'Alice'");
        using JsonDocument doc = JsonDocument.Parse("""{"rawBody": "{\"user\": {\"id\": 42, \"name\": \"Alice\"}}"}""");

        Assert.True(parseProg.EvalJsonBool(doc));
    }

    [Fact]
    public void Stringify_SerializesCelValuesToJson()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            Libraries = [JsonLibrary.Instance],
        });

        CelProgram stringifyProg = env.Compile("json.stringify({'a': 1, 'b': [true, 'hi']})");
        Assert.Equal("""{"a":1,"b":[true,"hi"]}""", stringifyProg.Eval().AsString());
    }

    [Fact]
    public void Parse_InvalidJsonReturnsCelErrorValue()
    {
        CelEnv env = CelEnv.Create(new CelEnvSettings
        {
            Libraries = [JsonLibrary.Instance],
        });

        CelValue err = env.Compile("json.parse('{not valid}')").Eval();
        Assert.True(err.IsError);
    }
}
