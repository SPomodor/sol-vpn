namespace Sol.Infrastructure.Zapret;

public sealed record StrategyScore(string Id, string Name, HostProbeResult[] Hosts, string? Error = null)
{
    public int Weighted => Hosts.Sum(h => h.Weighted);
    public int Maximum => Hosts.Sum(h => h.Maximum);
    public int Pages => Hosts.Count(h => h.Https.Passed);
    public bool IsCandidate => Id != "baseline";
    public double OverallRatio => Error == null && Maximum > 0 ? Weighted / (double)Maximum : -0.5;
    public bool IsGood => IsCandidate && Error == null && Pages > 0 && OverallRatio >= 0.75;
    public bool Perfect => Error == null && Hosts.Length > 0 && Hosts.All(h => h.Perfect);
    public double Ratio(bool discord) { var rows = Hosts.Where(h => DetailedServiceProbes.IsDiscord(h.Domain) == discord).ToArray();return rows.Sum(h => h.Weighted) / (double)Math.Max(1, rows.Sum(h => h.Maximum)); }
    public string Summary => Error ?? $"Страницы: {Pages}/{Hosts.Length} · баллы: {Weighted}/{Maximum}";
}
public sealed record AutoCheckResult(StrategyScore Baseline, StrategyScore[] Scores, StrategyScore? Best);

public static class StrategyAutoCheck
{
    public static StrategyScore? Best(IEnumerable<StrategyScore> scores) => scores.Where(s => s.Error == null && s.Pages > 0)
        .OrderByDescending(s => s.Weighted).ThenByDescending(s => s.Pages).FirstOrDefault();
    public static async Task<AutoCheckResult> RunAsync(IReadOnlyList<ZapretPreset> candidates,
        Func<ZapretPreset?, Task> activate, Func<CancellationToken, Task<HostProbeResult[]>> probe, Func<Task> restore,
        Action<string> status, Action<StrategyScore> completed, CancellationToken ct)
    {
        StrategyScore baseline = new("baseline", "Без zapret2", []);var scores = new List<StrategyScore>();
        try
        {
            status("Проверяем сеть без zapret2…");await activate(null);ct.ThrowIfCancellationRequested();
            baseline = new("baseline", "Без zapret2", await probe(ct));completed(baseline);
            for (var i = 0; i < candidates.Count; i++)
            {
                ct.ThrowIfCancellationRequested();var candidate = candidates[i];status($"{i + 1}/{candidates.Count} · {candidate.DisplayName}");
                StrategyScore score;
                try
                {
                    // Don't cancel an in-flight broker mutation: await it, then honour cancellation.
                    await activate(candidate);ct.ThrowIfCancellationRequested();
                    await Task.Delay(350, ct);
                    score = new(candidate.Id, candidate.DisplayName, await probe(ct));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e) { score = new(candidate.Id, candidate.DisplayName, [], e.Message); }
                scores.Add(score);completed(score);
            }
            return new(baseline, scores.ToArray(), Best(scores));
        }
        finally { status("Восстанавливаем исходное состояние…");await restore(); }
    }
}
