using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Planning;

namespace Itachi.Service;

/// <summary>
/// Overnight Mode: queued research, reports and shop sweeps run only when the owner turned the night mode on,
/// only between 23:00 and 06:00, and never while the emergency stop is active. A browse job walks real shop
/// pages and records prices actually seen; nothing is bought, sent or submitted at night, ever.
/// </summary>
public static class OvernightRunner
{
    public static bool IsNight(DateTimeOffset now) => now.LocalDateTime.Hour >= 23 || now.LocalDateTime.Hour < 6;

    public static async Task<int> RunDueAsync(Kernel k, CancellationToken c)
    {
        if (!k.Settings.Flag("overnight.enabled") || k.Guardian.Halted) return 0;
        k.Overnight.RecoverStale(); // a job a restart interrupted goes back to the queue, not to oblivion
        if (!IsNight(k.Clock.Now)) return 0;
        var ran = 0;
        foreach (var job in k.Overnight.Pending().Take(3))
        {
            c.ThrowIfCancellationRequested();
            try
            {
                k.Overnight.Mark(job.Id, "running", null);
                var result = job.Kind switch
                {
                    "research" => (await Research.Topic(k, job.Payload, "uk", c)).Text,
                    "report" => MorningReport(k),
                    "browse" => await BrowseNight(k, job.Payload, c),
                    _ => "Невідомий вид нічного завдання.",
                };
                k.Overnight.Mark(job.Id, "done", result); ran++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { k.Overnight.Mark(job.Id, "failed", e.Message); ran++; }
        }
        return ran;
    }

    /// <summary>The night shop sweep: the browser agent walks the shops, each price seen is recorded as an observation
    /// through the guardian, progress is checkpointed per shop, and a matching mission learns the best price —
    /// its purchase checklist ticks "price" only when the goal price was actually seen tonight.</summary>
    static async Task<string> BrowseNight(Kernel k, string payload, CancellationToken c)
    {
        var product = "PlayStation 5"; string? city = k.Settings.Get("city"); var max = 5;
        try
        {
            var p = Json.Read<System.Text.Json.JsonElement>(payload ?? "");
            if (p.ValueKind == System.Text.Json.JsonValueKind.Object) { product = p.Str("product") ?? product; city = p.Str("city") ?? city; max = (int)Math.Clamp(p.Num("max") ?? 5, 1, 8); }
        }
        catch (Exception) { if (!string.IsNullOrWhiteSpace(payload)) product = payload.Trim(); }
        var route = Shops.Route(product, max);
        var run = k.Agents.Create("overnight", $"Нічний обхід магазинів: {product}", payload ?? "", route[0].Store);
        try
        {
            var result = await AgentOps.ShopSweep(k, product, city, max, c, async (store, price, url) =>
            {
                var r = await k.Guardian.Run(new("money.record", new { store, product, price }, Origin.System, "overnight browse", $"Record swept price {store}"), $"Зафіксувати ціну: {store} — {price:0}", _ => { k.Shops.Observe(store, product, price, url: url, city: city, note: "нічний обхід"); return Task.FromResult(new Outcome(true, "Записано.", true)); }, cancel: c);
                return r.Ok ? "ok" : r.Message;
            }, store => k.Agents.Checkpoint(run.Id, store, null));
            if (result.StartsWith("NOT DONE")) throw new InvalidOperationException(result);
            var extra = "";
            var best = k.Shops.BestNow(product, city);
            var mission = k.Missions.Find(product) ?? (k.Missions.All().Count == 1 ? k.Missions.All()[0] : null);
            if (best != null && mission != null)
            {
                var line = $"Місія «{mission.Title}»: найкраща ціна зараз {best.Price:0} {best.Currency} ({best.Store}).";
                if (mission.Goal is { } goal && best.Price <= goal)
                {
                    var r = await k.Guardian.Run(new("money.record", new { mission = mission.Title, item = "price" }, Origin.System, "overnight browse", "Tick price checklist"), $"Позначити ціну перевіреною для «{mission.Title}»", _ => { k.Missions.SetChecklist(mission.Id, "price", true); return Task.FromResult(new Outcome(true, "Ціну позначено перевіреною.", true)); }, cancel: c);
                    if (r.Ok) line += " Ціну цілі досягнуто — пункт чеклиста позначено.";
                }
                extra = " " + line;
            }
            k.Agents.Close(run.Id, "done");
            return result + extra;
        }
        catch (Exception e)
        {
            try { k.Agents.Checkpoint(run.Id, run.NextStep, e.Message); k.Agents.Close(run.Id, "failed"); } catch (Exception) { }
            throw;
        }
    }

    static string MorningReport(Kernel k)
    {
        var p = k.Plan();
        var brief = k.Briefer.Start(p, k.Issues(p), null, null);
        var overnight = k.Overnight.All(5);
        var recent = overnight.Count == 0 ? "" : " Нічні завдання: " + string.Join("; ", overnight.Take(3).Select(j => $"{j.Title} — {j.Status}"));
        return brief.Spoken + recent;
    }
}
