using Itachi.Core.Store;

namespace Itachi.Core.Planning;

/// <summary>Work queued for the night: a research topic to investigate, or a morning report to prepare. Nothing here runs by itself — the runner decides when night and permission allow.</summary>
public sealed record OvernightJob(string Id, string Title, string Kind, string Payload, string Status, string? Result, DateTimeOffset Created, DateTimeOffset Updated);

public sealed class OvernightQueue(Db db, EventLog events, IClock clock)
{
    static OvernightJob Map(Row r) => new(r.Str("id"), r.Str("title"), r.Str("kind"), r.Str("payload"), r.Str("status"), r.StrN("result"), r.Time("created"), r.Time("updated"));

    public static readonly string[] Kinds = ["research", "report", "browse"];

    public OvernightJob Enqueue(string kind, string title, string payload)
    {
        kind = (kind ?? "").Trim().ToLowerInvariant();
        if (!Kinds.Contains(kind)) throw new ArgumentException($"Unknown overnight kind “{kind}”. Use research, report or browse.");
        if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("An overnight job needs a title.");
        if (string.IsNullOrWhiteSpace(payload)) payload = title;
        var now = clock.Now; var j = new OvernightJob(Ids.New("ngt"), title.Trim(), kind, payload.Trim(), "pending", null, now, now);
        db.Exec("INSERT INTO overnight_jobs VALUES($Id,$Title,$Kind,$Payload,$Status,$Result,$Created,$Updated)", j);
        events.Publish("overnight.queued", new { j.Id, j.Kind, j.Title }, Origin.System, "overnight");
        return j;
    }

    public List<OvernightJob> Pending() => db.Query("SELECT * FROM overnight_jobs WHERE status='pending' ORDER BY created", null, Map);
    public List<OvernightJob> All(int limit = 50) => db.Query("SELECT * FROM overnight_jobs ORDER BY created DESC LIMIT $limit", new { limit }, Map);

    public void Mark(string id, string status, string? result)
    {
        if (status is not ("done" or "failed" or "cancelled" or "running")) throw new ArgumentException($"Unknown overnight status “{status}”.");
        var text = result != null && result.Length > 1500 ? result[..1500] : result;
        db.Exec("UPDATE overnight_jobs SET status=$status, result=$result, updated=$now WHERE id=$id", new { id, status, result = text, now = clock.Now });
        events.Publish("overnight." + status, new { id, result = text }, Origin.System, "overnight");
    }

    /// <summary>Jobs interrupted by a restart are queued again rather than lost: anything marked running for over two hours was clearly abandoned.</summary>
    public int RecoverStale()
    {
        var n = db.Exec("UPDATE overnight_jobs SET status='pending', updated=$now WHERE status='running' AND updated<$stale", new { now = clock.Now, stale = clock.Now.AddHours(-2) });
        if (n > 0) events.Publish("overnight.recovered", new { count = n }, Origin.System, "overnight");
        return n;
    }

    public int CancelPending()
    {
        var n = db.Exec("UPDATE overnight_jobs SET status='cancelled', updated=$now WHERE status='pending'", new { now = clock.Now });
        if (n > 0) events.Publish("overnight.cancelled", new { count = n }, Origin.System, "overnight");
        return n;
    }
}
