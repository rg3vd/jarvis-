using Itachi.Core;
using Itachi.Core.Store;

namespace Itachi.Service;

public sealed record PhoneAlert(string Id, string What, string? Why, string Kind, DateTimeOffset Created);

/// <summary>
/// Short lines the owner should see on their phone: a note they asked to send, or a price that crossed a line they
/// set. They ride inside the encrypted snapshot the phone already pulls; the cloud node cannot read them.
/// Everything is deleted here after two days. Nothing on the phone can start an action — that stays with asks.
/// </summary>
public sealed class Alerts(Kernel k)
{
    static PhoneAlert Map(Row r) => new(r.Str("id"), r.Str("what"), r.StrN("why"), r.Str("kind"), r.Time("created"));

    public void Notify(string kind, string what, string? why = null, Origin by = Origin.Owner)
    {
        if (string.IsNullOrWhiteSpace(what)) throw new ArgumentException("Сповіщенню потрібен текст.");
        var line = what.Trim(); var reason = string.IsNullOrWhiteSpace(why) ? null : why.Trim();
        var a = new PhoneAlert(Ids.New("alr"), line.Length > 160 ? line[..160] : line, reason is { Length: > 90 } x ? x[..90] : reason, kind, k.Clock.Now);
        k.Db.Exec("INSERT INTO phone_alerts VALUES($Id,$What,$Why,$Kind,$Created)", a);
        k.Events.Publish("phone.alerted", new { a.Id, a.Kind, a.What }, by, "alerts");
    }

    /// <summary>What the phone should show right now: fresh, at most five, oldest first for reading order.</summary>
    public List<PhoneAlert> Recent(int limit = 5) => [.. k.Db.Query("SELECT * FROM phone_alerts WHERE created>$since ORDER BY created DESC LIMIT $limit", new { since = k.Clock.Now - TimeSpan.FromHours(24), limit }, Map).Reverse<PhoneAlert>()];

    public int Prune(TimeSpan age) => k.Db.Exec("DELETE FROM phone_alerts WHERE created<$cut", new { cut = k.Clock.Now - age });
    public int Wipe() { var n = Convert.ToInt32(k.Db.Scalar("SELECT COUNT(*) FROM phone_alerts")); k.Db.Exec("DELETE FROM phone_alerts"); return n; }
}
