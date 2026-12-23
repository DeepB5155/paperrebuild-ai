using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PaperRebuild.Api.Middleware;

public sealed class MetricsCollector
{
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private long _requestsTotal;
    private long _responses2xx;
    private long _responses4xx;
    private long _responses429;
    private long _responses5xx;
    private long _durationMsTotal;

    public void Record(int statusCode, long elapsedMs)
    {
        Interlocked.Increment(ref _requestsTotal);
        Interlocked.Add(ref _durationMsTotal, Math.Max(0, elapsedMs));

        if (statusCode == 429)
        {
            Interlocked.Increment(ref _responses429);
        }

        if (statusCode is >= 200 and < 300)
        {
            Interlocked.Increment(ref _responses2xx);
        }
        else if (statusCode is >= 400 and < 500)
        {
            Interlocked.Increment(ref _responses4xx);
        }
        else if (statusCode >= 500)
        {
            Interlocked.Increment(ref _responses5xx);
        }
    }

    public string RenderPrometheusText()
    {
        var reqTotal = Interlocked.Read(ref _requestsTotal);
        var r2xx = Interlocked.Read(ref _responses2xx);
        var r4xx = Interlocked.Read(ref _responses4xx);
        var r429 = Interlocked.Read(ref _responses429);
        var r5xx = Interlocked.Read(ref _responses5xx);
        var durMs = Interlocked.Read(ref _durationMsTotal);
        var uptimeSec = (DateTimeOffset.UtcNow - _startedAt).TotalSeconds;
        using var proc = Process.GetCurrentProcess();
        var workingSetBytes = proc.WorkingSet64;

        var sb = new StringBuilder();
        sb.AppendLine("# HELP paperrebuild_api_requests_total Total HTTP requests handled by .NET API.");
        sb.AppendLine("# TYPE paperrebuild_api_requests_total counter");
        sb.AppendLine($"paperrebuild_api_requests_total {reqTotal}");
        sb.AppendLine("# HELP paperrebuild_api_responses_status_total HTTP responses grouped by status class.");
        sb.AppendLine("# TYPE paperrebuild_api_responses_status_total counter");
        sb.AppendLine($"paperrebuild_api_responses_status_total{{class=\"2xx\"}} {r2xx}");
        sb.AppendLine($"paperrebuild_api_responses_status_total{{class=\"4xx\"}} {r4xx}");
        sb.AppendLine($"paperrebuild_api_responses_status_total{{class=\"5xx\"}} {r5xx}");
        sb.AppendLine($"paperrebuild_api_rate_limited_total {r429}");
        sb.AppendLine("# HELP paperrebuild_api_request_duration_ms_total Cumulative request duration in milliseconds.");
        sb.AppendLine("# TYPE paperrebuild_api_request_duration_ms_total counter");
        sb.AppendLine($"paperrebuild_api_request_duration_ms_total {durMs}");
        sb.AppendLine("# HELP paperrebuild_api_process_memory_bytes Resident memory working set in bytes.");
        sb.AppendLine("# TYPE paperrebuild_api_process_memory_bytes gauge");
        sb.AppendLine($"paperrebuild_api_process_memory_bytes {workingSetBytes}");
        sb.AppendLine("# HELP paperrebuild_api_uptime_seconds Process uptime in seconds.");
        sb.AppendLine("# TYPE paperrebuild_api_uptime_seconds gauge");
        sb.AppendLine($"paperrebuild_api_uptime_seconds {uptimeSec.ToString("F2", CultureInfo.InvariantCulture)}");
        return sb.ToString();
    }
}

public sealed class MetricsMiddleware(RequestDelegate next, MetricsCollector collector)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.Equals("/metrics", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            await next(context);
        }
        finally
        {
            sw.Stop();
            collector.Record(context.Response.StatusCode, sw.ElapsedMilliseconds);
        }
    }
}
