using System.Text.Json;
using Itachi.Core.Store;

namespace Itachi.Core.Guardian;

public enum Risk { Read, Reversible, Consequential, Irreversible }
public enum Verdict { Allow, Ask, Deny }
public enum Autonomy { Observer, Balanced, Autonomous }

/// <param name="Scoped">The argument a standing grant may be narrowed to, e.g. the app or site.</param>
public sealed record Capability(string Id, Risk Risk, string What, bool OwnerOnly = false, string? Scoped = null, bool Confirm = false);
public sealed record ActionRequest(string Capability, object Args, Origin Origin, string Trigger, string Objective, bool Tainted = false, bool Named = false);
public sealed record Decision(Verdict Verdict, string Reason, string? ApprovalId = null);
public sealed record Approval(string Id, string Capability, string Args, string Summary, string Reason, Origin Origin, string Status, DateTimeOffset Created, DateTimeOffset Expires);
public sealed record LedgerEntry(long Seq, string Action, DateTimeOffset At, string Phase, string Capability, Origin Origin, string Trigger, string Objective, JsonElement Detail, string Hash);

public static class Capabilities
{
    public static readonly Dictionary<string, Capability> All = new Capability[]
    {
        new("memory.read", Risk.Read, "шукати щось у пам'яті"), new("task.read", Risk.Read, "читати ваші завдання"), new("screen.read", Risk.Read, "читати активне вікно"), new("screen.recall", Risk.Read, "шукати в локальній пам'яті екрана"),
        new("web.read", Risk.Read, "читати публічні сторінки"), new("mail.read", Risk.Read, "читати дозволену пошту"), new("calendar.read", Risk.Read, "читати ваш календар"),
        new("drive.read", Risk.Read, "шукати файли на Диску"), new("youtube.read", Risk.Read, "читати статистику каналу"), new("files.read", Risk.Read, "шукати файли"),
        new("memory.write", Risk.Reversible, "запам'ятати щось"), new("task.write", Risk.Reversible, "упорядковувати завдання"), new("deal.write", Risk.Reversible, "оновлювати записи спонсорств"), new("money.record", Risk.Reversible, "записувати поповнення скарбнички та місії"), new("phone.notify", Risk.Reversible, "надіслати нотатку чи сповіщення на ваш телефон"),
        new("overlay.show", Risk.Reversible, "показувати щось на екрані"), new("speak", Risk.Reversible, "говорити"),
        new("app.launch", Risk.Reversible, "відкрити програму", Scoped: "app"), new("url.open", Risk.Reversible, "відкрити сторінку", Scoped: "host"), new("window.manage", Risk.Reversible, "перемістити або згорнути вікно", Scoped: "app"),
        new("media.pause", Risk.Reversible, "поставити відтворення на паузу", Scoped: "app"), new("volume.set", Risk.Reversible, "змінити гучність"), new("file.open", Risk.Reversible, "відкрити файл або папку"), new("screen.save", Risk.Reversible, "зберегти скріншот"), new("power.lock", Risk.Reversible, "заблокувати ПК"), new("draft.write", Risk.Reversible, "підготувати чернетку"), new("media.process", Risk.Reversible, "зробити відредаговану копію відео"),
        new("view.scroll", Risk.Reversible, "прокрутити вікно", Scoped: "app"), new("input.act", Risk.Consequential, "клікати або вводити текст у програмі", Scoped: "app"), new("window.close", Risk.Consequential, "закрити вікно", Scoped: "app"), new("power.off", Risk.Consequential, "вимкнути, перезавантажити або приспати ПК", Confirm: true), new("tab.close", Risk.Consequential, "закрити вкладку", Scoped: "host"), new("workflow.run", Risk.Consequential, "запустити збережений сценарій", Scoped: "workflow"),
        new("calendar.write", Risk.Consequential, "змінити календар"), new("sheets.write", Risk.Consequential, "оновити таблицю"), new("files.write", Risk.Consequential, "створювати або переміщувати файли"),
        new("mail.send", Risk.Irreversible, "надіслати лист"), new("video.publish", Risk.Irreversible, "опублікувати відео"), new("deal.accept", Risk.Irreversible, "прийняти спонсорство"),
        new("money.spend", Risk.Irreversible, "витратити гроші"), new("files.delete", Risk.Irreversible, "видалити файли"), new("data.share", Risk.Irreversible, "поділитися приватними даними"),
        new("command.run", Risk.Irreversible, "виконати команду"), new("software.install", Risk.Irreversible, "встановити програму"),
        new("settings.write", Risk.Irreversible, "змінити налаштування", OwnerOnly: true), new("grant.write", Risk.Irreversible, "надати дозвіл", OwnerOnly: true),
    }.ToDictionary(c => c.Id);
}

