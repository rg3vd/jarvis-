using Itachi.Core.Store;

namespace Itachi.Core.Planning;

/// <summary>A long personal goal (a Life Mission): a thing to reach, optionally with a price and a date. Tasks for it live in <see cref="Work"/>; money for it lives here.</summary>
public sealed record Mission(string Id, string Title, double? Goal, string Currency, DateTimeOffset? Target, string Status, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>One movement of a piggy bank: a deposit, a bonus, a correction or money spent.</summary>
public sealed record PiggyEntry(string Id, string Mission, double Amount, string Kind, string? Note, DateTimeOffset At, DateTimeOffset Created);

/// <summary>An unfinished intention and where it was left: what is done is over, what remains is <see cref="NextStep"/>, and <see cref="LastError"/> says what went wrong. Survives a restart, so work resumes at the next step instead of from the beginning.</summary>
public sealed record OpenIntent(string Id, string Text, string? Mission, string? NextStep, string? LastError, string Status, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>Where a piggy bank stands against its goal, in the owner's currency. Xp is one point per whole unit saved.</summary>
public sealed record PiggyProgress(double Saved, double? Remaining, double Percent, int Level, int Xp);

/// <summary>A No-Spend Challenge: for its days, money marked "spent" breaks it; clean days are the days without one.</summary>
public sealed record NoSpendChallenge(string Id, string Mission, string Title, DateTimeOffset Starts, DateTimeOffset Ends, string Status, DateTimeOffset Created, DateTimeOffset Updated);
public sealed record NoSpendProgress(NoSpendChallenge Challenge, int CleanDays, int ElapsedDays, bool Broke);
public sealed record ChecklistItem(string Key, string Label, bool Done);

/// <summary>The arithmetic of saving, kept pure so the answers can be checked without a database. Money here is a plain number in the mission's currency; no conversion is guessed.</summary>
public static class PiggyMath
{
    public static double? Remaining(double saved, double? goal) => goal is { } g ? Math.Max(0, g - saved) : null;
    public static double Percent(double saved, double? goal) => goal is { } g && g > 0 ? Math.Clamp(saved / g * 100, 0, 100) : 0;
    /// <summary>Ten levels across the goal (one per tenth saved); without a goal, one level per thousand saved.</summary>
    public static int Level(double saved, double? goal) => goal is { } g && g > 0 ? Math.Clamp((int)Math.Floor(Percent(saved, goal) / 10), 0, 10) : Math.Max(0, (int)Math.Floor(Math.Max(0, saved) / 1000));

    /// <summary>What to put aside each week to reach the goal by the target date. Null when there is no goal, no date, or the date has passed.</summary>
    public static double? WeeklyNeeded(double saved, double? goal, DateTimeOffset? target, DateTimeOffset from)
    {
        if (goal is not { } g || target is not { } t || t <= from) return null;
        var left = Math.Max(0, g - saved); if (left == 0) return 0;
        var weeks = Math.Max(1, (int)Math.Ceiling((t - from).TotalDays / 7));
        return left / weeks;
    }

    /// <summary>When the goal is reached at a steady weekly saving. Null when it is not reachable that way.</summary>
    public static DateTimeOffset? ProjectedDate(double saved, double? goal, double perWeek, DateTimeOffset from)
    {
        if (goal is not { } g) return null;
        if (saved >= g) return from;
        if (perWeek <= 0) return null;
        var weeks = (long)Math.Ceiling((g - saved) / perWeek);
        return from.AddDays(weeks * 7);
    }

    /// <summary>Consecutive days with a deposit, counting back from today (yesterday still counts, so a streak is not lost in the morning).</summary>
    public static int StreakDays(IEnumerable<DateTimeOffset> entryDates, DateTimeOffset today)
    {
        var days = entryDates.Select(d => d.Date).Distinct().OrderByDescending(d => d).ToList();
        if (days.Count == 0) return 0;
        var start = today.Date;
        if (days[0] == start.AddDays(-1)) start = days[0];
        if (days[0] != start && days[0] != today.Date) return 0;
        var streak = 0; var want = days[0];
        foreach (var d in days) { if (d != want) break; streak++; want = want.AddDays(-1); }
        return streak;
    }
}

/// <summary>Life Missions, their piggy banks and the owner's open intentions. One SQLite file with everything else; deposits are facts, corrections are new entries, so the timeline is never rewritten.</summary>
public sealed class Missions(Db db, EventLog events, IClock clock)
{
    static Mission Map(Row r) => new(r.Str("id"), r.Str("title"), r.NumN("goal"), r.Str("currency"), r.TimeN("target"), r.Str("status"), r.Time("created"), r.Time("updated"));
    static PiggyEntry MapEntry(Row r) => new(r.Str("id"), r.Str("mission"), r.Num("amount"), r.Str("kind"), r.StrN("note"), r.Time("at"), r.Time("created"));
    static OpenIntent MapIntent(Row r) => new(r.Str("id"), r.Str("text"), r.StrN("mission"), r.StrN("next_step"), r.StrN("last_error"), r.Str("status"), r.Time("created"), r.Time("updated"));

    public List<Mission> All(bool open = true) => db.Query($"SELECT * FROM missions {(open ? "WHERE status='active'" : "")} ORDER BY created", null, Map);
    public Mission? Get(string id) => db.Query("SELECT * FROM missions WHERE id=$id", new { id }, Map).FirstOrDefault();
    Mission Need(string id) => Get(id) ?? throw new KeyNotFoundException("No such mission.");

    public Mission? Find(string words)
    {
        var want = Memory.Norm(words).Split(' ').Where(w => w.Length > 2).ToHashSet();
        if (want.Count == 0) return null;
        var scored = All().Select(m => (m, s: Memory.Norm(m.Title).Split(' ').ToHashSet().Count(want.Contains))).Where(x => x.s > 0).OrderByDescending(x => x.s).ToList();
        return scored.Count == 0 || scored.Count > 1 && scored[0].s == scored[1].s ? null : scored[0].m;
    }

    public Mission Create(string title, double? goal = null, string currency = "UAH", DateTimeOffset? target = null)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A mission needs a title.");
        if (goal is { } g && g <= 0) throw new ArgumentException("The goal amount must be positive.");
        var cur = string.IsNullOrWhiteSpace(currency) ? "UAH" : currency.Trim().ToUpperInvariant();
        var now = clock.Now; var m = new Mission(Ids.New("msn"), title.Trim(), goal, cur, target, "active", now, now);
        db.Exec("INSERT INTO missions VALUES($Id,$Title,$Goal,$Currency,$Target,$Status,$Created,$Updated)", m);
        events.Publish("mission.created", new { m.Id, m.Title, m.Goal, m.Currency, m.Target }, Origin.System, "missions");
        return m;
    }

    public Mission Retarget(string id, double? goal, DateTimeOffset? target)
    {
        var m = Need(id);
        if (goal is { } g && g <= 0) throw new ArgumentException("The goal amount must be positive.");
        db.Exec("UPDATE missions SET goal=COALESCE($goal,goal), target=$target, updated=$now WHERE id=$id", new { id, goal, target, now = clock.Now });
        return Get(id)!;
    }

    public void Drop(string id) { Need(id); db.Exec("UPDATE missions SET status='dropped', updated=$now WHERE id=$id", new { id, now = clock.Now }); events.Publish("mission.dropped", new { id }, Origin.System, "missions"); }

    static readonly HashSet<string> Kinds = ["deposit", "bonus", "correction", "spent"];

    /// <summary>Records money put in (or taken out). Deposits and bonuses are positive; a correction may be negative, and the history shows it instead of hiding it.</summary>
    public PiggyEntry Deposit(string missionId, double amount, string kind = "deposit", string? note = null, DateTimeOffset? at = null)
    {
        var m = Need(missionId);
        kind = (string.IsNullOrWhiteSpace(kind) ? "deposit" : kind.Trim().ToLowerInvariant());
        if (!Kinds.Contains(kind)) throw new ArgumentException($"Unknown piggy entry kind “{kind}”. Use deposit, bonus, correction or spent.");
        if (amount == 0 || double.IsNaN(amount) || double.IsInfinity(amount)) throw new ArgumentException("The amount cannot be zero.");
        if (amount < 0 && kind is "deposit" or "bonus") throw new ArgumentException("A deposit or bonus cannot be negative; use correction or spent.");
        var now = clock.Now; var e = new PiggyEntry(Ids.New("pig"), missionId, amount, kind, note?.Trim(), at ?? now, now);
        db.Exec("INSERT INTO piggy_entries VALUES($Id,$Mission,$Amount,$Kind,$Note,$At,$Created)", e);
        events.Publish("piggy.deposit", new { e.Id, missionId, amount, kind }, Origin.System, "missions");
        if (m.Status == "active" && m.Goal is { } g && Saved(missionId) >= g)
        {
            db.Exec("UPDATE missions SET status='done', updated=$now WHERE id=$id", new { id = missionId, now });
            events.Publish("mission.funded", new { missionId, m.Title }, Origin.System, "missions");
        }
        return e;
    }

    public List<PiggyEntry> Entries(string missionId) { Need(missionId); return db.Query("SELECT * FROM piggy_entries WHERE mission=$id ORDER BY at, created", new { id = missionId }, MapEntry); }
    public double Saved(string missionId) => Convert.ToDouble(db.Scalar("SELECT COALESCE(SUM(amount),0) FROM piggy_entries WHERE mission=$id", new { id = missionId }) ?? 0);

    public PiggyProgress Progress(string missionId)
    {
        var m = Need(missionId); var saved = Saved(missionId);
        return new(saved, PiggyMath.Remaining(saved, m.Goal), PiggyMath.Percent(saved, m.Goal), PiggyMath.Level(saved, m.Goal), (int)Math.Floor(Math.Max(0, saved)));
    }

    public int Streak(string missionId) => PiggyMath.StreakDays(Entries(missionId).Where(e => e.Amount > 0).Select(e => e.At), clock.Now);

    /// <summary>The average weekly saving over the last four weeks, turned into a purchase date. Null when nothing was saved recently — a guess would be a lie.</summary>
    public DateTimeOffset? Predict(string missionId)
    {
        var m = Need(missionId); var now = clock.Now;
        var recent = Entries(missionId).Where(e => e.Amount > 0 && e.At > now.AddDays(-28) && e.At <= now).Sum(e => e.Amount);
        return PiggyMath.ProjectedDate(Saved(missionId), m.Goal, recent / 4, now);
    }

    /// <summary>The weekly amount a realistic plan needs from now until the target date.</summary>
    public double? CoachWeekly(string missionId) { var m = Need(missionId); return PiggyMath.WeeklyNeeded(Saved(missionId), m.Goal, m.Target, clock.Now); }

    /// <summary>Milestones reached, as keys a presentation can name in the owner's language.</summary>
    public string[] Achievements(string missionId)
    {
        var m = Need(missionId); var p = Progress(missionId); var got = new List<string>();
        if (Entries(missionId).Count > 0) got.Add("first-deposit");
        foreach (var t in new[] { 25, 50, 75, 100 }) if (p.Percent >= t) got.Add($"saved-{t}");
        if (Streak(missionId) >= 7) got.Add("streak-7");
        if (m.Goal is { } && p.Remaining == 0) got.Add("funded");
        return [.. got];
    }

    // ---- open intentions and checkpoints (Intent Memory + Mission Continuity)

    public OpenIntent AddIntent(string text, string? missionId = null, string? nextStep = null)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("An intention needs text.");
        if (missionId != null) Need(missionId);
        var now = clock.Now; var i = new OpenIntent(Ids.New("int"), text.Trim(), missionId, nextStep?.Trim(), null, "open", now, now);
        db.Exec("INSERT INTO intents VALUES($Id,$Text,$Mission,$NextStep,$LastError,$Status,$Created,$Updated)", i);
        events.Publish("intent.added", new { i.Id, i.Text, missionId }, Origin.System, "missions");
        return i;
    }

    public List<OpenIntent> OpenIntents() => db.Query("SELECT * FROM intents WHERE status='open' ORDER BY updated", null, MapIntent);

    /// <summary>Saves where work stopped: the next step to take and the last error, so a restart continues instead of restarting.</summary>
    public OpenIntent Checkpoint(string intentId, string? nextStep, string? error = null)
    {
        var i = db.Query("SELECT * FROM intents WHERE id=$id", new { id = intentId }, MapIntent).FirstOrDefault() ?? throw new KeyNotFoundException("No such intention.");
        if (i.Status != "open") throw new InvalidOperationException("That intention is already closed.");
        db.Exec("UPDATE intents SET next_step=COALESCE($nextStep,next_step), last_error=COALESCE($error,last_error), updated=$now WHERE id=$id", new { id = intentId, nextStep = nextStep?.Trim(), error = error?.Trim(), now = clock.Now });
        return db.Query("SELECT * FROM intents WHERE id=$id", new { id = intentId }, MapIntent)[0];
    }

    public void CloseIntent(string intentId, bool done = true)
    {
        db.Exec("UPDATE intents SET status=$status, updated=$now WHERE id=$id", new { id = intentId, status = done ? "done" : "dropped", now = clock.Now });
        events.Publish("intent.closed", new { intentId, done }, Origin.System, "missions");
    }

    // ---- No-Spend Challenge and the purchase checklist

    static NoSpendChallenge MapChallenge(Row r) => new(r.Str("id"), r.Str("mission"), r.Str("title"), r.Time("starts"), r.Time("ends"), r.Str("status"), r.Time("created"), r.Time("updated"));

    public NoSpendChallenge StartNoSpend(string missionId, int days, string title = "No-Spend Challenge")
    {
        Need(missionId);
        if (days is < 1 or > 365) throw new ArgumentException("A challenge lasts between 1 and 365 days.");
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A challenge needs a title.");
        var now = clock.Now; var c = new NoSpendChallenge(Ids.New("chl"), missionId, title.Trim(), now, now.AddDays(days), "active", now, now);
        db.Exec("INSERT INTO challenges VALUES($Id,$Mission,$Title,$Starts,$Ends,$Status,$Created,$Updated)", c);
        events.Publish("challenge.started", new { c.Id, missionId, days }, Origin.System, "missions");
        return c;
    }

    public List<NoSpendChallenge> Challenges(string? missionId = null) => missionId == null
        ? db.Query("SELECT * FROM challenges ORDER BY starts DESC", null, MapChallenge)
        : db.Query("SELECT * FROM challenges WHERE mission=$id ORDER BY starts DESC", new { id = missionId }, MapChallenge);

    /// <summary>Clean days so far. A "spent" entry inside the challenge period breaks it; entries before it starts do not count.</summary>
    public NoSpendProgress NoSpendProgressOf(string challengeId)
    {
        var c = db.Query("SELECT * FROM challenges WHERE id=$id", new { id = challengeId }, MapChallenge).FirstOrDefault() ?? throw new KeyNotFoundException("No such challenge.");
        var now = clock.Now;
        var duration = Math.Max(1, (c.Ends.Date - c.Starts.Date).Days);
        var elapsed = now < c.Starts ? 0 : Math.Clamp(((now.Date < c.Ends.Date ? now.Date : c.Ends.Date) - c.Starts.Date).Days + 1, 1, duration);
        var spentDays = Entries(c.Mission).Where(e => e.Kind == "spent" && e.At >= c.Starts && e.At <= c.Ends).Select(e => e.At.Date).ToHashSet();
        var brokeDays = 0;
        for (var d = 0; d < elapsed; d++) if (spentDays.Contains(c.Starts.Date.AddDays(d))) brokeDays++;
        return new(c, elapsed - brokeDays, elapsed, brokeDays > 0);
    }

    public void EndChallenge(string challengeId, bool done = true)
    {
        db.Exec("UPDATE challenges SET status=$status, updated=$now WHERE id=$id", new { id = challengeId, status = done ? "done" : "gave_up", now = clock.Now });
        events.Publish("challenge.closed", new { challengeId, done }, Origin.System, "missions");
    }

    /// <summary>What to verify before paying for a big purchase. Keys are stable; labels are shown to the owner.</summary>
    public static readonly (string Key, string Label)[] PurchaseItems =
    [
        ("seller", "Перевірити продавця: юридична особа, контакти, відгуки"),
        ("warranty", "Гарантія: офіційна, термін і де обслуговування"),
        ("bundle", "Комплектація збігається з коробкою виробника"),
        ("price", "Ціна і наявність підтверджені сьогодні"),
        ("payment", "Безпечна оплата: рахунок юрособи або післяплата, без передоплати на приватну картку"),
        ("tv", "Сумісність із телевізором: роз'єми, 4K/HDR"),
        ("receipt", "Зберегти чек і гарантійний талон"),
        ("delivery", "Доставка або самовиніс: місце і строк"),
    ];

    public List<ChecklistItem> Checklist(string missionId)
    {
        Need(missionId);
        var done = db.Query("SELECT item_key FROM checklist_items WHERE mission=$id AND done=1", new { id = missionId }, r => r.Str("item_key")).ToHashSet();
        return [.. PurchaseItems.Select(x => new ChecklistItem(x.Key, x.Label, done.Contains(x.Key)))];
    }

    public ChecklistItem SetChecklist(string missionId, string key, bool done)
    {
        Need(missionId);
        var item = PurchaseItems.FirstOrDefault(x => x.Key == key) is { Key: not null } x ? x : throw new ArgumentException($"Unknown checklist item “{key}”.");
        db.Exec("INSERT INTO checklist_items VALUES($mission,$key,$done,$now) ON CONFLICT(mission,item_key) DO UPDATE SET done=$done, updated=$now", new { mission = missionId, key, done, now = clock.Now });
        return new(item.Key, item.Label, done);
    }
}
