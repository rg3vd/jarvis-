using System.Globalization;
using System.Text.Json;
using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Core.Planning;
using Itachi.Core.Store;

namespace Itachi.Service;

public sealed record RoutineJob(string Id, string Name, string Kind, JsonElement Trigger, string[] Steps, bool Enabled, int Runs, int Failures, DateTimeOffset? LastRun, DateTimeOffset? LastAlert, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>
/// The owner's own automations, said in one sentence: «кожен вечір о 20:00 перевір ціну PS5», «коли відкриваю
/// Photoshop після 22:00 — нагадай спати», «коли ціна PS5 нижче 20000 — напиши мені». A routine is a trigger plus
/// steps ITACHI already understands, checked when it is saved. When it fires, the whole plan is shown before the
/// first step runs, and every step goes through the guardian at System origin: ordinary reversible things run on
/// their own, anything weighty waits for the owner. Price routines only watch recorded observations and alert —
/// on screen and on the phone; they never buy anything.
/// </summary>
public sealed class Routines(Kernel k)
{
    static RoutineJob Map(Row r) => new(r.Str("id"), r.Str("name"), r.Str("kind"), Json.Read<JsonElement>(r.Str("trigger")), Json.Read<string[]>(r.Str("steps")), r.Bool("enabled"), (int)r.Int("runs"), (int)r.Int("failures"), r.TimeN("last_run"), r.TimeN("last_alert"), r.Time("created"), r.Time("updated"));

    public List<RoutineJob> All() => k.Db.Query("SELECT * FROM routines ORDER BY created", null, Map);
    public List<RoutineJob> Active() => All().Where(x => x.Enabled).ToList();
    public RoutineJob? Find(string nameOrId) => All().FirstOrDefault(x => x.Id == nameOrId)
        ?? All().FirstOrDefault(x => x.Name.Contains(Memory.Norm(nameOrId), StringComparison.Ordinal) || Memory.Norm(nameOrId).Contains(x.Name));

    /// <summary>Saves or replaces a routine. Steps are checked here, so a bad sentence is refused at once, never at 20:00.</summary>
    public RoutineJob Save(string name, string kind, object trigger, string[] steps, Origin by = Origin.Owner)
    {
        if (kind is not ("time" or "window" or "price")) throw new ArgumentException($"Невідомий тригер «{kind}». Можна: time, window або price.");
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Рутині потрібна назва.");
        var n = Memory.Norm(name); if (n.Length > 60) n = n[..60];
        if (kind != "price" && steps.Length is 0 or > 10) throw new ArgumentException("Кроки мають бути від одного до десяти звичайних команд.");
        if (kind != "price" && k.Workflows.CheckSteps(steps) is { Problem: { } wrong }) throw new ArgumentException(wrong);
        var el = Json.Element(trigger);
        if (kind == "time" && (!TimeOnly.TryParse(el.Str("at"), CultureInfo.InvariantCulture, out _))) throw new ArgumentException("Для рутини за часом потрібен час, наприклад «20:00».");
        if (kind == "window" && (el.Str("app") ?? "").Trim().Length < 2) throw new ArgumentException("Для рутини за вікном потрібна назва програми або слів із заголовка.");
        if (kind == "price" && (el.Num("below") is not { } line || line <= 0))
            throw new ArgumentException("Для цінової рутини потрібна сума нижче якої сповіщати.");
        var now = k.Clock.Now;
        var id = k.Db.Scalar("SELECT id FROM routines WHERE name=$n", new { n }) as string ?? Ids.New("rtn");
        k.Db.Exec(
            """
            INSERT INTO routines(id,name,kind,trigger,steps,enabled,created,updated) VALUES($id,$n,$kind,$tr,$st,1,$now,$now)
            ON CONFLICT(name) DO UPDATE SET kind=$kind, trigger=$tr, steps=$st, enabled=1, updated=$now
            """,
            new { id, n, kind, tr = Json.Write(trigger), st = Json.Write(steps), now });
        k.Events.Publish("routine.saved", new { id, name = n, kind, steps = steps.Length }, by, "routines");
        return k.Db.Query("SELECT * FROM routines WHERE id=$id", new { id }, Map).First();
    }

    public bool Forget(string nameOrId, Origin by = Origin.Owner)
    {
        var j = Find(nameOrId); if (j == null) return false;
        k.Db.Exec("DELETE FROM routines WHERE id=$id", new { id = j.Id });
        k.Events.Publish("routine.removed", new { j.Id, j.Name }, by, "routines");
        return true;
    }

    public RoutineJob? Toggle(string nameOrId, bool on, Origin by = Origin.Owner)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Лише власник вмикає або вимикає свої рутини.");
        var j = Find(nameOrId); if (j == null) return null;
        k.Db.Exec("UPDATE routines SET enabled=$on, updated=$now WHERE id=$id", new { on, now = k.Clock.Now, id = j.Id });
        k.Events.Publish(on ? "routine.enabled" : "routine.disabled", new { j.Id, j.Name }, by, "routines");
        return Find(j.Id);
    }

    /// <summary>How the trigger reads in words, for previews, lists and the tools.</summary>
    public static string Describe(RoutineJob j) => j.Kind switch
    {
        "time" => $"кожен день о {j.Trigger.Str("at")}",
        "window" => "коли у фокусі " + (j.Trigger.Str("app") ?? "") + (j.Trigger.Str("after") is { Length: > 0 } a ? $" після {a}" : ""),
        _ => $"коли {(j.Trigger.Str("product") ?? "PlayStation 5")} дешевше за {j.Trigger.Num("below") ?? 0:0} грн{(string.IsNullOrWhiteSpace(j.Trigger.Str("city")) ? "" : $" ({j.Trigger.Str("city")})")}",
    };

    /// <summary>Claims the right to fire, atomically, so two loops can never double-run the same routine.</summary>
    bool Claim(string id, string column, DateTimeOffset before)
    {
        if (column is not ("last_run" or "last_alert")) return false;
        return k.Db.Exec($"UPDATE routines SET {column}=$now, runs=runs+1 WHERE id=$id AND enabled=1 AND ({column} IS NULL OR {column} < $before)", new { now = k.Clock.Now, id, before }) > 0;
    }

    async Task Fire(RoutineJob j)
    {
        k.Events.Publish("routine.fired", new { j.Id, j.Name, j.Kind, steps = j.Steps.Length }, Origin.System, "routines");
        if (j.Steps.Length == 0) return;
        try { var r = await k.Assistant.RunRoutine(j.Name, j.Steps); Mark(j.Id, r.Ok); }
        catch (Exception e) { Mark(j.Id, false); Log.Error("routine " + j.Name, e); }
    }
    void Mark(string id, bool ok) => k.Db.Exec("UPDATE routines SET failures=failures+$f WHERE id=$id", new { f = ok ? 0 : 1, id });

    /// <summary>Time triggers, checked every twenty seconds. One run a day, even across a restart.</summary>
    public async Task Due()
    {
        var now = k.Clock.Now;
        foreach (var j in Active().Where(x => x.Kind == "time"))
        {
            if (!TimeOnly.TryParse(j.Trigger.Str("at"), CultureInfo.InvariantCulture, out var t)) continue;
            var day = now.LocalDateTime.Date;
            if (now.LocalDateTime.TimeOfDay < t.ToTimeSpan() || j.LastRun?.LocalDateTime.Date == day) continue;
            if (!Claim(j.Id, "last_run", day + t.ToTimeSpan())) continue;
            await Fire(j);
        }
    }

    /// <summary>Window triggers, checked with the presence loop every few seconds. Half an hour between fires.</summary>
    public async Task WindowTick(Presence? p)
    {
        if (p == null || k.Attention.Mode(p).Mode is not (Quiet.None or Quiet.Break)) return;
        var now = k.Clock.Now; var here = Memory.Norm(p.Activity.Window.App + " " + p.Activity.Window.Title);
        foreach (var j in Active().Where(x => x.Kind == "window"))
        {
            var want = Memory.Norm(j.Trigger.Str("app") ?? ""); if (want.Length < 2 || !here.Contains(want)) continue;
            if (j.Trigger.Str("after") is { Length: > 0 } a && TimeOnly.TryParse(a, CultureInfo.InvariantCulture, out var after) && now.LocalDateTime.TimeOfDay < after.ToTimeSpan()) continue;
            if (!Claim(j.Id, "last_run", now - TimeSpan.FromMinutes(30))) continue;
            await Fire(j); break;
        }
    }

    /// <summary>
    /// Price triggers: honest by construction. They look only at prices actually recorded, so an alert says the price
    /// was seen under the line, and the check is only as fresh as the last observation. One alert per six hours.
    /// </summary>
    public async Task PriceTick()
    {
        var now = k.Clock.Now;
        foreach (var j in Active().Where(x => x.Kind == "price"))
        {
            if (j.Trigger.Num("below") is not { } line || line <= 0) continue;
            var product = string.IsNullOrWhiteSpace(j.Trigger.Str("product")) ? "PlayStation 5" : j.Trigger.Str("product")!;
            var city = string.IsNullOrWhiteSpace(j.Trigger.Str("city")) ? null : j.Trigger.Str("city");
            if (j.LastAlert is { } la && now - la < TimeSpan.FromHours(6)) continue;
            var best = k.Shops.BestNow(product, city);
            if (best == null || best.Price > line) continue;
            if (!Claim(j.Id, "last_alert", now - TimeSpan.FromHours(6))) continue; // claimed only once a crossing is real
            var what = $"{product}: {best.Store} — {best.Price:0} {best.Currency} (нижче {line:0} грн)";
            k.Alerts.Notify("price", what, $"Рутина «{j.Name}»", Origin.System);
            k.Events.Publish("price.under", new { j.Id, product, store = best.Store, price = best.Price, below = line }, Origin.System, "routines");
            await k.Offer("price." + j.Id, Severity.Attention, $"Ціна впала: {what}.", new("shops", [new Headline(product, $"Нижче {line:0} грн"), new Facts([new FactItem(best.Store, $"{best.Price:0} {best.Currency}")]), new Notice($"Сповіщення надіслано на телефон. Ціна з останнього спостереження ({Phrase.Ago(best.ObservedAt, now)}).")], null, 20), routine: true);
            if (j.Steps.Length > 0) await Fire(j);
        }
    }

    public Routines Watch() { k.Events.Subscribe("shop.observed", _ => PriceTick(), 4); return this; }
}
