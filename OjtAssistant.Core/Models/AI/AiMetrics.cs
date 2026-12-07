using System.Diagnostics.Metrics;

namespace OjtAssistant.Core.Models.AI;

public static class AiMetrics
{
    private static readonly Meter Meter = new("OjtAssistant.AI");
    public static Counter<long> Requests { get; } = Meter.CreateCounter<long>("ai.requests");
    public static Histogram<double> Duration { get; } = Meter.CreateHistogram<double>("ai.duration", "ms");
    public static Counter<long> InputTokens { get; } = Meter.CreateCounter<long>("ai.input_tokens");
    public static Counter<long> OutputTokens { get; } = Meter.CreateCounter<long>("ai.output_tokens");
    public static Counter<long> Retries { get; } = Meter.CreateCounter<long>("ai.retries");
    public static Counter<long> CacheLookups { get; } = Meter.CreateCounter<long>("ai.cache.lookups");
}
