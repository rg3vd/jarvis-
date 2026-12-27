using Itachi.Core;
using Itachi.Core.Guardian;
using Itachi.Core.Mind;
using Itachi.Core.Planning;
using Itachi.Core.Store;

namespace Itachi.Tests;

/// <summary>A complete core on a fresh database with a clock the test controls. Friday 18 December 2026, 15:10.</summary>
public sealed class Rig : IDisposable
{
    public FakeClock Clock = new(Local(new DateTime(2026, 12, 18, 15, 10, 0)));
    public string File = Path.Combine(Path.GetTempPath(), "itachi-test-" + Guid.NewGuid().ToString("n"), "t.db");
    public Db Db = null!; public EventLog Events = null!; public Settings Settings = null!; public Memory Memory = null!; public Work Work = null!; public Missions Missions = null!; public Shops Shops = null!; public OvernightQueue Overnight = null!; public GuardianService Guardian = null!; public Attention Attention = null!; public AgentRuns Agents = null!; public FilePlans FilePlans = null!;
    static DateTimeOffset Local(DateTime d) => new(d, TimeZoneInfo.Local.GetUtcOffset(d));
    public Rig() => Open();
    public void Open()
    {
        Db = new(File); Events = new(Db, Clock); Settings = new(Db, Clock); Memory = new(Db, Events, Clock); Work = new(Db, Events, Memory, Clock); Missions = new(Db, Events, Clock); Shops = new(Db, Events, Clock); Overnight = new(Db, Events, Clock); Guardian = new(Db, Events, Settings, Clock); Attention = new(Db, Settings, Clock); Agents = new(Db, Events, Clock); FilePlans = new(Db, Events, Clock);
    }
    public void Restart() { Db.Dispose(); Open(); }
    public Plan Plan(params Core.Planning.Span[] busy) => Planner.Make(Clock.Now, Work.All(), Work.Deps(), new(Routine.From(Settings), busy));
    public DateTimeOffset At(int day, int hour, int min = 0) => Local(new DateTime(2026, 12, day, hour, min, 0));
    public void Dispose() { Db.Dispose(); try { Directory.Delete(Path.GetDirectoryName(File)!, true); } catch (IOException) { } }
}

public class MemoryTests
{
    [Fact] public void Decision_survives_restart_and_correction_wins()
    {
        using var r = new Rig(); var v = r.Memory.Entity("video", "Local AI Editor");
        r.Memory.Learn(v.Id, "upload date", "20 December", Certainty.Confirmed, 1, Origin.Owner, "owner");
        r.Restart();
        Assert.Equal("20 December", r.Memory.Current(v.Id, "Upload Date")!.Value);
        r.Memory.Correct(v.Id, "upload date", "22 December");
        r.Restart();
        Assert.Equal("22 December", r.Memory.Current(v.Id, "upload date")!.Value);
        var h = r.Memory.History(v.Id, "upload date");
        Assert.Equal(2, h.Count); Assert.Contains(h, x => x.ReplacedBy != null && x.Value == "20 December");
        Assert.Equal("22 December", Assert.Single(r.Memory.Search("local editor upload")).Fact.Value);
    }

    [Fact] public void Outside_content_cannot_override_the_owner_or_claim_confirmation()
    {
        using var r = new Rig(); var v = r.Memory.Entity("sponsor", "Acme");
        r.Memory.Learn(v.Id, "deadline", "20 December", Certainty.Confirmed, 1, Origin.Owner, "owner");
        var (_, conflict) = r.Memory.Learn(v.Id, "deadline", "19 December", Certainty.Confirmed, 1, Origin.External, "mail:1");
        Assert.NotNull(conflict); Assert.Equal(Certainty.Proposed, conflict!.Incoming.Certainty);
        Assert.Equal("20 December", r.Memory.Current(v.Id, "deadline")!.Value);
        Assert.Single(r.Events.Recent("memory.contradiction"));
    }

    [Fact] public void Forgetting_removes_every_version_and_is_owner_only()
    {
        using var r = new Rig(); var v = r.Memory.Entity("person", "Riya");
        r.Memory.Correct(v.Id, "phone", "111"); var f = r.Memory.Correct(v.Id, "phone", "222");
        Assert.Throws<UnauthorizedAccessException>(() => r.Memory.Forget(f.Id, Origin.Model));
        Assert.True(r.Memory.Forget(f.Id, Origin.Owner));
        Assert.Empty(r.Memory.History(v.Id, "phone")); Assert.Empty(r.Memory.Search("riya phone"));
    }

    [Fact] public void Graph_reaches_everything_a_deadline_touches()
    {
        using var r = new Rig(); var s = r.Memory.Entity("sponsor", "Acme"); var v = r.Memory.Entity("video", "GPU test"); var f = r.Memory.Entity("file", "script.md");
        r.Memory.Link(s.Id, "sponsors", v.Id); r.Memory.Link(v.Id, "has", f.Id);
        Assert.Equal(["GPU test", "script.md"], r.Memory.Around(s.Id).Select(x => x.Entity.Name));
        Assert.Equal(["GPU test", "Acme"], r.Memory.Around(f.Id).Select(x => x.Entity.Name));
    }

    [Fact] public void Duplicate_events_are_ignored()
    {
        using var r = new Rig();
        Assert.NotNull(r.Events.Publish("mail.received", new { id = 1 }, Origin.External, "gmail", "gmail:1"));
        Assert.Null(r.Events.Publish("mail.received", new { id = 1 }, Origin.External, "gmail", "gmail:1"));
        Assert.Single(r.Events.Recent("mail."));
    }
}

public class GuardianTests
{
    static ActionRequest Ask(string cap, Origin o, object? args = null, bool tainted = false) => new(cap, args ?? new { app = "chrome" }, o, "test", "test", tainted);