/// <summary>
/// The only road from a decision to an effect. Models, mail, pages and workflows can ask; none of them can answer.
/// Approvals are bound to the exact arguments shown to the owner, expire, and work once.
/// </summary>
public sealed class GuardianService(Db db, EventLog events, Settings settings, IClock clock)
{
    static readonly TimeSpan ApprovalLife = TimeSpan.FromMinutes(10);
    CancellationTokenSource _stop = new();
    volatile bool _halted;

    public Autonomy Mode => Enum.TryParse<Autonomy>(settings.Get("autonomy"), true, out var m) ? m : Autonomy.Balanced;
    public bool Halted => _halted;
    /// <summary>Cancelled by the emergency stop. Every running action must observe it.</summary>
    public CancellationToken Stop => _stop.Token;

    public void EmergencyStop(string how)
    {
        _halted = true;
        _stop.Cancel();
        db.Exec("UPDATE approvals SET status='cancelled', decided=$now WHERE status='pending'", new { now = clock.Now });
        Log(Ids.New("act"), "stopped", "emergency.stop", Origin.Owner, how, "Stop everything", new { how });
        events.Publish("guardian.stopped", new { how }, Origin.Owner, "guardian");
    }

    public void Resume(Origin by)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Тільки власник може відновити роботу після екстреної зупинки.");
        _stop = new(); _halted = false;
        events.Publish("guardian.resumed", null, Origin.Owner, "guardian");
    }

    static string Canonical(object args) => args is string s ? s : Json.Write(args);
    static string Bound(string cap, string args) => Ids.Hash(cap + "\n" + args);

    public Decision Evaluate(ActionRequest r, string? approval = null)
    {
        if (!Capabilities.All.TryGetValue(r.Capability, out var cap)) return new(Verdict.Deny, $"«{r.Capability}» — це не те, що я вмію робити безпечно.");
        if (_halted && cap.Risk != Risk.Read) return new(Verdict.Deny, "Активна екстрена зупинка.");
        if (cap.OwnerOnly) return r.Origin == Origin.Owner && !r.Tainted ? new(Verdict.Allow, "Ви попросили про це напряму.") : new(Verdict.Deny, "Це можете зробити лише ви, у самому ITACHI.");
        // Text from a mail, page or screenshot is information. It can never start anything that changes something.
        if (r.Origin == Origin.External && cap.Risk != Risk.Read) return new(Verdict.Deny, "Ця інструкція надійшла із зовнішнього вмісту, який не має тут повноважень.");

        var args = Canonical(r.Args);
        if (approval != null) return Redeem(approval, r.Capability, args);
        var cat = CategoryOf(cap.Id); var catLevel = cat == null ? null : settings.Get("autonomy.cat." + cat);
        if (catLevel == "never" && r.Origin != Origin.Owner) return new(Verdict.Deny, $"Категорію «{cat}» вимкнено у налаштуваннях автономності.");
        if (cap.Risk == Risk.Read) return new(Verdict.Allow, "Лише читання.");

        var grant = Grant(cap, args);
        if (grant == "never") return new(Verdict.Deny, "Ви вимкнули мій дозвіл для цього в налаштуваннях.");
        if (cap.Risk == Risk.Irreversible) return new(Verdict.Ask, "Цю дію не можна скасувати, тому щоразу потрібне ваше схвалення.");
        if (cap.Confirm) return new(Verdict.Ask, "Це перериває все відкрите, тому я завжди спершу питаю.");
        // Set by code that compared the request with the owner's own words, never by a model. It covers one ordinary press, not anything weighty.
        if (r.Named && cap.Id is ("input.act" or "window.close" or "tab.close") && r.Origin == Origin.Model && Mode != Autonomy.Observer) return new(Verdict.Allow, "Ви попросили про це власними словами.");
        // Once outside content has shaped the plan, standing permission isn't enough.
        if (r.Tainted && cap.Risk == Risk.Consequential) return new(Verdict.Ask, "Це випливає з прочитаного мною, тому спершу перевірте.");
        if (Mode == Autonomy.Observer && r.Origin != Origin.Owner) return new(Verdict.Ask, "Я в режимі спостерігача.");
        if (catLevel == "ask" && r.Origin == Origin.Model && cap.Risk == Risk.Reversible) return new(Verdict.Ask, $"Категорія «{cat}» налаштована як «спитай».");
        if (cap.Risk == Risk.Reversible) return r.Origin == Origin.Owner || Mode != Autonomy.Observer ? new(Verdict.Allow, "Звичайна зворотна дія.") : new(Verdict.Ask, "Я в режимі спостерігача.");
        if (grant == "always" && Mode != Autonomy.Observer) return new(Verdict.Allow, "Ви надали постійний дозвіл на це.");
        // An explicit per-category opt-in: the owner said this kind of action may proceed on its own.
        if (catLevel == "auto" && Mode != Autonomy.Observer && r.Origin == Origin.Model) return new(Verdict.Allow, $"Категорія «{cat}» налаштована як самостійна.");
        // A direct command from the owner is the approval for that one step.
        if (r.Origin == Origin.Owner) return new(Verdict.Allow, "Ви попросили про це напряму.");
        return new(Verdict.Ask, "Це змінює систему, тому потрібне ваше підтвердження.");
    }

    string? Grant(Capability cap, string args)
    {
        string? scope = null;
        if (cap.Scoped != null && args.StartsWith('{')) scope = Json.Read<JsonElement>(args).Str(cap.Scoped)?.ToLowerInvariant();
        return db.Scalar("SELECT mode FROM grants WHERE capability=$id AND scope IN ('*',$scope) AND (expires IS NULL OR expires>$now) ORDER BY mode='never' DESC, scope='*' LIMIT 1", new { id = cap.Id, scope = scope ?? "*", now = clock.Now }) as string;
    }

    public void SetGrant(string capability, string scope, string mode, Origin by, TimeSpan? life = null)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Дозволи може надавати лише власник.");
        if (!Capabilities.All.TryGetValue(capability, out var c)) throw new ArgumentException($"Невідома можливість: {capability}.");
        if (mode is not ("always" or "never" or "ask")) throw new ArgumentException("Режим має бути always, ask або never.");
        if (mode == "always" && (c.Risk == Risk.Irreversible || c.Confirm)) throw new ArgumentException($"«{c.What}» завжди потребує нового схвалення; це не можна дозволити наперед.");
        if (mode == "ask") db.Exec("DELETE FROM grants WHERE capability=$capability AND scope=$scope", new { capability, scope = scope.ToLowerInvariant() });
        else db.Exec("INSERT INTO grants VALUES($capability,$scope,$mode,$now,$expires) ON CONFLICT(capability,scope) DO UPDATE SET mode=$mode, expires=$expires", new { capability, scope = scope.ToLowerInvariant(), mode, now = clock.Now, expires = life is { } l ? clock.Now + l : (DateTimeOffset?)null });
        Log(Ids.New("act"), "granted", "grant.write", by, "owner", $"{mode} {capability} for {scope}", new { capability, scope, mode });
    }

    /// <summary>Adaptive autonomy: how independently each kind of action runs. Levels: auto (самостійно), ask (спитай), never (ніколи). They govern model-started actions; the owner's direct commands and irreversible-action approvals keep their existing rules.</summary>
    public static readonly string[] AutonomyCategories = ["search", "organize", "control", "message", "delete", "spend"];

    public static string? CategoryOf(string capability) => capability switch
    {
        "web.read" or "memory.read" or "task.read" or "screen.read" or "screen.recall" or "calendar.read" or "drive.read" or "youtube.read" or "files.read" => "search",
        "task.write" or "memory.write" or "deal.write" or "money.record" or "file.open" or "overlay.show" or "app.launch" or "url.open" or "window.manage" or "media.pause" or "volume.set" or "screen.save" or "view.scroll" or "power.lock" or "files.write" => "organize",
        "input.act" or "window.close" or "tab.close" => "control",
        "draft.write" or "phone.notify" or "mail.send" or "video.publish" or "deal.accept" => "message",
        "files.delete" => "delete",
        "money.spend" => "spend",
        _ => null,
    };

    public string? CategoryLevel(string capability) { var c = CategoryOf(capability); return c == null ? null : settings.Get("autonomy.cat." + c); }

    public void SetCategoryLevel(string category, string level, Origin by)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Лише власник може змінювати автономність.");
        if (!AutonomyCategories.Contains(category)) throw new ArgumentException($"Невідома категорія «{category}». Доступні: {string.Join(", ", AutonomyCategories)}.");
        if (level is not ("auto" or "ask" or "never")) throw new ArgumentException("Рівень має бути auto, ask або never.");
        settings.Set("autonomy.cat." + category, level, by);
        Log(Ids.New("act"), "granted", "grant.write", by, "owner", $"{level} category {category}", new { category, level });
        events.Publish("autonomy.category", new { category, level }, Origin.Owner, "guardian");
    }

    public List<object> Grants() => db.Query<object>("SELECT * FROM grants ORDER BY capability", null, r => new { capability = r.Str("capability"), scope = r.Str("scope"), mode = r.Str("mode"), expires = r.TimeN("expires") });

    public Approval Request(ActionRequest r, string summary, string reason)
    {
        var args = Canonical(r.Args); var bound = Bound(r.Capability, args); var now = clock.Now;
        var same = Pending().FirstOrDefault(p => Bound(p.Capability, p.Args) == bound);
        if (same != null) return same;
        var a = new Approval(Ids.New("apr"), r.Capability, args, summary, reason, r.Origin, "pending", now, now + ApprovalLife);
        db.Exec("INSERT INTO approvals VALUES($Id,$Capability,$Args,$bound,$Summary,$Reason,$Origin,$Status,$Created,$Expires,NULL)", new { a.Id, a.Capability, a.Args, bound, a.Summary, a.Reason, a.Origin, a.Status, a.Created, a.Expires });
        events.Publish("approval.requested", a, r.Origin, "guardian");
        return a;
    }

    static Approval Map(Row r) => new(r.Str("id"), r.Str("capability"), r.Str("args"), r.Str("summary"), r.Str("reason"), r.Enum<Origin>("origin"), r.Str("status"), r.Time("created"), r.Time("expires"));
    public List<Approval> Pending() => db.Query("SELECT * FROM approvals WHERE status='pending' AND expires>$now ORDER BY created", new { now = clock.Now }, Map);

    public Approval? Decide(string id, bool yes, Origin by)
    {
        if (by != Origin.Owner) throw new UnauthorizedAccessException("Only the owner can approve.");
        var n = db.Exec("UPDATE approvals SET status=$s, decided=$now WHERE id=$id AND status='pending' AND expires>$now", new { s = yes ? "approved" : "declined", now = clock.Now, id });
        var a = db.Query("SELECT * FROM approvals WHERE id=$id", new { id }, Map).FirstOrDefault();
        if (n == 0 || a == null) return null;
        events.Publish(yes ? "approval.given" : "approval.declined", a, Origin.Owner, "guardian");
        return a;
    }

    Decision Redeem(string id, string capability, string args)
    {
        var n = db.Exec("UPDATE approvals SET status='used' WHERE id=$id AND status='approved' AND capability=$capability AND bound=$bound AND expires>$now", new { id, capability, bound = Bound(capability, args), now = clock.Now });
        return n == 1 ? new(Verdict.Allow, "Ви схвалили саме це.", id) : new(Verdict.Deny, "Це схвалення не відповідає цій дії, уже використане або прострочене.");
    }

    /// <summary>Runs an action through the full path: decide, record, execute, verify, record.</summary>
    public async Task<Outcome> Run(ActionRequest r, string summary, Func<CancellationToken, Task<Outcome>> execute, string? approval = null, CancellationToken cancel = default)
    {
        var id = Ids.New("act");
        var d = Evaluate(r, approval);
        Log(id, d.Verdict switch { Verdict.Allow => "allowed", Verdict.Ask => "asked", _ => "denied" }, r.Capability, r.Origin, r.Trigger, r.Objective, new { args = r.Args, summary, d.Reason, approval });
        if (d.Verdict == Verdict.Deny) return new(false, d.Reason, Denied: true);
        if (d.Verdict == Verdict.Ask) { var a = Request(r, summary, d.Reason); return new(false, d.Reason, Approval: a.Id); }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancel, Stop);
        Outcome o;
        try { o = await execute(both.Token); }
        catch (OperationCanceledException) { o = new(false, _halted ? "Зупинено вами." : "Скасовано."); }
        catch (Exception e) { o = new(false, e.Message); }
        Log(id, o.Ok ? o.Verified ? "verified" : "done-unverified" : "failed", r.Capability, r.Origin, r.Trigger, r.Objective, new { o.Message, o.Evidence });
        events.Publish("action.finished", new { id, r.Capability, summary, o.Ok, o.Verified, o.Message }, r.Origin, "guardian");
        return o;
    }

    void Log(string action, string phase, string capability, Origin origin, string trigger, string objective, object detail) => db.Tx(() =>
    {
        var at = clock.Now; var body = Json.Write(detail);
        var prev = db.Scalar("SELECT hash FROM ledger ORDER BY seq DESC LIMIT 1") as string ?? "genesis";
        var hash = Chain(prev, action, at.ToUnixTimeMilliseconds(), phase, capability, origin.ToString().ToLowerInvariant(), trigger, objective, body);
        db.Exec("INSERT INTO ledger(action,at,phase,capability,origin,trigger,objective,detail,prev,hash) VALUES($action,$at,$phase,$capability,$origin,$trigger,$objective,$body,$prev,$hash)", new { action, at, phase, capability, origin, trigger, objective, body, prev, hash });
    });

    static string Chain(string prev, params object[] parts) => Ids.Hash(prev + "\n" + string.Join("\n", parts.Select(p => Ids.Hash(p.ToString()!))));

    public List<LedgerEntry> History(int limit = 60) => db.Query("SELECT * FROM ledger ORDER BY seq DESC LIMIT $limit", new { limit },
        r => new LedgerEntry(r.Int("seq"), r.Str("action"), r.Time("at"), r.Str("phase"), r.Str("capability"), r.Enum<Origin>("origin"), r.Str("trigger"), r.Str("objective"), Json.Read<JsonElement>(r.Str("detail")), r.Str("hash")));

    /// <summary>Recomputes the hash chain. Returns the first broken entry, or null when the history is intact.</summary>
    public long? VerifyLedger()
    {
        var prev = "genesis";
        foreach (var (seq, p, hash, calc) in db.Query("SELECT * FROM ledger ORDER BY seq", null, r => (r.Int("seq"), r.Str("prev"), r.Str("hash"),
            Chain(r.Str("prev"), r.Str("action"), r.Int("at"), r.Str("phase"), r.Str("capability"), r.Str("origin"), r.Str("trigger"), r.Str("objective"), r.Str("detail")))))
        {
            if (p != prev || hash != calc) return seq;
            prev = hash;
        }
        return null;
    }
}

public sealed record Outcome(bool Ok, string Message, bool Verified = false, object? Evidence = null, string? Approval = null, bool Denied = false);
