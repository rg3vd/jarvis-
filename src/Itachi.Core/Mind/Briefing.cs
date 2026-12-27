using Itachi.Core.Planning;
using Itachi.Core.Store;

namespace Itachi.Core.Mind;

public sealed record Brief(string Greeting, string Spoken, Scene Scene, bool Serious);

/// <summary>
/// Writes briefings from state. Every clause is there because a fact put it there; with nothing to say it says so.
/// Humour is rationed: never when something is urgent, at most once a day, and no line twice in a row.
/// </summary>
public sealed class Briefer(Settings settings, Db db, IClock clock, Missions? missions = null)
{
    string Sir => settings.Get("address", "сер");
    string Pick(string slot, params string[] options)
    {
        var last = db.Scalar("SELECT count FROM spoken WHERE key=$k", new { k = "line." + slot }) as long? ?? -1;
        var next = (last + 1) % options.Length;
        db.Exec("INSERT INTO spoken(key,at,count) VALUES($k,0,$next) ON CONFLICT(key) DO UPDATE SET count=$next", new { k = "line." + slot, next });
        return options[next];
    }

    public string Hello(DateTimeOffset now) => now.LocalDateTime.Hour switch { < 5 => "Ще не спите", < 12 => "Доброго ранку", < 17 => "Добрий день", _ => "Добрий вечір" };
    bool MayJoke(bool serious) => !serious && settings.Flag("humour", true) && (db.Scalar("SELECT at FROM spoken WHERE key='joke'") as long? ?? 0) < clock.Now.AddHours(-20).ToUnixTimeMilliseconds();
    string Joke(params string[] o) { db.Exec("INSERT INTO spoken(key,at,count) VALUES('joke',$now,1) ON CONFLICT(key) DO UPDATE SET at=$now", new { now = clock.Now }); return Pick("joke", o); }

    public Brief Start(Plan plan, List<Issue> issues, string? cloudNote, DateTimeOffset? lastSeen)
    {
        var now = clock.Now; var top = issues.Where(i => i.Severity != Severity.Info).ToList(); var serious = top.Any(i => i.Severity == Severity.Urgent);
        var hello = $"{Hello(now)}, {Sir}.";
        var said = new List<string> { hello };
        var today = plan.On(now.LocalDateTime.Date).GroupBy(b => b.Task).Select(g => plan.For(g.Key)!).ToList();
        if (cloudNote != null) said.Add(cloudNote);
        if (top.Count > 0) said.Add($"{(top.Count == 1 ? "Одна справа потребує" : $"{Count(top.Count)} справи потребують")} вашої уваги. {top[0].What} {top[0].Recommend}");
        if (today.Count > 0) said.Add(top.Count > 0 ? $"Після цього: {Quote(today[0].Task.Title)}{(today.Count > 1 ? $", потім {Phrase.List(today.Skip(1).Take(1).Select(t => Quote(t.Task.Title)))}" : "")}." : $"Сьогодні все спокійно: {Phrase.List(today.Take(2).Select(t => Quote(t.Task.Title)))}.");
        else if (top.Count == 0) said.Add(plan.Outlooks.Count == 0 ? "У моєму списку ще нічого немає. Скажіть, над чим ви працюєте, і я відстежуватиму." : "Сьогодні нічого термінового немає.");
        if (missions is { } ms)
        {
            var active = ms.All().FirstOrDefault(m => m.Goal != null);
            if (active != null) { var pr = ms.Progress(active.Id); var goal = active.Goal!.Value; said.Add($"Скарбничка «{active.Title}»: збережено {pr.Saved:0} з {goal:0} {active.Currency} ({pr.Percent:0}%), серія {ms.Streak(active.Id)} дн.{(ms.Predict(active.Id) is { } pd ? $" За поточним темпом — {Phrase.Day(pd, now)}." : "")}"); }
        }
        if (top.Count == 0 && today.Count > 0 && MayJoke(serious)) said.Add(Joke("Підозріло спокійний день.", "Я перевірив двічі. Справді все так добре.", "Насолоджуйтеся, поки триває."));
        return new(hello, string.Join(" ", said), Mission(plan, issues, hello), serious);
    }

