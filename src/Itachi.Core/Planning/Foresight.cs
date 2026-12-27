using Itachi.Core.Store;

namespace Itachi.Core.Planning;

/// <summary>One decision as the engine sees it. Unknowns are null and score neutral — the engine never invents a budget, a deadline or a risk.</summary>
public sealed record DecisionCase(string Title, double? Cost, string? Currency, double? BudgetLeft, bool AdvancesGoal, string? GoalTitle, bool ContradictsGoal, int Risk1To5, bool Reversible, int? DaysToDeadline, int PastSimilarDecisions = 0);
public sealed record FactorScore(string Key, double Score, double Weight);
/// <summary>Score 0–100 with a verdict key: recommend, consider, wait or avoid.</summary>
public sealed record DecisionResult(double Score, string Verdict, FactorScore[] Factors);
public sealed record DecisionRecord(string Id, string Title, double Score, string Verdict, double? Cost, string Currency, DateTimeOffset Created);

/// <summary>
/// The Personal Decision Engine: a transparent weighing, not an oracle. Budget (30%), fit to a goal (25%), risk (20%),
/// reversibility (15%) and timeliness (10%), with caps: a purchase that both contradicts a saving goal and exceeds the
/// budget can score at most 34, and an irreversible risky step at most 54. Every factor is reported, so the owner can
/// see exactly why the verdict came out as it did.
/// </summary>
public static class DecisionEngine
{
    public static DecisionResult Evaluate(DecisionCase c)
    {
        var budget = c.BudgetLeft is not { } b ? 50 : c.Cost is not { } cost ? 60 : cost <= b * 0.5 ? 100 : cost <= b ? 70 : 20;
        var goal = c.AdvancesGoal ? 90 : c.ContradictsGoal ? 10 : 50;
        var risk = 110 - Math.Clamp(c.Risk1To5, 1, 5) * 20;
        var reversible = c.Reversible ? 85 : 30;
        var urgency = c.DaysToDeadline is not { } d ? 60 : d <= 0 ? 85 : d <= 7 ? 75 : d <= 30 ? 55 : 45;
        var factors = new[]
        {
            new FactorScore("budget", budget, .30), new FactorScore("goal", goal, .25), new FactorScore("risk", risk, .20),
            new FactorScore("reversible", reversible, .15), new FactorScore("urgency", urgency, .10),
        };
        var score = factors.Sum(f => f.Score * f.Weight) + (c.PastSimilarDecisions > 0 ? 4 : 0);
        score = Math.Clamp(score, 0, 100);
        if (c.ContradictsGoal && c.BudgetLeft is { } left && c.Cost is { } spend && spend > left) score = Math.Min(score, 34);
        if (!c.Reversible && c.Risk1To5 >= 4) score = Math.Min(score, 54);
        var verdict = score >= 70 ? "recommend" : score >= 55 ? "consider" : score >= 35 ? "wait" : "avoid";
        return new(score, verdict, factors);
    }
}

/// <summary>A named variant of a decision case, with its assumption in the label.</summary>
public sealed record Scenario(string Key, string Label, DecisionCase Case);
public sealed record ScenarioResult(string Key, string Label, DecisionResult Result);

/// <summary>Runs the same case through the engine under different stated assumptions and ranks them. The numbers are the engine's weighing, not a price forecast.</summary>
public static class FutureSimulator
{
    public static Scenario[] DefaultScenarios(DecisionCase c) =>
    [
        new("now", "Купити зараз", c),
        new("wait", "Почекати 30 днів (ціна та сама)", c with { DaysToDeadline = (c.DaysToDeadline ?? 0) + 30 }),
        new("skip", "Не купувати (витрат немає, ціль не рухається)", c with { Cost = 0, AdvancesGoal = false, ContradictsGoal = false }),
    ];

    public static ScenarioResult[] Simulate(IReadOnlyList<Scenario> scenarios) =>
        scenarios.Select(s => new ScenarioResult(s.Key, s.Label, DecisionEngine.Evaluate(s.Case))).OrderByDescending(r => r.Result.Score).ToArray();
}

/// <summary>Remembers decisions already made, so similar new ones can be weighed against them.</summary>
public sealed class DecisionLog(Db db, EventLog events, IClock clock)
{
    public DecisionRecord Record(DecisionCase c, DecisionResult r)
    {
        var now = clock.Now; var rec = new DecisionRecord(Ids.New("dec"), c.Title, r.Score, r.Verdict, c.Cost, c.Currency ?? "UAH", now);
        db.Exec("INSERT INTO decisions VALUES($Id,$Title,$Score,$Verdict,$Cost,$Currency,$Created)", rec);
        events.Publish("decision.recorded", new { rec.Id, rec.Title, rec.Score, rec.Verdict }, Origin.System, "decisions");
        return rec;
    }

    public List<DecisionRecord> Recent(int limit = 20) => db.Query("SELECT * FROM decisions ORDER BY created DESC LIMIT $limit", new { limit },
        r => new DecisionRecord(r.Str("id"), r.Str("title"), r.Num("score"), r.Str("verdict"), r.NumN("cost"), r.Str("currency"), r.Time("created")));

    /// <summary>How many earlier recommended decisions share words with this one — consistency with oneself counts, a little.</summary>
    public int CountRecommendedSimilar(string title)
    {
        var want = Memory.Norm(title).Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length > 2).ToHashSet();
        return Recent(50).Count(d => d.Verdict is "recommend" or "consider" && Memory.Norm(d.Title).Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(want.Contains));
    }
}

/// <summary>Predictive problem detection over what is already recorded: the disk-fill trend and repeated failures in the ledger.</summary>
public static class Watchtower
{
    /// <summary>Extrapolates the disk trend to a threshold (10 GB free). Needs at least half a day of samples; returns null within 30 days is too far to call.</summary>
    public static DateTimeOffset? DiskFullAt(IReadOnlyList<(DateTimeOffset At, double FreeGb)> samples, double thresholdGb = 10)
    {
        if (samples.Count < 2) return null;
        var first = samples.OrderBy(x => x.At).First(); var last = samples.OrderBy(x => x.At).Last();
        var spanDays = (last.At - first.At).TotalDays;
        if (spanDays < 0.5) return null;
        var perDay = (last.FreeGb - first.FreeGb) / spanDays;
        if (perDay >= -0.05) return null;
        var daysLeft = (last.FreeGb - thresholdGb) / -perDay;
        return daysLeft is < 0 or > 30 ? null : last.At.AddDays(daysLeft);
    }

    public static List<Issue> Issues(IReadOnlyList<(DateTimeOffset At, double FreeGb)> disk, IReadOnlyList<(string Capability, int Count, DateTimeOffset Since)> failures, DateTimeOffset now)
    {
        var found = new List<Issue>();
        if (DiskFullAt(disk) is { } at)
            found.Add(new("disk-forecast", at - now < TimeSpan.FromDays(3) ? Severity.Urgent : Severity.Attention,
                $"Диск заповниться приблизно {Phrase.Day(at, now)}.", "За останніми спостереженнями вільне місце зменшується стабільно.", at, [],
                "Звільнити місце заздалегідь: великі папки, старі рендери, кеші.", "Можу показати найбільші папки.", "Вибрати, що видалити"));
        foreach (var (capability, count, since) in failures.Where(f => f.Count >= 3))
            found.Add(new($"repeat-fail:{capability}", Severity.Attention,
                $"«{capability}» завершувався з помилкою {count} рази за тиждень.", $"Перша помилка — {Phrase.Day(since, now)}.", null, [],
                "Спробувати іншим способом або повідомити про проблему.", null, null));
        return found;
    }
}