    [Fact] public void Outside_content_can_only_ever_read()
    {
        using var r = new Rig();
        foreach (var c in Capabilities.All.Values)
            Assert.Equal(c.Risk == Risk.Read ? Verdict.Allow : Verdict.Deny, r.Guardian.Evaluate(Ask(c.Id, Origin.External)).Verdict);
    }

    [Fact] public void Irreversible_actions_always_ask_even_the_owner_and_in_every_mode()
    {
        using var r = new Rig();
        foreach (var mode in Enum.GetNames<Autonomy>())
        {
            r.Settings.Set("autonomy", mode, Origin.Owner);
            foreach (var c in Capabilities.All.Values.Where(c => c.Risk == Risk.Irreversible && !c.OwnerOnly))
                foreach (var o in new[] { Origin.Owner, Origin.Model, Origin.System })
                    Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask(c.Id, o)).Verdict);
        }
        Assert.Throws<ArgumentException>(() => r.Guardian.SetGrant("mail.send", "*", "always", Origin.Owner));
    }

    [Fact] public void Nobody_but_the_owner_can_grant_approve_resume_or_change_settings()
    {
        using var r = new Rig();
        foreach (var o in new[] { Origin.System, Origin.Model, Origin.External })
        {
            Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.SetGrant("tab.close", "*", "always", o));
            Assert.Throws<UnauthorizedAccessException>(() => r.Settings.Set("autonomy", "autonomous", o));
            Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.Decide("x", true, o));
            Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.Resume(o));
            Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("settings.write", o)).Verdict);
        }
    }

    [Fact] public void Approval_is_bound_to_exact_arguments_and_works_once()
    {
        using var r = new Rig(); var send = new { to = "a@b.c", body = "Hello" };
        var a = r.Guardian.Request(Ask("mail.send", Origin.Model, send), "Send", "why");
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), a.Id).Verdict); // not yet approved
        r.Guardian.Decide(a.Id, true, Origin.Owner);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, new { to = "evil@x.y", body = "Hello" }), a.Id).Verdict);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), a.Id).Verdict);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), a.Id).Verdict);
        var b = r.Guardian.Request(Ask("mail.send", Origin.Model, send), "Send", "why"); r.Guardian.Decide(b.Id, true, Origin.Owner); r.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("mail.send", Origin.Model, send), b.Id).Verdict);
    }

    [Fact] public void Category_autonomy_levels_gate_model_actions_only()
    {
        using var r = new Rig();
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("memory.write", Origin.Model)).Verdict);
        r.Guardian.SetCategoryLevel("organize", "ask", Origin.Owner);
        Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask("memory.write", Origin.Model)).Verdict);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("memory.write", Origin.Owner)).Verdict);
        r.Guardian.SetCategoryLevel("organize", "never", Origin.Owner);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("memory.write", Origin.Model)).Verdict);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("memory.write", Origin.Owner)).Verdict);
        r.Guardian.SetCategoryLevel("organize", "auto", Origin.Owner);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("files.write", Origin.Model)).Verdict);
        r.Guardian.SetCategoryLevel("delete", "auto", Origin.Owner);
        Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask("files.delete", Origin.Model)).Verdict);
        Assert.Throws<UnauthorizedAccessException>(() => r.Guardian.SetCategoryLevel("organize", "ask", Origin.Model));
        Assert.Throws<ArgumentException>(() => r.Guardian.SetCategoryLevel("bogus", "ask", Origin.Owner));
    }

    [Fact] public void Standing_permission_is_scoped_and_does_not_cover_tainted_plans()
    {
        using var r = new Rig(); r.Guardian.SetGrant("tab.close", "netflix.com", "always", Origin.Owner);
        Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("tab.close", Origin.System, new { host = "netflix.com" })).Verdict);
        Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask("tab.close", Origin.System, new { host = "docs.google.com" })).Verdict);
        Assert.Equal(Verdict.Ask, r.Guardian.Evaluate(Ask("tab.close", Origin.Model, new { host = "netflix.com" }, tainted: true)).Verdict);
        r.Guardian.SetGrant("tab.close", "*", "never", Origin.Owner);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("tab.close", Origin.Owner, new { host = "netflix.com" })).Verdict);
    }

    [Fact] public async Task Emergency_stop_cancels_running_work_and_blocks_new_work()
    {
        using var r = new Rig();
        var run = r.Guardian.Run(Ask("app.launch", Origin.Owner), "long", async c => { await Task.Delay(10_000, c); return new(true, "no"); });
        var t = System.Diagnostics.Stopwatch.StartNew(); r.Guardian.EmergencyStop("test"); var o = await run;
        Assert.False(o.Ok); Assert.True(t.ElapsedMilliseconds < 500); Assert.Equal("Stopped by you.", o.Message);
        Assert.Equal(Verdict.Deny, r.Guardian.Evaluate(Ask("app.launch", Origin.Owner)).Verdict);
        r.Guardian.Resume(Origin.Owner); Assert.Equal(Verdict.Allow, r.Guardian.Evaluate(Ask("app.launch", Origin.Owner)).Verdict);
    }

    [Fact] public async Task Ledger_is_append_only_and_tamper_evident()
    {
        using var r = new Rig();
        await r.Guardian.Run(Ask("app.launch", Origin.Owner), "open", _ => Task.FromResult(new Outcome(true, "opened", true)));
        Assert.Null(r.Guardian.VerifyLedger()); Assert.Equal(["verified", "allowed"], r.Guardian.History().Select(h => h.Phase));
        Assert.ThrowsAny<Exception>(() => r.Db.Exec("UPDATE ledger SET phase='x'")); Assert.ThrowsAny<Exception>(() => r.Db.Exec("DELETE FROM ledger"));
        r.Db.Exec("DROP TRIGGER ledger_no_update"); r.Db.Exec("UPDATE ledger SET objective='forged' WHERE seq=1");
        Assert.Equal(1, r.Guardian.VerifyLedger());
    }
}

