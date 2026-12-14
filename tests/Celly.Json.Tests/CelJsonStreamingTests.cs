using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Celly.Interpreter;
using Celly.Values;

namespace Celly.Json.Tests;

public sealed class CelJsonStreamingTests
{
    private const string SampleNdjson = """
        {"id": 1, "active": true, "total": 120.5, "user": {"name": "Alice", "ssn": "111-11-1111"}}
        {"id": 2, "active": false, "total": 250.0, "user": {"name": "Bob", "ssn": "222-22-2222"}}
        {"id": 3, "active": true, "total": 40.0, "user": {"name": "Carol", "ssn": "333-33-3333"}}
        {"id": 4, "active": true, "total": 180.0, "user": {"name": "Dana", "ssn": "444-44-4444"}}
        """;

    [Fact]
    public async Task FilterJsonAsync_FiltersObjectsSkipsNonObjectsAndSupportsOptionsAndFallback()
    {
        using JsonDocument doc = JsonDocument.Parse("""
            [
              {"id": 1, "Status": "paid", "total": 150},
              42,
              "ignored",
              null,
              [1, 2],
              {"id": 2, "Status": "pending", "total": 300},
              {"id": 3, "Status": "paid", "total": 90},
              {"id": 4, "Status": "paid", "total": 200}
            ]
            """);

        CelProgram predicate = CelEnv.Default.Compile("status == 'paid' && total >= minTotal");
        var fallback = new ValueActivation(new Dictionary<string, CelValue>(StringComparer.Ordinal)
        {
            ["minTotal"] = IntValue.Of(100),
        });
        var jsonOptions = new CelJsonOptions { PropertyNameComparison = StringComparison.OrdinalIgnoreCase };
        var limits = new EvalLimits { MaxIterations = 100 };

        List<int> ids = [];
        await foreach (JsonElement match in predicate.FilterJsonAsync(
            ToAsyncEnumerable(doc.RootElement),
            options: jsonOptions,
            limits: limits,
            fallback: fallback))
        {
            ids.Add(match.GetProperty("id").GetInt32());
        }

        Assert.Equal([1, 4], ids);
    }

