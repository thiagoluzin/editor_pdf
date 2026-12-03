using System.Diagnostics;

namespace PDFStudio.Core.Diagnostics;

/// <summary>
/// Limiares de orçamento de desempenho (ms) para operações principais em desktops Tier-1.
/// </summary>
public sealed record PerformanceBudgetThresholds(
    int MaxOpenMs = 4000,
    int MaxFirstRenderMs = 2000,
    int MaxSearchMs = 2000,
    int MaxSaveMs = 4000);

public sealed record PerformanceMetric(string Operation, double ElapsedMs, int BudgetMs)
{
    public bool WithinBudget => ElapsedMs <= BudgetMs;
}

public sealed record PerformanceBudgetReport(IReadOnlyList<PerformanceMetric> Metrics)
{
    public bool AllWithinBudget => Metrics.All(m => m.WithinBudget);

    public string Summary => string.Join(" | ",
        Metrics.Select(m => $"{m.Operation}: {m.ElapsedMs:0.#} ms (limite {m.BudgetMs} ms)"));
}

/// <summary>
/// Utilitário de medição de orçamento de desempenho para abertura, renderização, busca e gravação.
/// </summary>
public static class PerformanceBudgets
{
    public static PerformanceBudgetThresholds DesktopTier1 { get; } = new();

    public static async Task<PerformanceMetric> MeasureAsync(string operation, int budgetMs, Func<Task> action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(action);
        var sw = Stopwatch.StartNew();
        await action().ConfigureAwait(false);
        sw.Stop();
        return new PerformanceMetric(operation, sw.Elapsed.TotalMilliseconds, budgetMs);
    }

    public static PerformanceMetric Measure(string operation, int budgetMs, Action action)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentNullException.ThrowIfNull(action);
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return new PerformanceMetric(operation, sw.Elapsed.TotalMilliseconds, budgetMs);
    }
}