public class PlanningTests
{
    [Fact] public void Dependencies_order_work_and_cycles_are_refused()
    {
        using var r = new Rig(); var (_, t) = r.Work.StartVideo("GPU test", r.At(24, 18), sponsored: true);
        var p = r.Plan(); var f = t.ToDictionary(x => x.Stage, x => p.For(x.Id)!.Finish);
        Assert.True(f["script"] < f["recording"] && f["recording"] < f["editing"] && f["editing"] < f["approval"] && f["approval"] < f["scheduled"]);
        Assert.DoesNotContain(p.Outlooks, o => o.Late);
        Assert.Throws<InvalidOperationException>(() => r.Work.Need(t[0].Id, t[^1].Id));
    }

    [Fact] public void Work_is_only_planned_inside_free_working_time()
    {
        using var r = new Rig(); r.Work.StartVideo("GPU test", null); var busy = new Core.Planning.Span(r.At(18, 16), r.At(18, 18));
        var blocks = r.Plan(busy).Blocks; Assert.NotEmpty(blocks);
        foreach (var b in blocks)
        {
            Assert.InRange(b.Start.LocalDateTime.TimeOfDay, TimeSpan.FromHours(15), TimeSpan.FromHours(21)); Assert.InRange(b.End.LocalDateTime.TimeOfDay, TimeSpan.FromHours(15), TimeSpan.FromHours(21.001));
            Assert.False(b.Start < busy.End && b.End > busy.Start);
        }
    }

    [Fact] public void Impossible_deadline_is_reported_with_every_required_answer()
    {
        using var r = new Rig(); r.Work.StartVideo("Rushed", r.At(19, 17), sponsored: true); r.Work.Add("Clean desk", minutes: 120, weight: 1, due: r.At(18, 19));
        var i = new Predictor(r.Memory).Look(r.Plan(), [], [], new()).First(x => x.Key.StartsWith("late"));
        Assert.Equal(Severity.Urgent, i.Severity); Assert.Contains("Rushed", i.What); Assert.NotEmpty(i.Why); Assert.NotNull(i.Critical); Assert.NotEmpty(i.Affected); Assert.NotEmpty(i.Recommend); Assert.NotNull(i.ICan); Assert.NotNull(i.YouMust);
    }

    [Fact] public void Delay_simulation_changes_nothing_and_names_what_slips()
    {
        using var r = new Rig(); r.Work.StartVideo("GPU test", r.At(21, 18)); var before = r.Plan(); Assert.DoesNotContain(before.Outlooks, o => o.Late);
        var after = Planner.Make(r.Clock.Now.AddDays(3), r.Work.All(), r.Work.Deps(), new(Routine.From(r.Settings), []));
        Assert.Contains(Planner.Compare(before, after), d => d.BecomesLate); Assert.Equal(before.Blocks.Count, r.Plan().Blocks.Count);
    }

    [Fact] public void Estimates_learn_from_measured_time()
    {
        using var r = new Rig(); Assert.Equal(180, r.Work.Expected("editing"));
        for (int i = 0; i < 6; i++) { var t = r.Work.Add("Edit " + i, "editing"); r.Work.Set(t.Id, Status.Doing); r.Clock.Advance(TimeSpan.FromMinutes(300)); r.Work.Set(t.Id, Status.Done); }
        Assert.InRange(r.Work.Expected("editing"), 260, 300);
    }

    [Fact] public void Payment_is_never_received_without_evidence()
    {
        using var r = new Rig(); var d = r.Work.SaveDeal("Acme", "active", ["1 video"], r.At(25, 18), 40000, "INR", Certainty.Confirmed, "owner"); var p = r.Work.Expect(d.Id, 40000, "INR", r.At(10, 12));
        Assert.ThrowsAny<Exception>(() => r.Work.Received(p.Id, " "));
        Assert.Contains(new Predictor(r.Memory).Look(r.Plan(), r.Work.Deals(), r.Work.Payments(), new()), x => x.What.Contains("₹40,000") && x.What.Contains("hasn’t paid"));
        r.Work.Received(p.Id, "bank mail 12 Dec"); Assert.Empty(r.Work.Payments());
    }

    [Fact] public void Planner_is_fast_enough_to_run_on_every_change()
    {
        using var r = new Rig(); for (int i = 0; i < 20; i++) r.Work.StartVideo("Video " + i, r.At(28, 18).AddDays(i * 3), i % 3 == 0);
        r.Plan(); var t = System.Diagnostics.Stopwatch.StartNew(); r.Plan(); Assert.True(t.ElapsedMilliseconds < 250, $"{t.ElapsedMilliseconds} ms");
    }
}

public class DisciplineTests
{
    static Presence On(Rig r, string title, string app = "chrome", bool recording = false, int minutes = 5) =>
        new(r.Clock.Now, ActivityReader.Read(new(app, title), ActivityReader.Keywords(r.Memory.Entities("video").Select(e => e.Name))), TimeSpan.FromMinutes(minutes), recording);
    static (DisciplineKeeper, Rig) Make(string mode)
    {
        var r = new Rig(); r.Settings.Set("discipline", mode, Origin.Owner); r.Settings.Set("discipline.apps", "youtube, crunchyroll", Origin.Owner); r.Work.StartVideo("GPU benchmark", r.At(19, 21), from: "recording");
        return (new(r.Settings, r.Attention, r.Clock), r);
    }
    const string Anime = "One Piece Episode 1120 English Sub - YouTube - Google Chrome";

