using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Core.Planning;
using Itachi.Core.Store;
using Itachi.Service;

namespace Itachi.Tests;

/// <summary>Voice in, automation out: the whole path from a spoken sentence to a fired routine, on a clock the test controls.</summary>
public class RoutineTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "itachi-routine-" + Guid.NewGuid().ToString("n"));
    static DateTimeOffset Local(DateTime d) => new(d, TimeZoneInfo.Local.GetUtcOffset(d));
    readonly FakeClock _clock = new(Local(new DateTime(2026, 12, 21, 19, 55, 0))); // Monday, 19:55
    readonly Kernel k;
    public RoutineTests() { Directory.CreateDirectory(_dir); k = new Kernel(_dir, _clock); }
    public void Dispose() { try { k.Dispose(); } catch (ObjectDisposedException) { } try { Directory.Delete(_dir, true); } catch (IOException) { } }

    // ---- the fast path: one sentence in, one intent out

    [Theory]
    [InlineData("кожен день о 20:00 перевір ціну PS5", "routine.save.time", "time")]
    [InlineData("щовечора о 21:30 покажи мій план на сьогодні", "routine.save.time", "time")]
    [InlineData("коли відкриваю Photoshop після 22:00 — нагадай спати", "routine.save.window", "window")]
    [InlineData("коли ціна PS5 нижче 20000 — напиши мені", "routine.save.price", "price")]
    public void Routine_sentences_are_understood(string said, string intent, string kind)
    {
        var i = Router.Read(said);
        Assert.NotNull(i); Assert.Equal(intent, i!.Name); Assert.Equal(kind, i.Name["routine.save.".Length..]);
    }

    [Fact] public void Time_and_steps_are_split_out()
    {
        var i = Router.Read("кожен день о 20:00 перевір ціну PS5")!;
        Assert.Equal("20:00", i["time"]); Assert.Contains("ціну", i["steps"]);
        var w = Router.Read("коли відкриваю Photoshop після 22:00 — нагадай спати")!;
        Assert.Equal("Photoshop", w["app"]); Assert.Equal("22:00", w["after"]);
        var p = Router.Read("коли ціна PS5 нижче 20000 — напиши мені")!;
        Assert.Equal("PS5", p["product"], ignoreCase: true); Assert.Equal("20000", p["amount"]);
    }

    [Theory]
    [InlineData("перевір ціну PS5", "shop.radar")]
    [InlineData("напиши мені: тести пройшли", "phone.notify")]
    [InlineData("нагадай спати", "remind")]
    [InlineData("відкрий notepad", "app.open")]
    [InlineData("план на сьогодні", "agenda")]
    public void Ukrainian_steps_are_commands_the_routines_may_use(string step, string intent) => Assert.Equal(intent, Router.Read(step)!.Name);

    [Fact] public void Every_day_steps_of_a_saved_routine_are_usable_unattended()
    {
        var i = Router.Read("кожен день о 20:00 перевір ціну PS5")!;
        Assert.Null(k.Workflows.CheckSteps([i["steps"]!]).Problem);
    }

    // ---- the store: what is saved is exactly what runs

    [Fact] public void A_time_routine_saves_validates_and_replaces()
    {
        k.Routines.Save("щодня о 20:00", "time", new { at = "20:00" }, ["перевір ціну PS5"]);
        Assert.Single(k.Routines.All());
        k.Routines.Save("щодня о 20:00", "time", new { at = "21:00" }, ["покажи мій план на сьогодні"]);
        var r = Assert.Single(k.Routines.All());
        Assert.Equal("21:00", r.Trigger.Str("at")); Assert.True(r.Enabled);
    }

    [Fact] public void A_step_nobody_understands_is_refused_at_saving_time()
    {
        Assert.Throws<ArgumentException>(() => k.Routines.Save("bad", "time", new { at = "20:00" }, ["з танцюй мою лапку"]));
        Assert.Throws<ArgumentException>(() => k.Routines.Save("no time", "time", new { }, ["перевір ціну PS5"]));
        Assert.Throws<ArgumentException>(() => k.Routines.Save("no line", "price", new { product = "PlayStation 5" }, []));
        Assert.Empty(k.Routines.All());
    }

    [Fact] public void Forgetting_and_toggling_change_what_will_fire()
    {
        var j = k.Routines.Save("щодня о 20:00", "time", new { at = "20:00" }, ["перевір ціну PS5"]);
        Assert.True(k.Routines.Toggle(j.Id, false, Origin.Owner)!.Enabled == false);
        Assert.Empty(k.Routines.Active());
        Assert.True(k.Routines.Forget("щодня о 20:00")); Assert.Empty(k.Routines.All());
    }

    // ---- time triggers

    [Fact] public async Task A_time_routine_fires_once_a_day_and_survives_a_restart()
    {
        k.Routines.Save("щодня о 20:00", "time", new { at = "20:00" }, ["напиши мені: щоденна перевірка цін"]);
        await k.Routines.Due(); Assert.Empty(k.Alerts.Recent(5)); // 19:55 is before 20:00
        _clock.Advance(TimeSpan.FromMinutes(10));
        await k.Routines.Due();
        var alert = Assert.Single(k.Alerts.Recent(5)); Assert.Contains("щоденна перевірка цін", alert.What);
        var r = Assert.Single(k.Routines.All()); Assert.Equal(1, r.Runs); Assert.Equal(_clock.Now.LocalDateTime.Date, r.LastRun!.Value.LocalDateTime.Date);
        _clock.Advance(TimeSpan.FromHours(1)); await k.Routines.Due(); Assert.Single(k.Alerts.Recent(5)); // same day: once
        k.Dispose();
        using var again = new Kernel(_dir, _clock);
        _clock.Advance(TimeSpan.FromDays(1)); _clock.Advance(TimeSpan.FromMinutes(10)); // Tuesday 20:05
        await again.Routines.Due();
        Assert.Equal(2, again.Routines.All().Single().Runs);
    }

    // ---- window triggers

    [Fact] public async Task A_window_routine_fires_when_the_app_is_in_front_and_respects_the_hour()
    {
        k.Routines.Save("коли відкриваю notepad", "window", new { app = "notepad", after = "22:00" }, ["напиши мені: редуктор відкритий"]);
        Presence At(string app) => new(_clock.Now, new Activity(Doing.Work, .9, "test", new Window(app, app + " document")), TimeSpan.FromMinutes(2), IdleSeconds: 0);
        await k.Routines.WindowTick(At("Notepad")); Assert.Empty(k.Alerts.Recent(5)); // 19:55 is before 22:00
        _clock.Advance(TimeSpan.FromHours(3));
        await k.Routines.WindowTick(At("Notepad"));
        Assert.Contains("редуктор відкритий", Assert.Single(k.Alerts.Recent(5)).What);
        _clock.Advance(TimeSpan.FromMinutes(5)); await k.Routines.WindowTick(At("Notepad")); // within the half-hour cooldown
        Assert.Single(k.Alerts.Recent(5));
        await k.Routines.WindowTick(At("Chrome")); Assert.Single(k.Alerts.Recent(5));
    }

    // ---- price triggers

    [Fact] public async Task A_price_routine_alerts_only_when_a_recorded_price_crosses_the_line()
    {
        k.Shops.Observe("Rozetka", "PlayStation 5", 25000);
        var j = k.Routines.Save("PS5 нижче 24000 грн", "price", new { product = "PlayStation 5", city = "Суми", below = 24000.0 }, []);
        await k.Routines.PriceTick(); Assert.Empty(k.Alerts.Recent(5)); // 25000 is above the line
        k.Shops.Observe("Rozetka", "PlayStation 5", 23499, city: "Суми");
        await k.Routines.PriceTick();
        var alert = Assert.Single(k.Alerts.Recent(5)); Assert.Contains("Rozetka", alert.What); Assert.Equal("price", alert.Kind);
        _clock.Advance(TimeSpan.FromMinutes(30)); await k.Routines.PriceTick(); // no second alert within six hours
        Assert.Single(k.Alerts.Recent(5));
        Assert.Equal(1, k.Routines.All().First(x => x.Id == j.Id).Runs);
    }

    // ---- stream mode: the shield closes over every unprompted word

    [Fact] public void Stream_mode_answers_privacy_before_anything_else()
    {
        Assert.Equal(Quiet.None, k.Attention.Mode(null).Mode);
        k.Settings.Set("stream.mode", "true", Origin.Owner);
        var (mode, why) = k.Attention.Mode(null); Assert.Equal(Quiet.Privacy, mode); Assert.Equal("stream mode", why);
        var allow = k.Attention.Allow("brief.test", Severity.Attention, null); Assert.False(allow.Speak); Assert.False(allow.Show);
    }

    // ---- screen memory: local text only, searchable, wipeable

    void Remember(string app, string title, string text, int daysAgo = 0)
    {
        var at = _clock.Now.AddDays(-daysAgo).ToUnixTimeMilliseconds();
        k.Db.Tx(() =>
        {
            var rowid = k.Db.Scalar("INSERT INTO screen_memory(at,app,title,text) VALUES($at,$app,$title,$text) RETURNING rowid", new { at, app, title, text });
            k.Db.Exec("INSERT INTO screen_memory_fts(rowid,app,title,text) VALUES($r,$app,$title,$text)", new { r = rowid, app, title, text });
        });
    }

    [Fact] public void Screen_memory_finds_whole_phrases_and_falls_back_to_one_word()
    {
        Remember("Chrome", "YouTube", "експорт у 4K синя кнопка завантажити");
        Remember("Notepad", "", "invoice 2026-12-24 total 1200");
        var hits = k.Screen.Search("синя кнопка"); Assert.Single(hits); Assert.Equal("Chrome", hits[0].App);
        Assert.Single(k.Screen.Search("синя кнопка завантажити")); // both words in one row
        Assert.Single(k.Screen.Search("синя invoice")); // with no row holding both, the first word still finds it
        Assert.Empty(k.Screen.Search("трактор комбайн")); // neither word exists anywhere
        Assert.Single(k.Screen.Search("invoice нічого немає знайди")); // falls back to the lone word that exists
    }

    [Fact] public void Screen_memory_is_pruned_and_wiped_by_the_owner()
    {
        Remember("Chrome", "yesterday page", "числа минулого тижня", daysAgo: 8);
        Remember("Code", "today page", "числа сьогоднішнього дня");
        Assert.Equal(2, k.Screen.Count);
        Assert.Equal(1, k.Screen.Prune()); Assert.Equal(1, k.Screen.Count);
        Assert.Equal(1, k.Screen.Wipe()); Assert.Equal(0, k.Screen.Count); Assert.Empty(k.Screen.Search("числа"));
    }

    [Fact] public void Phone_alerts_age_out_and_carry_a_kind()
    {
        k.Alerts.Notify("note", "повернувся з йоги", "ви попросили");
        k.Alerts.Notify("price", "PS5: Rozetka — 23499 грн");
        var all = k.Alerts.Recent(5); Assert.Equal(2, all.Count); Assert.Equal("price", all[0].Kind); // newest first
        _clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(2, k.Alerts.Prune(TimeSpan.FromDays(2))); Assert.Empty(k.Alerts.Recent(5));
    }

    // ---- the guardian: a routine step acts as the system, never as the owner

    [Fact] public async Task A_routine_step_runs_at_system_origin_and_the_ledger_says_so()
    {
        k.Routines.Save("щодня о 20:00", "time", new { at = "20:00" }, ["напиши мені: щоденна перевірка цін"]);
        _clock.Advance(TimeSpan.FromMinutes(10)); await k.Routines.Due();
        var entry = k.Guardian.History(10).FirstOrDefault(x => x.Capability == "phone.notify");
        Assert.NotNull(entry); Assert.Equal("system", entry!.Origin.ToString().ToLowerInvariant()); Assert.Equal("verified", entry.Phase);
    }

    [Fact] public void Nobody_but_the_owner_touches_routine_settings_or_the_shield()
    {
        Assert.Throws<UnauthorizedAccessException>(() => k.Settings.Set("stream.mode", "true", Origin.Model));
        Assert.Throws<UnauthorizedAccessException>(() => k.Routines.Toggle("щодня о 20:00", false, Origin.Model));
    }
}