    public Scene Mission(Plan plan, List<Issue> issues, string? hello = null)
    {
        var now = clock.Now; var r = Routine.From(settings); var day = now.LocalDateTime.Date;
        var parts = new List<Part> { new Headline(hello ?? $"{Hello(now)}.", now.LocalDateTime.ToString("dddd, d MMMM", System.Globalization.CultureInfo.GetCultureInfo("uk-UA"))) };
        var blocks = plan.On(day).ToList();
        var items = new List<AgendaItem>();
        foreach (var i in issues.Where(i => i.Severity != Severity.Info).Take(2)) items.Add(new(i.What, i.Critical is { } c && c > now ? "до " + (c.LocalDateTime.Date == day ? Phrase.Clock(c) : Phrase.Day(c, now)) : "зараз", i.Recommend, "warn"));
        foreach (var b in blocks.GroupBy(b => b.Task).Take(4 - items.Count)) items.Add(new(b.First().Title, Phrase.Clock(b.Min(x => x.Start)), Note(plan.For(b.Key), now)));
        if (items.Count > 0) parts.Add(new Agenda([.. items]));
        else parts.Add(new Notice(plan.Outlooks.Count == 0 ? "Проєктів ще немає. Скажіть «нове відео», щоб почати." : "Сьогодні нічого термінового.", "quiet"));
        if (blocks.Count > 0)
        {
            var from = blocks.Min(b => b.Start); var to = blocks.Max(b => b.End); var end = new DateTimeOffset(day + r.End.ToTimeSpan(), now.Offset);
            parts.Add(new Timeline(from < now ? from : now, to > end ? to : end, [.. blocks.Take(8).Select(b => new Mark(b.Start, b.End, b.Title))]));
        }
        return new("mission", [.. parts], Seconds: 24);
    }

    static string? Note(Outlook? o, DateTimeOffset now) => o == null ? null : o.Late ? "Відстаємо від графіка" : o.MustFinish is { } d && d - now < TimeSpan.FromDays(6) ? $"Потрібно {Phrase.Day(d, now)}" : $"Близько {Phrase.Length(o.Task.Estimate)}";
    static string Quote(string s) => char.ToLowerInvariant(s[0]) + s[1..];
    static string Count(int n) => n switch { 2 => "Дві", 3 => "Три", 4 => "Чотири", _ => n.ToString() };

    public string Nudge(Intervention i)
    {
        var now = clock.Now; var t = Quote(i.Task.Task.Title); var time = Phrase.Clock(now); var serious = i.Task.Task.Hard && i.Task.Late;
        var effect = i.Task.Late ? "Це вже зачіпає дедлайн." : i.Task.MustFinish is { } d ? $"Якщо відкласти, зсунеться те, що потрібно {Phrase.Day(d, now)}." : "";
        return i.Push switch
        {
            Push.Remind => MayJoke(serious) ? Joke($"Зараз {time}, {Sir}. Поважаю наполегливість, але вам ще треба {t}. {effect}", $"{time}, {Sir}. Наступна серія почекає. А план «{t}» — менш терплячий. {effect}", $"Делікатне спостереження, {Sir}: зараз {time}, і ви планували {t}. {effect}") : $"{Sir.ToUpperInvariant()[0] + Sir[1..]}, зараз {time}. Вам ще потрібно {t}. {effect}".Trim(),
            Push.Intervene => $"Зараз {time}. Я готую те, що потрібно для «{t}». Скажіть «десять хвилин», якщо потрібно ще трохи часу.",
            _ => $"Зараз {time}, тому я ставлю це на паузу і відкриваю вашу роботу, як ми домовлялися. Скажіть «скасуй», і я поверну все назад.",
        };
    }

    public Brief Evening(Plan plan, List<WorkTask> doneToday)
    {
        var now = clock.Now; var tomorrow = plan.On(now.LocalDateTime.Date.AddDays(1)).GroupBy(b => b.Task).Select(g => g.First().Title).ToList();
        var late = plan.Outlooks.Where(o => o.Late).ToList();
        var said = doneToday.Count switch
        {
            0 => "Сьогодні нічого не позначено виконаним.",
            1 => $"Ви завершили {Quote(doneToday[0].Title)}.",
            _ => $"Сьогодні ви завершили {doneToday.Count} справ, зокрема {Quote(doneToday[0].Title)}.",
        };
        if (tomorrow.Count > 0) said += $" Завтра починається з {Quote(tomorrow[0])}.";
        if (late.Count > 0) said += $" «{late[0].Task.Title}» ще потребує рішення.";
        else if (doneToday.Count > 2 && MayJoke(false)) said += " " + Joke($"Вражаюча ефективність сьогодні, {Sir}.", "Нема на що поскаржитись. Аж незвично.");
        var parts = new List<Part> { new Headline("Ось і весь день.", said) };
        if (tomorrow.Count > 0) parts.Add(new Agenda([.. tomorrow.Take(4).Select(t => new AgendaItem(t, null, null))], "Завтра"));
        return new("", said, new("mission", [.. parts], Seconds: 14), late.Count > 0);
    }
}