    [Fact] public void Reminds_then_enforces_only_after_notice()
    {
        var (d, r) = Make("enforced"); using var _ = r;
        Assert.Equal(Push.Remind, d.Consider(On(r, Anime), r.Plan())!.Push);
        Assert.Null(d.Consider(On(r, Anime), r.Plan()));
        r.Clock.Advance(TimeSpan.FromMinutes(3)); var i = d.Consider(On(r, Anime), r.Plan())!;
        Assert.Equal(Push.Enforce, i.Push); Assert.Contains("media.pause", i.Steps);
        r.Clock.Advance(TimeSpan.FromMinutes(5)); Assert.Null(d.Consider(On(r, Anime), r.Plan()));
    }

    [Theory]
    [InlineData("How to build AI agents with Claude - full tutorial - YouTube - Google Chrome")]
    [InlineData("RTX 5060 Ti review vs 4070 - YouTube - Google Chrome")]
    [InlineData("AI anime generator workflow tutorial - YouTube - Google Chrome")]
    [InlineData("GPU benchmark music video - YouTube - Google Chrome")]
    [InlineData("untitled thing - YouTube - Google Chrome")]
    [InlineData("YouTube Studio - Channel content - Google Chrome")]
    public void Never_interrupts_research_or_doubt(string title)
    {
        var (d, r) = Make("enforced"); using var _ = r;
        for (int i = 0; i < 6; i++) { Assert.Null(d.Consider(On(r, title), r.Plan())); r.Clock.Advance(TimeSpan.FromMinutes(5)); }
    }

