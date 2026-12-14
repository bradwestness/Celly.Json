using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Celly;
using Celly.Json;

[MemoryDiagnoser]
public class StreamingBenchmarks
{
    private byte[] _ndjsonBytes = [];
    private CelProgram _predicate = CelEnv.Default.Compile("true");
    private CelJsonProjectionOptions _projection = new();
    private CelJsonStreamOptions _batchOptions = CelJsonStreamOptions.Default;

    [GlobalSetup]
    public void Setup()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < 500; i++)
        {
            bool active = i % 2 == 0;
            double total = 50.0 + ((i * 17) % 200);
            sb.Append("{\"id\":")
                .Append(i)
                .Append(",\"active\":")
                .Append(active ? "true" : "false")
                .Append(",\"total\":")
                .Append(total)
                .Append(",\"user\":{\"name\":\"User-")
                .Append(i)
                .Append("\",\"ssn\":\"000-00-")
                .Append(i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture))
                .Append("\"}}\n");
        }

        _ndjsonBytes = Encoding.UTF8.GetBytes(sb.ToString());
        _predicate = CelEnv.Default.Compile("active && total >= 150.0");
        _projection = new CelJsonProjectionOptions
        {
            IncludePaths = ["id", "user.name", "user.ssn"],
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn" },
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["discounted"] = CelEnv.Default.Compile("total * 0.9"),
            },
        };
        _batchOptions = new CelJsonStreamOptions { FlushPerRecord = false };
    }

    [Benchmark]
    public async Task<long> PipeToPipe_FilterAndProjectNdjson_500Lines()
    {
        using var input = new MemoryStream(_ndjsonBytes, writable: false);
        using var output = new MemoryStream(_ndjsonBytes.Length);
        return await CelJsonStreaming.WriteNdjsonAsync(output, input, _predicate, _projection, _batchOptions);
    }

    [Benchmark]
    public async Task<int> PipeReader_FilterLinesAsync_500Lines()
    {
        using var input = new MemoryStream(_ndjsonBytes, writable: false);
        PipeReader reader = PipeReader.Create(input, new StreamPipeReaderOptions(leaveOpen: true));
        int count = 0;
        try
        {
            await foreach (JsonElement _ in _predicate.FilterJsonLinesAsync(reader))
            {
                count++;
            }
        }
        finally
        {
            await reader.CompleteAsync();
        }

        return count;
    }
}
