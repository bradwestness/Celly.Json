using System.Diagnostics;
using System.Diagnostics.Metrics;
using Celly.Values;

namespace Celly.Json.AspNetCore;

/// <summary>
/// Built-in, zero-dependency <see cref="Meter"/> and <see cref="ActivitySource"/> instrumentation
/// for <c>Celly.Json.AspNetCore</c>. Works natively with OpenTelemetry via
/// <c>AddMeter(CellyAspNetCoreTelemetry.MeterName)</c> and
/// <c>AddSource(CellyAspNetCoreTelemetry.ActivitySourceName)</c>.
/// </summary>
public static class CellyAspNetCoreTelemetry
{
    /// <summary>
    /// The <see cref="Meter"/> name for <c>Celly.Json.AspNetCore</c> metrics.
    /// </summary>
    public const string MeterName = "Celly.Json.AspNetCore";

    /// <summary>
    /// The <see cref="ActivitySource"/> name for <c>Celly.Json.AspNetCore</c> distributed tracing spans.
    /// </summary>
    public const string ActivitySourceName = "Celly.Json.AspNetCore";

    private static readonly Meter s_meter = new(MeterName);
    private static readonly ActivitySource s_activitySource = new(ActivitySourceName);

    private static readonly Counter<long> s_evaluations = s_meter.CreateCounter<long>(
        "celly.aspnetcore.evaluations",
        unit: "{evaluation}",
        description: "Total number of CEL policy evaluations.");

    private static readonly Histogram<double> s_evaluationDurationMs = s_meter.CreateHistogram<double>(
        "celly.aspnetcore.evaluation.duration",
        unit: "ms",
        description: "Duration of CEL policy evaluations in milliseconds.");

    private static readonly Counter<long> s_cacheLookups = s_meter.CreateCounter<long>(
        "celly.aspnetcore.program_cache.lookups",
        unit: "{lookup}",
        description: "Total number of CelProgramCache lookups.");

    private static readonly Counter<long> s_limitRejections = s_meter.CreateCounter<long>(
        "celly.aspnetcore.limit_rejections",
        unit: "{rejection}",
        description: "Total number of CEL evaluations rejected due to evaluation limits or cost budgets.");

    internal static Activity? StartEvaluationActivity(string source, bool parseJsonBody)
    {
        Activity? activity = s_activitySource.StartActivity("celly.eval", ActivityKind.Internal);
        if (activity is not null && activity.IsAllDataRequested)
        {
            activity.SetTag("celly.source", source);
            activity.SetTag("celly.parse_json_body", parseJsonBody);
        }

        return activity;
    }

    internal static void RecordCacheLookup(bool hit)
    {
        if (!s_cacheLookups.Enabled)
        {
            return;
        }

        s_cacheLookups.Add(1, new KeyValuePair<string, object?>("celly.cache.result", hit ? "hit" : "miss"));
    }

    internal static void RecordEvaluation(
        Activity? activity,
        string source,
        CelValue result,
        bool hasEvalLimits,
        long startTimestamp)
    {
        string outcome = result switch
        {
            BoolValue { Value: true } => "allowed",
            ErrorValue => "error",
            _ => "denied",
        };

        if (activity is not null && activity.IsAllDataRequested)
        {
            activity.SetTag("celly.outcome", outcome);
            if (result is ErrorValue err)
            {
                activity.SetStatus(ActivityStatusCode.Error, err.Message);
            }
        }

        if (s_evaluations.Enabled || s_evaluationDurationMs.Enabled)
        {
            double elapsedMs = Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds;
            var tags = new TagList
            {
                { "celly.source", source },
                { "celly.outcome", outcome },
            };

            if (s_evaluations.Enabled)
            {
                s_evaluations.Add(1, tags);
            }

            if (s_evaluationDurationMs.Enabled)
            {
                s_evaluationDurationMs.Record(elapsedMs, tags);
            }
        }

        if (hasEvalLimits &&
            s_limitRejections.Enabled &&
            result is ErrorValue limitErr &&
            IsLimitError(limitErr.Message))
        {
            var limitTags = new TagList
            {
                { "celly.source", source },
                { "celly.limit_type", "eval_limits" },
            };
            s_limitRejections.Add(1, limitTags);
        }
    }

    internal static void RecordCostLimitRejection(string source)
    {
        if (!s_limitRejections.Enabled)
        {
            return;
        }

        var limitTags = new TagList
        {
            { "celly.source", source },
            { "celly.limit_type", "cost_budget" },
        };
        s_limitRejections.Add(1, limitTags);
    }

    private static bool IsLimitError(string message)
        => message.Contains("limit", StringComparison.OrdinalIgnoreCase)
            || message.Contains("budget", StringComparison.OrdinalIgnoreCase)
            || message.Contains("cost", StringComparison.OrdinalIgnoreCase)
            || message.Contains("exceeded", StringComparison.OrdinalIgnoreCase);
}