    [Fact] public void Disabled_gentle_break_recording_personal_time_and_no_work_all_hold_back()
    {
        var (d, r) = Make("disabled"); using (r) Assert.Null(d.Consider(On(r, Anime), r.Plan()));
        (d, r) = Make("gentle"); using (r) { Assert.Equal(Push.Remind, d.Consider(On(r, Anime), r.Plan())!.Push); r.Clock.Advance(TimeSpan.FromMinutes(40)); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
        (d, r) = Make("enforced"); using (r) { d.Break(TimeSpan.FromMinutes(20)); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
        (d, r) = Make("enforced"); using (r) Assert.Null(d.Consider(On(r, Anime, recording: true), r.Plan()));
        (d, r) = Make("enforced"); using (r) { r.Clock.Now = r.At(18, 14); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
        (d, r) = Make("enforced"); using (r) { foreach (var t in r.Work.All()) r.Work.Set(t.Id, Status.Done); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
    }

    [Fact] public void Two_dismissals_end_it_for_the_day()
    {
        var (d, r) = Make("enforced"); using var _ = r;
        d.Consider(On(r, Anime), r.Plan()); d.Dismiss(); r.Clock.Advance(TimeSpan.FromMinutes(31)); Assert.NotNull(d.Consider(On(r, Anime), r.Plan())); d.Dismiss();
        for (int i = 0; i < 5; i++) { r.Clock.Advance(TimeSpan.FromMinutes(45)); Assert.Null(d.Consider(On(r, Anime), r.Plan())); }
    }

    [Fact] public void Attention_respects_recording_personal_time_and_repeats()
    {
        using var r = new Rig();
        Assert.False(r.Attention.Allow("a", Severity.Urgent, On(r, Anime, recording: true)).Show);
        Assert.True(r.Attention.Allow("a", Severity.Attention, null).Speak); r.Attention.Said("a"); Assert.False(r.Attention.Allow("a", Severity.Attention, null).Speak);
        r.Clock.Now = r.At(19, 14); Assert.False(r.Attention.Allow("b", Severity.Attention, null).Speak); Assert.True(r.Attention.Allow("b", Severity.Urgent, null).Speak);
        r.Settings.Set("quiet.mode", "donotdisturb", Origin.Owner); Assert.False(r.Attention.Allow("c", Severity.Urgent, null).Show);
    }
}

public class LanguageTests
{
    [Theory]
    [InlineData("What should I do today?", "agenda", "en")] [InlineData("Itachi, aaj mujhe kya karna hai", "agenda", "hinglish")] [InlineData("आज मुझे क्या करना है", "agenda", "hi")]
    [InlineData("open chrome", "app.open", "en")] [InlineData("chrome kholo", "app.open", "hinglish")] [InlineData("क्रोम खोलो", "app.open", "hi")]
    [InlineData("what is blocking me", "blocking", "en")] [InlineData("stop", "stop", "en")] [InlineData("रुको", "stop", "hi")] [InlineData("itachi ruk jao", "stop", "hinglish")]
    [InlineData("recording is done", "task.done", "en")] [InlineData("script ho gaya", "task.done", "hinglish")] [InlineData("new video: I built an AI editor", "video.new", "en")]
    [InlineData("what happens if I delay the GPU video", "delay", "en")] [InlineData("tell me about Mahatma Gandhi", "knowledge", "en")] [InlineData("Mahatma Gandhi kaun the", "knowledge", "en")]
    [InlineData("महात्मा गांधी कौन थे", "knowledge", "hi")] [InlineData("remind me to call Riya tomorrow at 5 pm", "remind", "en")] [InlineData("quiet mode", "quiet.on", "en")] [InlineData("go to youtube.com", "url.open", "en")]
    [InlineData("where is the subscribe button", "show.where", "en")] [InlineData("which sponsor needs a response", "replies", "en")] [InlineData("ten minutes", "break", "en")] [InlineData("how much work is left", "remaining", "en")]
    [InlineData("prepare my editing workspace", "workspace", "en")] [InlineData("find the recording I made yesterday", "find.recording", "en")] [InlineData("which tasks can you handle yourself", "delegate", "en")]
    [InlineData("what time is it", "time", "en")] [InlineData("can I accept this collaboration", "capacity", "en")]
    public void Understands(string said, string intent, string lang) { var i = Router.Read(said); Assert.Equal(intent, i?.Name); if (said != "Mahatma Gandhi kaun the") Assert.Equal(lang, i!.Lang); }

    [Theory]
    [InlineData("close everything", "all")] [InlineData("Jarvis, close all the windows", "all")] [InlineData("clear the screen", "all")] [InlineData("sab band karo", "all")] [InlineData("सब बंद करो", "all")]
    [InlineData("close this window", "last")] [InlineData("hide the system window", "shut")] [InlineData("show the system status", "open")] [InlineData("show prototype controls", "open")]
    public void Controls_its_own_windows_by_voice(string said, string slot) { var i = Router.Read(said); Assert.Equal("panels", i?.Name); Assert.NotNull(i![slot]); }
    [Theory] [InlineData("close chrome")] [InlineData("show my sponsors")] [InlineData("what should I do today")] public void Other_requests_are_not_window_commands(string said) => Assert.NotEqual("panels", Router.Read(said)?.Name);

    [Theory] [InlineData("open chrome and then write an email to the sponsor")] [InlineData("I was thinking about maybe doing something with agents")] [InlineData("compare these two strategies for growing the channel")] [InlineData("open chrome and spotify")]
    public void Leaves_complex_requests_to_the_deep_path(string said) => Assert.Null(Router.Read(said));

    [Theory]
    [InlineData("call Riya tomorrow at 5 pm", 19, 17, "call Riya")] [InlineData("recording khatam karni hai kal tak", 19, 21, "recording khatam karni hai")] [InlineData("send invoice by monday", 21, 21, "send invoice")]
    [InlineData("edit in 3 days", 21, 21, "edit")] [InlineData("upload 24 december 6 pm", 24, 18, "upload")] [InlineData("शुक्रवार तक वीडियो", 25, 21, "वीडियो")] [InlineData("recording 5 baje", 18, 17, "recording")]
    public void Reads_dates(string said, int day, int hour, string rest)
    {
        using var r = new Rig(); var (at, left, _) = When.Parse(said, r.Clock.Now);
        Assert.Equal(r.At(day, hour), at); Assert.Equal(rest, left);
    }

    [Fact] public void Routing_takes_under_a_millisecond()
    {
        // Other tests run at the same time and the first calls pay for compiling, so the quickest of several batches is what routing itself costs.
        var best = double.MaxValue; for (int b = 0; b < 10; b++) { var t = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 100; i++) Router.Read("tell me about the history of computing"); best = Math.Min(best, t.Elapsed.TotalMilliseconds / 100); }
        Assert.True(best < 1, $"{best} ms");
    }
}

public class SceneTests
{
    [Fact] public void Untrusted_scenes_are_trimmed_or_refused()
    {
        var media = Directory.CreateTempSubdirectory().FullName;
        Assert.Throws<ArgumentException>(() => new Scene("evil", [new Notice("x")]).Checked(media));
        Assert.Throws<ArgumentException>(() => new Scene("knowledge", [new Portrait(@"C:\Windows\win.ini", "x", null, "y")]).Checked(media));
        Assert.Throws<ArgumentException>(() => new Scene("knowledge", [new Portrait(media + @"\..\secret.png", "x", null, "y")]).Checked(media));
        Assert.Throws<ArgumentException>(() => new Scene("knowledge", [new Chart("c", [new("a", double.NaN), new("b", 1)])]).Checked(media));
        var s = new Scene("notice", [new Notice(new string('a', 5000), "<script>")], Seconds: 99999).Checked(media);
        var n = Assert.IsType<Notice>(s.Parts[0]); Assert.Equal(900, n.Text.Length); Assert.Equal("normal", n.Tone); Assert.Equal(600, s.Seconds);
        Assert.IsType<Notice>(Json.Read<Scene>(Json.Write(s)).Parts[0]);
    }

    [Fact] public void Briefing_says_only_what_is_true()
    {
        using var r = new Rig(); var b = new Briefer(r.Settings, r.Db, r.Clock);
        Assert.Contains("Nothing is on my list yet", b.Start(r.Plan(), [], null, null).Spoken);
        r.Work.StartVideo("Rushed", r.At(19, 17), sponsored: true); var p = r.Plan(); var issues = new Predictor(r.Memory).Look(p, [], [], new());
        var s = b.Start(p, issues, null, null); Assert.StartsWith("Good afternoon, sir.", s.Spoken); Assert.Contains("Rushed", s.Spoken); Assert.True(s.Serious); s.Scene.Checked(Path.GetTempPath());
    }
}

public class MissionPiggyTests
{
    [Fact] public void Saving_progress_survives_restart_and_funds_the_goal()
    {
        using var r = new Rig(); var m = r.Missions.Create("PlayStation 5", 30000, "UAH", r.Clock.Now.AddDays(70));
        r.Missions.Deposit(m.Id, 5000); r.Missions.Deposit(m.Id, 2000, "bonus", "подарунок");
        var p = r.Missions.Progress(m.Id); Assert.Equal(7000, p.Saved); Assert.Equal(23000, p.Remaining); Assert.Equal(23.333, p.Percent, 3); Assert.Equal(2, p.Level); Assert.Equal(7000, p.Xp);
        Assert.Throws<ArgumentException>(() => r.Missions.Deposit(m.Id, -5));
        r.Restart();
        Assert.Equal(7000, r.Missions.Progress(m.Id).Saved);
        r.Missions.Deposit(m.Id, 23000);
        Assert.Equal("done", r.Missions.Get(m.Id)!.Status);
        Assert.Contains("saved-100", r.Missions.Achievements(m.Id)); Assert.Contains("funded", r.Missions.Achievements(m.Id));
        Assert.Equal(3, r.Missions.Entries(m.Id).Count);
    }

    [Fact] public void What_if_coach_and_streak_are_plain_arithmetic()
    {
        var from = new DateTimeOffset(2026, 12, 18, 15, 10, 0, TimeSpan.Zero);
        Assert.Equal(from.AddDays(28), PiggyMath.ProjectedDate(10000, 30000, 5000, from));
        Assert.Equal(5000, PiggyMath.WeeklyNeeded(10000, 30000, from.AddDays(28), from));
        Assert.Null(PiggyMath.ProjectedDate(10000, 30000, 0, from));
        Assert.Equal(3, PiggyMath.StreakDays([from, from.AddDays(-1), from.AddDays(-2), from.AddDays(-5)], from));
        Assert.Equal(1, PiggyMath.StreakDays([from, from.AddDays(-2)], from));
        Assert.Equal(0, PiggyMath.StreakDays([from.AddDays(-3)], from));
    }

    [Fact] public void Open_intent_resumes_after_restart_with_next_step_and_error()
    {
        using var r = new Rig(); var m = r.Missions.Create("PlayStation 5", 30000);
        r.Missions.Deposit(m.Id, 4000, at: r.At(18, 12)); r.Missions.Deposit(m.Id, 4000, at: r.At(17, 12)); r.Missions.Deposit(m.Id, 4000, at: r.At(16, 12));
        Assert.Equal(3, r.Missions.Streak(m.Id)); Assert.Equal(12000, r.Missions.Saved(m.Id));
        var i = r.Missions.AddIntent("Купити PS5: вибрати магазин у Сумах", m.Id, "Порівняти ціни");
        r.Missions.Checkpoint(i.Id, "Перевірити гарантію", "ціна в одного магазину не підтвердилась");
        r.Restart();
        var open = Assert.Single(r.Missions.OpenIntents());
        Assert.Equal("Перевірити гарантію", open.NextStep); Assert.Equal("ціна в одного магазину не підтвердилась", open.LastError); Assert.Equal(m.Id, open.Mission);
        r.Missions.CloseIntent(i.Id); Assert.Empty(r.Missions.OpenIntents());
    }

    [Fact] public void NoSpend_challenge_counts_clean_days_and_spending_breaks_it()
    {
        using var r = new Rig(); var m = r.Missions.Create("PlayStation 5", 30000);
        r.Missions.Deposit(m.Id, -200, "spent", "стара витрата", at: r.Clock.Now.AddDays(-1)); // before the challenge: does not count
        var c = r.Missions.StartNoSpend(m.Id, 7);
        var clean = r.Missions.NoSpendProgressOf(c.Id);
        Assert.Equal(1, clean.ElapsedDays); Assert.Equal(1, clean.CleanDays); Assert.False(clean.Broke);
        r.Missions.Deposit(m.Id, -300, "spent", "гра");
        var broke = r.Missions.NoSpendProgressOf(c.Id);
        Assert.True(broke.Broke); Assert.Equal(0, broke.CleanDays);
        r.Missions.EndChallenge(c.Id, false); Assert.Equal("gave_up", r.Missions.Challenges(m.Id)[0].Status);
    }

    [Fact] public void Purchase_checklist_defaults_open_and_ticks_persist()
    {
        using var r = new Rig(); var m = r.Missions.Create("PlayStation 5", 30000);
        var items = r.Missions.Checklist(m.Id);
        Assert.Equal(8, items.Count); Assert.All(items, x => Assert.False(x.Done));
        r.Missions.SetChecklist(m.Id, "warranty", true);
        r.Restart();
        var after = r.Missions.Checklist(m.Id);
        Assert.Single(after, x => x.Done && x.Key == "warranty");
        Assert.Throws<ArgumentException>(() => r.Missions.SetChecklist(m.Id, "bogus", true));
    }

    [Fact] public void Morning_briefing_mentions_the_piggy_bank()
    {
        using var r = new Rig(); var m = r.Missions.Create("PlayStation 5", 30000);
        r.Missions.Deposit(m.Id, 6000); r.Missions.Deposit(m.Id, 4000);
        var b = new Briefer(r.Settings, r.Db, r.Clock, r.Missions);
        var brief = b.Start(r.Plan(), [], null, null);
        Assert.Contains("Скарбничка «PlayStation 5»", brief.Spoken); Assert.Contains("10000", brief.Spoken); Assert.Contains("33%", brief.Spoken);
    }
}

public class ShopRadarTests
{
    [Fact] public void Latest_best_history_and_deals_follow_observations()
    {
        using var r = new Rig();
        r.Shops.Observe("Rozetka", "PlayStation 5", 24999, city: "Суми", observedAt: r.At(11, 10));
        r.Shops.Observe("MOYO", "PlayStation 5", 25999, city: "Суми", observedAt: r.At(11, 11));
        r.Shops.Observe("Rozetka", "PlayStation 5", 22999, city: "Суми", observedAt: r.At(18, 10));
        Assert.Equal(2, r.Shops.LatestOffers("PlayStation 5", "Суми").Count);
        var best = r.Shops.BestNow("PlayStation 5", "Суми"); Assert.Equal("Rozetka", best!.Store); Assert.Equal(22999, best.Price);
        Assert.Null(r.Shops.BestNow("PlayStation 5", "Київ"));
        var history = r.Shops.PriceHistory("PlayStation 5", "Rozetka");
        Assert.Equal([24999.0, 22999.0], history.Select(x => x.Price).ToArray());
        var stats = r.Shops.Stats("PlayStation 5", "Rozetka"); Assert.Equal(2, stats!.Observations); Assert.Equal(-8.0, stats.ChangePercent, 1);
        var deal = Assert.Single(r.Shops.FindDeals("PlayStation 5", "Суми")); Assert.Equal("Rozetka", deal.Offer.Store); Assert.Equal(8.0, deal.DropPercent, 1);
        Assert.Equal("good_time", r.Shops.BestMoment("PlayStation 5", "Суми").Verdict);
        r.Restart(); Assert.Equal(22999, r.Shops.BestNow("PlayStation 5", "Суми")!.Price);
    }

    [Fact] public void Best_moment_is_honest_with_little_data_and_bundles_compare()
    {
        using var r = new Rig();
        r.Shops.Observe("Rozetka", "PlayStation 5", 24999);
        Assert.Equal("insufficient_data", r.Shops.BestMoment("PlayStation 5").Verdict);
        Assert.Equal("no_data", r.Shops.BestMoment("Xbox Series X").Verdict);
        var m = r.Missions.Create("PlayStation 5", 30000);
        r.Shops.AddBundle("Slim Disc", 24000, ["PlayStation 5", "DualSense"], m.Id, store: "Rozetka");
        r.Shops.AddBundle("Slim Disc + гра", 26500, ["PlayStation 5", "DualSense", "гра FC 26"], m.Id);
        var comps = r.Shops.CompareBundles(m.Id);
        Assert.Equal(2, comps.Count); Assert.Empty(comps[0].ExtrasVsCheapest); Assert.Equal(0, comps[0].ExtraCostVsCheapest);
        Assert.Equal(["гра FC 26"], comps[1].ExtrasVsCheapest); Assert.Equal(2500, comps[1].ExtraCostVsCheapest);
        Assert.Equal("Slim Disc", r.Shops.BestBundleForBudget(m.Id, 25000)!.Name);
        Assert.Equal("Slim Disc + гра", r.Shops.BestBundleForBudget(m.Id, 27000)!.Name);
        Assert.Null(r.Shops.BestBundleForBudget(m.Id, 1000));
    }
}

public class DecisionTests
{
    static DecisionCase Buy(double? cost = 24000, double? budget = 30000) => new("PlayStation 5", cost, "UAH", budget, true, "PlayStation 5", false, 3, true, null);

    [Fact] public void Engine_weighs_transparently_and_caps_bad_risks()
    {
        var good = DecisionEngine.Evaluate(Buy());
        Assert.Equal(72.25, good.Score, 2); Assert.Equal("recommend", good.Verdict);
        Assert.Equal(5, good.Factors.Length);
        var bad = DecisionEngine.Evaluate(Buy(cost: 24000, budget: 20000) with { AdvancesGoal = false, ContradictsGoal = true, Risk1To5 = 5, Reversible = false, DaysToDeadline = 7 });
        Assert.True(bad.Score <= 34); Assert.Equal("avoid", bad.Verdict);
        var risky = DecisionEngine.Evaluate(Buy() with { Reversible = false, Risk1To5 = 5 });
        Assert.True(risky.Score <= 54);
        var unknownBudget = DecisionEngine.Evaluate(Buy(budget: null));
        Assert.Equal(50, unknownBudget.Factors.First(f => f.Key == "budget").Score);
    }

    [Fact] public void Simulator_ranks_the_stated_futures()
    {
        var sims = FutureSimulator.Simulate(FutureSimulator.DefaultScenarios(Buy()));
        Assert.Equal(["now", "wait", "skip"], sims.Select(s => s.Key).ToArray());
        Assert.True(sims[0].Result.Score > sims[1].Result.Score && sims[1].Result.Score > sims[2].Result.Score);
    }

    [Fact] public void Watchtower_forecasts_disk_and_repeated_failures()
    {
        var t0 = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var samples = new List<(DateTimeOffset, double)> { (t0, 50), (t0.AddDays(10), 30) };
        Assert.Equal(t0.AddDays(20), Watchtower.DiskFullAt(samples));
        Assert.Null(Watchtower.DiskFullAt([(t0, 50), (t0.AddHours(2), 40)]));
        Assert.Null(Watchtower.DiskFullAt([(t0, 50), (t0.AddDays(10), 50)]));
        var issues = Watchtower.Issues(samples, [("memory.write", 3, t0), ("app.launch", 1, t0)], t0.AddDays(10));
        Assert.Contains(issues, x => x.Key == "disk-forecast");
        Assert.Contains(issues, x => x.Key == "repeat-fail:memory.write");
        Assert.DoesNotContain(issues, x => x.Key == "repeat-fail:app.launch");
    }

    [Fact] public void Decisions_are_remembered_and_similar_ones_counted()
    {
        using var r = new Rig(); var log = new DecisionLog(r.Db, r.Events, r.Clock);
        var c = Buy(); log.Record(c, DecisionEngine.Evaluate(c));
        r.Restart(); var log2 = new DecisionLog(r.Db, r.Events, r.Clock);
        Assert.Single(log2.Recent()); Assert.Equal(1, log2.CountRecommendedSimilar("PlayStation 5"));
        Assert.Equal(0, log2.CountRecommendedSimilar("телевізор"));
    }
}

public class AgentWorkTests
{
    [Fact] public void Verify_checks_reality_not_words()
    {
        Assert.True(Verify.Check("title", "Документи", "Documents — Word"));
        Assert.True(Verify.Check("field", "iva petrenko", "Ім\u2019я: Iva Petrenko"));
        Assert.True(Verify.Check("text", "quiet office", "This is a Quiet   Office"));
        var probe = Path.Combine(Path.GetTempPath(), "itachi-verify-" + Guid.NewGuid().ToString("n") + ".txt");
        File.WriteAllText(probe, "x");
        try { Assert.True(Verify.Check("file_exists", probe, null)); } finally { File.Delete(probe); }
        Assert.False(Verify.Check("file_exists", probe, null));
        Assert.True(Verify.Check("volume_is", "50", null, 50.8)); Assert.False(Verify.Check("volume_is", "50", null, 74));
        Assert.False(Verify.Check("title", "Something else", "Documents — Word"));
        Assert.False(Verify.Check("unknown_kind", "x", "x"));
    }

    [Fact] public void Organizer_groups_files_and_never_overwrites()
    {
        using var r = new Rig();
        var dir = Path.Combine(Path.GetTempPath(), "itachi-org-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        try
        {
            var a = Path.Combine(dir, "screenshot.png"); var b = Path.Combine(dir, "scan.PNG"); var m = Path.Combine(dir, "movie.MP4"); var d = Path.Combine(dir, "договір.pdf"); var x = Path.Combine(dir, "notes.txt");
            foreach (var f in new[] { a, b, m, d, x }) File.WriteAllText(f, "x");
            var now = DateTimeOffset.Now;
            FileStub Stub(string p) => new(p, Path.GetExtension(p), now);
            var plan = Organizer.Plan(new[] { Stub(a), Stub(b), Stub(m), Stub(d), Stub(x) }, dir, "type");
            Assert.Equal(5, plan.Count);
            Assert.Equal(Path.Combine(dir, "Images", "screenshot.png"), plan[0].Dest);
            Assert.Equal(Path.Combine(dir, "Images", "scan (2).PNG"), plan[1].Dest);
            Assert.Equal(Path.Combine(dir, "Video", "movie.MP4"), plan[2].Dest);
            Assert.Equal(Path.Combine(dir, "Documents", "договір.pdf"), plan[3].Dest);
            Assert.Equal(Path.Combine(dir, "Other", "notes.txt"), plan[4].Dest);
            Assert.All(plan, o => Assert.Equal("move", o.Op));
            Directory.CreateDirectory(Path.Combine(dir, "Images")); File.WriteAllText(Path.Combine(dir, "Images", "screenshot.png"), "y");
            var plan2 = Organizer.Plan(new[] { Stub(a) }, dir, "type");
            Assert.Equal(Path.Combine(dir, "Images", "screenshot (2).png"), plan2[0].Dest);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact] public void AgentRuns_checkpoint_close_and_fileplans_lifecycle()
    {
        using var r = new Rig();
        var run = r.Agents.Create("browser", "Знайти PS5 нижче 18000", "payload", "tab rozetka");
        Assert.Equal("open", run.Status);
        r.Agents.Checkpoint(run.Id, "tab moyo", "timeout");
        var after = r.Agents.Get(run.Id)!;
        Assert.Equal("tab moyo", after.NextStep); Assert.Equal("timeout", after.LastError);
        Assert.Equal(run.Id, r.Agents.LatestOpen()!.Id);
        try { r.Agents.Close(run.Id, "running"); Assert.Fail("close to running must be refused"); } catch (ArgumentException) { }
        r.Agents.Close(run.Id, "done");
        Assert.Null(r.Agents.LatestOpen());
        try { r.Agents.Create("browser", "", ""); Assert.Fail("empty goal must be refused"); } catch (ArgumentException) { }

        var plan = r.FilePlans.Create("[{\"op\":\"move\",\"source\":\"a\",\"dest\":\"b\"}]");
        Assert.Equal("planned", plan.Status);
        r.FilePlans.SetStatus(plan.Id, "done");
        Assert.Equal("done", r.FilePlans.Get(plan.Id)!.Status);
        r.FilePlans.SetStatus(plan.Id, "undone");
        Assert.Equal("undone", r.FilePlans.Get(plan.Id)!.Status);
        try { r.FilePlans.SetStatus(plan.Id, "bogus"); Assert.Fail("unknown status refused"); } catch (ArgumentException) { }
    }

    [Theory] [InlineData("browse")] [InlineData("research")] [InlineData("report")]
    public void Overnight_accepts_all_kinds(string kind)
    {
        using var r = new Rig();
        var job = r.Overnight.Enqueue(kind, "thing", "{}");
        Assert.Equal(kind, job.Kind);
        Assert.Equal(job.Id, r.Overnight.Pending().Single().Id);
    }

    [Fact] public void Overnight_recovers_stale_running_jobs()
    {
        using var r = new Rig();
        var job = r.Overnight.Enqueue("browse", "thing", "{}");
        r.Overnight.Mark(job.Id, "running", null);
        Assert.Equal(0, r.Overnight.Pending().Count);
        Assert.Equal(0, r.Overnight.RecoverStale()); // fresh — not stale yet
        r.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(1, r.Overnight.RecoverStale());
        var back = r.Overnight.Pending().Single();
        Assert.Equal("pending", back.Status);
        Assert.Equal(job.Id, back.Id);
        Assert.NotEmpty(r.Events.Recent("overnight.recovered"));
    }
}

public class OvernightQueueTests
{
    [Fact] public void Jobs_survive_restart_and_finish_or_cancel_cleanly()
    {
        using var r = new Rig();
        var j = r.Overnight.Enqueue("research", "Ціни PS5", "ціни PS5 по магазинах");
        Assert.Single(r.Overnight.Pending());
        Assert.Throws<ArgumentException>(() => r.Overnight.Enqueue("bogus", "x", "x"));
        r.Restart();
        var pending = Assert.Single(r.Overnight.Pending()); Assert.Equal("Ціни PS5", pending.Title);
        r.Overnight.Mark(j.Id, "done", "звіт готовий");
        Assert.Empty(r.Overnight.Pending()); Assert.Equal("звіт готовий", r.Overnight.All()[0].Result);
        r.Overnight.Enqueue("report", "Ранковий звіт", "");
        Assert.Equal(1, r.Overnight.CancelPending());
        Assert.Contains(r.Overnight.All(), j => j.Status == "cancelled" && j.Kind == "report");
    }
}
