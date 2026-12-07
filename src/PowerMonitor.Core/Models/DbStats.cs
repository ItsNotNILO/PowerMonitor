namespace PowerMonitor.Core.Models;

/// <summary>Resumo de uma série de registros (uma tomada, ou o PC estimado).</summary>
public sealed record SeriesStats(
    string Series, string Origin, long Rows, DateTimeOffset First, DateTimeOffset Last,
    double Kwh, double MaxWatts, double MinIntervalSeconds, double MaxIntervalSeconds);

public sealed record DbStats(IReadOnlyList<SeriesStats> Series, long TotalRows, long InvalidRows);