    [Fact]
    public async Task FilterJsonAsync_HonorsCancellationAndThrowsOnEvalError()
    {
        using JsonDocument doc = JsonDocument.Parse("""[{"id": 1}, {"id": 2}, {"id": 3}]""");
        CelProgram alwaysTrue = CelEnv.Default.Compile("true");

        using var cts = new CancellationTokenSource();
        List<int> seen = [];
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (JsonElement item in alwaysTrue.FilterJsonAsync(ToAsyncEnumerable(doc.RootElement), cancellationToken: cts.Token))
            {
                seen.Add(item.GetProperty("id").GetInt32());
                await cts.CancelAsync();
            }
        });
        Assert.Equal([1], seen);

        CelProgram nonBool = CelEnv.Default.Compile("id");
        await Assert.ThrowsAsync<CelEvaluationException>(async () =>
        {
            await foreach (JsonElement _ in nonBool.FilterJsonAsync(ToAsyncEnumerable(doc.RootElement)))
            {
            }
        });
    }

    [Fact]
    public async Task FilterJsonLinesAsync_PipeReader_HandlesChunkedMultiByteUtf8BomCrlfBlankAndFinalLine()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        string payload =
            "   \r\n" +
            "{\"id\": 1, \"name\": \"日本語🎉\", \"score\": 95}\r\n" +
            "\t\r\n" +
            "[1, 2, 3]\n" +
            "{\"id\": 2, \"name\": \"low\", \"score\": 20}\n" +
            "{\"id\": 3, \"name\": \"final-no-newline\", \"score\": 99}";
        byte[] bytes = [.. bom, .. Encoding.UTF8.GetBytes(payload)];

        // Feed 1 byte at a time so BOM, multi-byte UTF-8 sequences, and JSON tokens cross Pipe segments.
        Pipe pipe = CreateChunkedPipe(bytes, chunkSize: 1);
        CelProgram pred = CelEnv.Default.Compile("score >= 90");

        List<JsonElement> matches = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(pipe.Reader))
        {
            matches.Add(item);
        }

        await pipe.Reader.CompleteAsync();

        Assert.Equal(2, matches.Count);
        Assert.Equal(1, matches[0].GetProperty("id").GetInt32());
        Assert.Equal("日本語🎉", matches[0].GetProperty("name").GetString());
        Assert.Equal(3, matches[1].GetProperty("id").GetInt32());
        Assert.Equal("final-no-newline", matches[1].GetProperty("name").GetString());
    }

    [Fact]
    public async Task FilterJsonLinesAsync_PipeReader_SupportsBomOnlyAndSingleSegmentBomAndComments()
    {
        // BOM-only stream yields nothing.
        Pipe bomOnlyPipe = CreateChunkedPipe([0xEF, 0xBB, 0xBF], chunkSize: 3);
        CelProgram pred = CelEnv.Default.Compile("true");
        List<JsonElement> empty = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(bomOnlyPipe.Reader))
        {
            empty.Add(item);
        }

        Assert.Empty(empty);

        // Single-segment BOM + JSON comments + trailing comma via JsonDocumentOptions.
        byte[] bomAndJson = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"id\": 7, /* ok */ }\n")];
        Pipe commentPipe = CreateChunkedPipe(bomAndJson, chunkSize: bomAndJson.Length);
        var docOpts = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };

        List<int> ids = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(commentPipe.Reader, documentOptions: docOpts))
        {
            ids.Add(item.GetProperty("id").GetInt32());
        }

        Assert.Equal([7], ids);
    }

    [Fact]
    public async Task FilterJsonLinesAsync_PipeReader_EarlyBreakLeavesPipeReaderUsable()
    {
        byte[] bytes = Encoding.UTF8.GetBytes(SampleNdjson + "\n");
        Pipe pipe = CreateChunkedPipe(bytes, chunkSize: bytes.Length);
        CelProgram pred = CelEnv.Default.Compile("active");

        int? firstId = null;
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(pipe.Reader))
        {
            firstId = item.GetProperty("id").GetInt32();
            break;
        }

        Assert.Equal(1, firstId);

        // Because the iterator advanced cleanly in finally, the remaining lines can still be read!
        List<int> remainingIds = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(pipe.Reader))
        {
            remainingIds.Add(item.GetProperty("id").GetInt32());
        }

        Assert.Equal([3, 4], remainingIds);
    }

    [Fact]
    public async Task FilterJsonLinesAsync_PipeReader_EnforcesMaxLineBytesGuardrail()
    {
        // Oversized line with newline in single read.
        byte[] longLine = Encoding.UTF8.GetBytes("""{"id": 1, "payload": "0123456789abcdefghijklmnopqrstuvwxyz"}""" + "\n");
        Pipe pipeWithNewline = CreateChunkedPipe(longLine, chunkSize: longLine.Length);
        CelProgram pred = CelEnv.Default.Compile("true");

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (JsonElement _ in pred.FilterJsonLinesAsync(pipeWithNewline.Reader, maxLineBytes: 24))
            {
            }
        });

        // Oversized buffered line without newline (chunked arrival).
        var incompletePipe = new Pipe();
        await incompletePipe.Writer.WriteAsync(Encoding.UTF8.GetBytes("{\"id\": 1, \"text\": \"exceeds_limit\""));
        await incompletePipe.Writer.FlushAsync();

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (JsonElement _ in pred.FilterJsonLinesAsync(incompletePipe.Reader, maxLineBytes: 16))
            {
            }
        });

        await incompletePipe.Writer.CompleteAsync();
        await incompletePipe.Reader.CompleteAsync();

        // Oversized final line without trailing newline.
        byte[] finalLong = Encoding.UTF8.GetBytes("""{"id": 1, "payload": "too_long_final_line"}""");
        Pipe finalPipe = CreateChunkedPipe(finalLong, chunkSize: finalLong.Length);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (JsonElement _ in pred.FilterJsonLinesAsync(finalPipe.Reader, maxLineBytes: 16))
            {
            }
        });
    }

    [Fact]
    public async Task FilterJsonLinesAsync_PipeReader_HandlesPendingReadCancellationAndMalformedJson()
    {
        var pipe = new Pipe();
        CelProgram pred = CelEnv.Default.Compile("true");

        pipe.Reader.CancelPendingRead();
        List<JsonElement> canceledResult = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(pipe.Reader))
        {
            canceledResult.Add(item);
        }

        Assert.Empty(canceledResult);
        await pipe.Writer.CompleteAsync();
        await pipe.Reader.CompleteAsync();

        Pipe badPipe = CreateChunkedPipe(Encoding.UTF8.GetBytes("{not-valid-json}\n"), chunkSize: 32);
        await Assert.ThrowsAnyAsync<JsonException>(async () =>
        {
            await foreach (JsonElement _ in pred.FilterJsonLinesAsync(badPipe.Reader))
            {
            }
        });
    }

    [Fact]
    public async Task FilterJsonLinesAsync_Stream_ReturnsDetachedElementsAndLeavesStreamOpen()
    {
        CelProgram pred = CelEnv.Default.Compile("active && total >= 100.0");
        List<JsonElement> matches = [];

        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson)))
        {
            await foreach (JsonElement item in pred.FilterJsonLinesAsync(stream))
            {
                matches.Add(item);
            }

            Assert.True(stream.CanRead);
        }

        // Detached JsonElements remain valid after MemoryStream is disposed.
        Assert.Equal([1, 4], matches.Select(m => m.GetProperty("id").GetInt32()).ToList());
    }

    [Fact]
    public async Task ProjectAsync_And_ProjectLinesAsync_ShareActivationAndSupportDistinctProjectionOptions()
    {
        CelProgram predicate = CelEnv.Default.Compile("active && total >= minTotal");
        CelProgram discounted = CelEnv.Default.Compile("total * discountRate");

        var fallback = new ValueActivation(new Dictionary<string, CelValue>(StringComparer.Ordinal)
        {
            ["minTotal"] = DoubleValue.Of(100.0),
            ["discountRate"] = DoubleValue.Of(0.9),
        });

        var projection = new CelJsonProjectionOptions
        {
            IncludePaths = ["id", "user.name", "user.ssn"],
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn" },
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["discounted"] = discounted,
            },
        };

        var streamOptions = new CelJsonStreamOptions { Fallback = fallback };

        // 1. IAsyncEnumerable<JsonElement> via extension method (shared activation with fallback).
        using JsonDocument arrDoc = JsonDocument.Parse("[" + string.Join(",", SampleNdjson.Split('\n')) + "]");
        List<JsonElement> projectedFromEnum = [];
        await foreach (JsonElement item in predicate.FilterAndProjectJsonAsync(
            ToAsyncEnumerable(arrDoc.RootElement),
            projection,
            streamOptions))
        {
            projectedFromEnum.Add(item);
        }

        Assert.Equal(2, projectedFromEnum.Count);
        Assert.Equal(1, projectedFromEnum[0].GetProperty("id").GetInt32());
        Assert.Equal("Alice", projectedFromEnum[0].GetProperty("user").GetProperty("name").GetString());
        Assert.Equal("[REDACTED]", projectedFromEnum[0].GetProperty("user").GetProperty("ssn").GetString());
        Assert.False(projectedFromEnum[0].TryGetProperty("total", out _));
        Assert.Equal(108.45, projectedFromEnum[0].GetProperty("discounted").GetDouble(), precision: 2);
        Assert.Equal(162.0, projectedFromEnum[1].GetProperty("discounted").GetDouble(), precision: 2);

        // 2. PipeReader via extension method.
        Pipe pipe = CreateChunkedPipe(Encoding.UTF8.GetBytes(SampleNdjson), chunkSize: 17);
        List<JsonElement> projectedFromPipe = [];
        await foreach (JsonElement item in predicate.FilterAndProjectJsonLinesAsync(pipe.Reader, projection, streamOptions))
        {
            projectedFromPipe.Add(item);
        }

        Assert.Equal([1, 4], projectedFromPipe.Select(e => e.GetProperty("id").GetInt32()).ToList());

        // 3. Stream via extension method (and leaves stream open).
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson));
        List<JsonElement> projectedFromStream = [];
        await foreach (JsonElement item in predicate.FilterAndProjectJsonLinesAsync(stream, projection, streamOptions))
        {
            projectedFromStream.Add(item);
        }

        Assert.True(stream.CanRead);
        Assert.Equal([1, 4], projectedFromStream.Select(e => e.GetProperty("id").GetInt32()).ToList());

        // 4. Projection without predicate AND with distinct projection.JsonOptions.
        var distinctProjection = new CelJsonProjectionOptions
        {
            IncludePaths = ["id"],
            JsonOptions = new CelJsonOptions { PropertyNameComparison = StringComparison.OrdinalIgnoreCase },
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["upperName"] = CelEnv.Default.Compile("USER.NAME"),
            },
        };

        List<string?> names = [];
        await foreach (JsonElement item in CelJsonStreaming.ProjectAsync(
            ToAsyncEnumerable(arrDoc.RootElement),
            distinctProjection,
            predicate: null))
        {
            names.Add(item.GetProperty("upperName").GetString());
        }

        Assert.Equal(["Alice", "Bob", "Carol", "Dana"], names);

        // 5. Filter + Projection with distinct projection.JsonOptions (uses separate reused projection activation).
        List<string?> filteredNames = [];
        await foreach (JsonElement item in CelJsonStreaming.ProjectAsync(
            ToAsyncEnumerable(arrDoc.RootElement),
            distinctProjection,
            predicate: CelEnv.Default.Compile("active")))
        {
            filteredNames.Add(item.GetProperty("upperName").GetString());
        }

        Assert.Equal(["Alice", "Carol", "Dana"], filteredNames);
    }

    [Fact]
    public async Task WriteNdjsonAsync_PipeAndStreamOverloads_FilterProjectAndFlushCorrectly()
    {
        CelProgram predicate = CelEnv.Default.Compile("active && total >= 100.0");
        var projection = new CelJsonProjectionOptions
        {
            IncludePaths = ["id", "user.name", "user.ssn"],
            RedactPaths = new HashSet<string>(StringComparer.Ordinal) { "user.ssn" },
            OmitRedacted = true,
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["tier"] = CelEnv.Default.Compile("total >= 150.0 ? 'gold' : 'silver'"),
            },
        };

        // 1. PipeReader -> PipeWriter (FlushPerRecord = true).
        Pipe inPipe = CreateChunkedPipe(Encoding.UTF8.GetBytes(SampleNdjson + "\n   \n42\n"), chunkSize: 13);
        var outPipe = new Pipe();
        long pipeCount = await CelJsonStreaming.WriteNdjsonAsync(outPipe.Writer, inPipe.Reader, predicate, projection);
        await outPipe.Writer.CompleteAsync();

        string pipeOutput = await ReadPipeAsStringAsync(outPipe.Reader);
        string[] pipeLines = pipeOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, pipeCount);
        Assert.Equal(2, pipeLines.Length);
        using (JsonDocument d0 = JsonDocument.Parse(pipeLines[0]))
        {
            Assert.Equal(1, d0.RootElement.GetProperty("id").GetInt32());
            Assert.Equal("silver", d0.RootElement.GetProperty("tier").GetString());
            Assert.False(d0.RootElement.GetProperty("user").TryGetProperty("ssn", out _));
        }

        using (JsonDocument d1 = JsonDocument.Parse(pipeLines[1]))
        {
            Assert.Equal(4, d1.RootElement.GetProperty("id").GetInt32());
            Assert.Equal("gold", d1.RootElement.GetProperty("tier").GetString());
        }

        // 2. IAsyncEnumerable -> PipeWriter (FlushPerRecord = false, batched threshold + final flush, passthrough without projection).
        using JsonDocument arrDoc = JsonDocument.Parse("""[{"id": 1, "active": true}, 99, {"id": 2, "active": true}]""");
        var batchOutPipe = new Pipe();
        var batchOpts = new CelJsonStreamOptions { FlushPerRecord = false, FlushThresholdBytes = 1024 };
        long enumCount = await CelJsonStreaming.WriteNdjsonAsync(
            batchOutPipe.Writer,
            ToAsyncEnumerable(arrDoc.RootElement),
            predicate: CelEnv.Default.Compile("active"),
            projection: null,
            options: batchOpts);
        await batchOutPipe.Writer.CompleteAsync();

        string batchOutput = await ReadPipeAsStringAsync(batchOutPipe.Reader);
        Assert.Equal(2, enumCount);
        Assert.Equal(2, batchOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

        // 3. Stream -> Stream (leaves both open) and IAsyncEnumerable -> Stream.
        using var srcStream = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson));
        using var dstStream = new MemoryStream();
        long streamCount = await CelJsonStreaming.WriteNdjsonAsync(
            dstStream,
            srcStream,
            predicate,
            projection,
            new CelJsonStreamOptions { FlushPerRecord = false, FlushThresholdBytes = 16 });
        Assert.Equal(2, streamCount);
        Assert.True(srcStream.CanRead);
        Assert.True(dstStream.CanWrite);
        Assert.Equal(pipeOutput, Encoding.UTF8.GetString(dstStream.ToArray()));

        using var dstEnumStream = new MemoryStream();
        long enumStreamCount = await CelJsonStreaming.WriteNdjsonAsync(dstEnumStream, ToAsyncEnumerable(arrDoc.RootElement));
        Assert.Equal(2, enumStreamCount);
        Assert.True(dstEnumStream.CanWrite);

        // 4. Empty input writes nothing and returns 0.
        using var emptyDst = new MemoryStream();
        long zeroCount = await CelJsonStreaming.WriteNdjsonAsync(emptyDst, EmptyAsyncEnumerable());
        Assert.Equal(0, zeroCount);
        Assert.Equal(0, emptyDst.Length);

        // 5. Rejects Indented = true for NDJSON.
        var indentedOpts = new CelJsonStreamOptions { WriterOptions = new JsonWriterOptions { Indented = true } };
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await CelJsonStreaming.WriteNdjsonAsync(emptyDst, EmptyAsyncEnumerable(), options: indentedOpts));
    }

    [Fact]
    public async Task WriteJsonArrayAsync_PipeAndStreamOverloads_EmitValidArraysIncludingEmptyAndIndented()
    {
        CelProgram predicate = CelEnv.Default.Compile("active && total >= 100.0");
        var projection = new CelJsonProjectionOptions
        {
            IncludePaths = ["id", "user.name"],
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["big"] = CelEnv.Default.Compile("total > 150.0"),
            },
        };

        // 1. PipeReader -> PipeWriter (with FlushPerRecord = false & small threshold + indented).
        Pipe inPipe = CreateChunkedPipe(Encoding.UTF8.GetBytes(SampleNdjson + "\n   \n123\n"), chunkSize: 11);
        var outPipe = new Pipe();
        var opts = new CelJsonStreamOptions
        {
            FlushPerRecord = false,
            FlushThresholdBytes = 16,
            WriterOptions = new JsonWriterOptions { Indented = true },
        };
        long count = await CelJsonStreaming.WriteJsonArrayAsync(outPipe.Writer, inPipe.Reader, predicate, projection, opts);
        await outPipe.Writer.CompleteAsync();

        string json = await ReadPipeAsStringAsync(outPipe.Reader);
        Assert.Equal(2, count);
        Assert.Contains("\n", json, StringComparison.Ordinal);
        using (JsonDocument parsed = JsonDocument.Parse(json))
        {
            Assert.Equal(JsonValueKind.Array, parsed.RootElement.ValueKind);
            Assert.Equal(2, parsed.RootElement.GetArrayLength());
            Assert.Equal(1, parsed.RootElement[0].GetProperty("id").GetInt32());
            Assert.False(parsed.RootElement[0].GetProperty("big").GetBoolean());
            Assert.Equal(4, parsed.RootElement[1].GetProperty("id").GetInt32());
            Assert.True(parsed.RootElement[1].GetProperty("big").GetBoolean());
        }

        // 2. IAsyncEnumerable -> PipeWriter (empty emits []).
        var emptyPipe = new Pipe();
        long emptyCount = await CelJsonStreaming.WriteJsonArrayAsync(emptyPipe.Writer, EmptyAsyncEnumerable());
        await emptyPipe.Writer.CompleteAsync();
        Assert.Equal(0, emptyCount);
        Assert.Equal("[]", await ReadPipeAsStringAsync(emptyPipe.Reader));

        // 3. Stream -> Stream and IAsyncEnumerable -> Stream.
        using var srcStream = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson));
        using var dstStream = new MemoryStream();
        long streamCount = await CelJsonStreaming.WriteJsonArrayAsync(dstStream, srcStream, predicate, projection);
        Assert.Equal(2, streamCount);
        Assert.True(srcStream.CanRead);
        Assert.True(dstStream.CanWrite);
        using (JsonDocument parsed = JsonDocument.Parse(dstStream.ToArray()))
        {
            Assert.Equal(2, parsed.RootElement.GetArrayLength());
        }

        using JsonDocument arrDoc = JsonDocument.Parse("""[{"id": 1}, "skip", {"id": 2}]""");
        using var dstEnumStream = new MemoryStream();
        long enumStreamCount = await CelJsonStreaming.WriteJsonArrayAsync(
            dstEnumStream,
            ToAsyncEnumerable(arrDoc.RootElement),
            options: new CelJsonStreamOptions { FlushPerRecord = true });
        Assert.Equal(2, enumStreamCount);
        Assert.True(dstEnumStream.CanWrite);
        using (JsonDocument parsed = JsonDocument.Parse(dstEnumStream.ToArray()))
        {
            Assert.Equal(2, parsed.RootElement.GetArrayLength());
        }
    }

    [Fact]
    public async Task WriteNdjsonAndArrayAsync_StopCleanlyWhenOutputPipeReaderCompletesEarlyAndPropagateStreamErrors()
    {
        // Early reader completion on PipeWriter stops NDJSON and JSON-array writers cleanly.
        using JsonDocument arrDoc = JsonDocument.Parse("""[{"id": 1}, {"id": 2}, {"id": 3}]""");

        var closedNdjsonPipe = new Pipe();
        await closedNdjsonPipe.Reader.CompleteAsync();
        long writtenNdjson = await CelJsonStreaming.WriteNdjsonAsync(closedNdjsonPipe.Writer, ToAsyncEnumerable(arrDoc.RootElement));
        Assert.Equal(1, writtenNdjson);

        var closedArrayPipe = new Pipe();
        await closedArrayPipe.Reader.CompleteAsync();
        long writtenArray = await CelJsonStreaming.WriteJsonArrayAsync(closedArrayPipe.Writer, ToAsyncEnumerable(arrDoc.RootElement));
        Assert.Equal(1, writtenArray);

        Pipe pipeSrc1 = CreateChunkedPipe(Encoding.UTF8.GetBytes(SampleNdjson + "\n"), chunkSize: 32);
        var closedPipeDst1 = new Pipe();
        await closedPipeDst1.Reader.CompleteAsync();
        long writtenFromPipe1 = await CelJsonStreaming.WriteNdjsonAsync(closedPipeDst1.Writer, pipeSrc1.Reader);
        Assert.Equal(1, writtenFromPipe1);

        Pipe pipeSrc2 = CreateChunkedPipe(Encoding.UTF8.GetBytes(SampleNdjson + "\n"), chunkSize: 32);
        var closedPipeDst2 = new Pipe();
        await closedPipeDst2.Reader.CompleteAsync();
        long writtenFromPipe2 = await CelJsonStreaming.WriteJsonArrayAsync(closedPipeDst2.Writer, pipeSrc2.Reader);
        Assert.Equal(1, writtenFromPipe2);

        // Stream overloads propagate exceptions and still leave caller streams open.
        CelProgram badPred = CelEnv.Default.Compile("1 / 0 == 0");
        using var src1 = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson));
        using var dst1 = new MemoryStream();
        await Assert.ThrowsAsync<CelEvaluationException>(async () =>
            await CelJsonStreaming.WriteNdjsonAsync(dst1, src1, badPred));
        Assert.True(src1.CanRead);
        Assert.True(dst1.CanWrite);

        using var dst2 = new MemoryStream();
        await Assert.ThrowsAsync<CelEvaluationException>(async () =>
            await CelJsonStreaming.WriteNdjsonAsync(dst2, ToAsyncEnumerable(arrDoc.RootElement), badPred));
        Assert.True(dst2.CanWrite);

        using var src3 = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson));
        using var dst3 = new MemoryStream();
        await Assert.ThrowsAsync<CelEvaluationException>(async () =>
            await CelJsonStreaming.WriteJsonArrayAsync(dst3, src3, badPred));
        Assert.True(src3.CanRead);
        Assert.True(dst3.CanWrite);

        using var dst4 = new MemoryStream();
        await Assert.ThrowsAsync<CelEvaluationException>(async () =>
            await CelJsonStreaming.WriteJsonArrayAsync(dst4, ToAsyncEnumerable(arrDoc.RootElement), badPred));
        Assert.True(dst4.CanWrite);

        // PipeReader pending-read cancel on WriteNdjsonAsync & WriteJsonArrayAsync.
        var cancelPipe1 = new Pipe();
        var outPipe1 = new Pipe();
        cancelPipe1.Reader.CancelPendingRead();
        Assert.Equal(0, await CelJsonStreaming.WriteNdjsonAsync(outPipe1.Writer, cancelPipe1.Reader));

        var cancelPipe2 = new Pipe();
        var outPipe2 = new Pipe();
        cancelPipe2.Reader.CancelPendingRead();
        Assert.Equal(0, await CelJsonStreaming.WriteJsonArrayAsync(outPipe2.Writer, cancelPipe2.Reader));
    }

    [Fact]
    public void OptionsAndWriteArrayProjection_ValidateArgumentsAndReuseActivation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CelJsonStreamOptions { MaxLineBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CelJsonStreamOptions { MaxLineBytes = -5 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CelJsonStreamOptions { FlushThresholdBytes = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CelJsonStreamOptions { FlushThresholdBytes = -1 });

        // Verify WriteArrayProjection reuses activation across multiple elements with ComputedFields.
        using JsonDocument arrDoc = JsonDocument.Parse("""[{"price": 10}, {"price": 25}, {"price": 50}]""");
        var projection = new CelJsonProjectionOptions
        {
            IncludePaths = ["price"],
            ComputedFields = new Dictionary<string, CelProgram>(StringComparer.Ordinal)
            {
                ["doubled"] = CelEnv.Default.Compile("price * 2"),
            },
        };

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms))
        {
            CelJsonProjector.WriteArrayProjection(writer, arrDoc.RootElement, projection);
        }

        using JsonDocument result = JsonDocument.Parse(ms.ToArray());
        Assert.Equal([20, 50, 100], result.RootElement.EnumerateArray().Select(e => e.GetProperty("doubled").GetInt32()).ToList());
    }

    [Fact]
    public async Task FilterJsonLinesAsync_TrueMultiSegmentReadOnlySequence_HandlesSplitBomAndWhitespace()
    {
        // Construct genuine multi-segment ReadOnlySequence<byte> buffers (2-byte segments) to exercise
        // multi-segment BOM detection and multi-segment whitespace scanning.
        byte[] bom = [0xEF, 0xBB, 0xBF];
        byte[] payload = [.. bom, .. Encoding.UTF8.GetBytes("    \r\n{\"id\": 10, \"ok\": true}\n")];
        var reader = new MultiSegmentPipeReader(payload, segmentSize: 2);
        CelProgram pred = CelEnv.Default.Compile("ok");

        List<int> ids = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(reader))
        {
            ids.Add(item.GetProperty("id").GetInt32());
        }

        Assert.Equal([10], ids);

        // Short first line (< 3 bytes) exercises HasUtf8Bom length < 3 branch.
        var shortReader = new MultiSegmentPipeReader(Encoding.UTF8.GetBytes("1\n{\"id\": 20, \"ok\": true}\n"), segmentSize: 2);
        List<int> shortIds = [];
        await foreach (JsonElement item in pred.FilterJsonLinesAsync(shortReader))
        {
            shortIds.Add(item.GetProperty("id").GetInt32());
        }

        Assert.Equal([20], shortIds);
    }

    [Fact]
    public async Task StreamOverloads_CancellationPreservesCallerCancellationToken()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        using var src = new MemoryStream(Encoding.UTF8.GetBytes(SampleNdjson));
        using var dst = new MemoryStream();
        CelProgram pred = CelEnv.Default.Compile("active");

        OperationCanceledException ndjsonEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await CelJsonStreaming.WriteNdjsonAsync(dst, src, pred, cancellationToken: cts.Token));
        Assert.Equal(cts.Token, ndjsonEx.CancellationToken);

        src.Position = 0;
        OperationCanceledException filterEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (JsonElement _ in pred.FilterJsonLinesAsync(src, cancellationToken: cts.Token))
            {
            }
        });
        Assert.Equal(cts.Token, filterEx.CancellationToken);
    }

    private sealed class MultiSegmentPipeReader : PipeReader
    {
        private readonly System.Buffers.ReadOnlySequence<byte> _sequence;
        private System.Buffers.ReadOnlySequence<byte> _remaining;
        private bool _completed;

        public MultiSegmentPipeReader(byte[] data, int segmentSize)
        {
            var first = new MemorySegment(data.AsMemory(0, Math.Min(segmentSize, data.Length)));
            MemorySegment current = first;
            for (int offset = segmentSize; offset < data.Length; offset += segmentSize)
            {
                current = current.Append(data.AsMemory(offset, Math.Min(segmentSize, data.Length - offset)));
            }

            _sequence = new System.Buffers.ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
            _remaining = _sequence;
        }

        public override bool TryRead(out ReadResult result)
        {
            result = new ReadResult(_remaining, isCanceled: false, isCompleted: true);
            return true;
        }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new ReadResult(_remaining, isCanceled: false, isCompleted: true));
        }

        public override void AdvanceTo(SequencePosition consumed) => AdvanceTo(consumed, consumed);

        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined)
        {
            _remaining = _remaining.Slice(consumed);
        }

        public override void CancelPendingRead()
        {
        }

        public override void Complete(Exception? exception = null)
        {
            _completed = true;
            _ = _completed;
            _ = _sequence;
        }

        private sealed class MemorySegment : System.Buffers.ReadOnlySequenceSegment<byte>
        {
            public MemorySegment(ReadOnlyMemory<byte> memory)
            {
                Memory = memory;
            }

            public MemorySegment Append(ReadOnlyMemory<byte> memory)
            {
                var next = new MemorySegment(memory)
                {
                    RunningIndex = RunningIndex + Memory.Length,
                };
                Next = next;
                return next;
            }
        }
    }

    private static Pipe CreateChunkedPipe(byte[] data, int chunkSize)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        _ = Task.Run(async () =>
        {
            for (int offset = 0; offset < data.Length; offset += chunkSize)
            {
                int len = Math.Min(chunkSize, data.Length - offset);
                await pipe.Writer.WriteAsync(data.AsMemory(offset, len));
            }

            await pipe.Writer.CompleteAsync();
        });
        return pipe;
    }

    private static async Task<string> ReadPipeAsStringAsync(PipeReader reader)
    {
        using var ms = new MemoryStream();
        await reader.CopyToAsync(ms);
        await reader.CompleteAsync();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static async IAsyncEnumerable<JsonElement> ToAsyncEnumerable(
        JsonElement array,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (JsonElement item in array.EnumerateArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return item;
        }
    }

    private static async IAsyncEnumerable<JsonElement> EmptyAsyncEnumerable(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.CompletedTask;
        yield break;
    }
}
