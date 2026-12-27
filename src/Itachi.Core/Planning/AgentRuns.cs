using Itachi.Core.Store;

namespace Itachi.Core.Planning;

/// <summary>An agent's goal that outlives the moment: what it is trying to do, where it stopped (next step) and what last went wrong. Survives a restart, so "continue" resumes instead of starting over.</summary>
public sealed record AgentRun(string Id, string Goal, string Kind, string Payload, string Status, string? NextStep, string? LastError, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>Emitted by agent runs for a file operation batch: the exact operations shown in the preview, so execution does exactly what was shown — and undo can reverse exactly that.</summary>
public sealed record FilePlan(string Id, string Body, string Status, DateTimeOffset Created, DateTimeOffset Updated);

/// <summary>Persistent agent goals (browser, workflow, files, overnight). One row each; the payload is the caller's own JSON (plan, remaining steps, …).</summary>
public sealed class AgentRuns(Db db, EventLog events, IClock clock)
{
    static AgentRun Map(Row r) => new(r.Str("id"), r.Str("goal"), r.Str("kind"), r.Str("payload"), r.Str("status"), r.StrN("next_step"), r.StrN("last_error"), r.Time("created"), r.Time("updated"));

    public AgentRun Create(string kind, string goal, string payload, string? nextStep = null)
    {
        if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("An agent run needs a goal.");
        var now = clock.Now; var r = new AgentRun(Ids.New("run"), goal.Trim(), (kind ?? "").Trim().ToLowerInvariant(), payload ?? "", "open", nextStep?.Trim(), null, now, now);
        db.Exec("INSERT INTO agent_runs VALUES($Id,$Goal,$Kind,$Payload,$Status,$NextStep,$LastError,$Created,$Updated)", r);
        events.Publish("agent.created", new { r.Id, r.Kind, r.Goal }, Origin.System, "agents");
        return r;
    }

    public AgentRun? Get(string id) => db.Query("SELECT * FROM agent_runs WHERE id=$id", new { id }, Map).FirstOrDefault();
    public List<AgentRun> OpenList(string? kind = null) => kind == null
        ? db.Query("SELECT * FROM agent_runs WHERE status='open' ORDER BY created", null, Map)
        : db.Query("SELECT * FROM agent_runs WHERE status='open' AND kind=$kind ORDER BY created", new { kind }, Map);
    public AgentRun? LatestOpen(string? kind = null) => OpenList(kind).LastOrDefault();
    public int OpenCount() => OpenList().Count;

    /// <summary>Saves where work stopped. A null error clears the last one (progress); a null next step leaves it.</summary>
    public AgentRun Checkpoint(string id, string? nextStep, string? error = null)
    {
        if (Get(id) is not { Status: "open" }) throw new KeyNotFoundException("No open agent run like that.");
        db.Exec("UPDATE agent_runs SET next_step=COALESCE($nextStep,next_step), last_error=$error, updated=$now WHERE id=$id", new { id, nextStep = nextStep?.Trim(), error = error?.Trim(), now = clock.Now });
        return Get(id)!;
    }

    public void Close(string id, string status = "done")
    {
        if (status is not ("done" or "failed" or "cancelled")) throw new ArgumentException($"Unknown run status “{status}”.");
        db.Exec("UPDATE agent_runs SET status=$status, updated=$now WHERE id=$id AND status='open'", new { id, status, now = clock.Now });
        events.Publish("agent.closed", new { id, status }, Origin.System, "agents");
    }
}

/// <summary>File-operation previews awaiting execution (or already executed, kept so the batch can be undone).</summary>
public sealed class FilePlans(Db db, EventLog events, IClock clock)
{
    static FilePlan Map(Row r) => new(r.Str("id"), r.Str("body"), r.Str("status"), r.Time("created"), r.Time("updated"));

    /// <summary>Saves a preview. Nothing is executed until the owner (or a grant) approves this exact plan by id.</summary>
    public FilePlan Create(string body)
    {
        var now = clock.Now; var p = new FilePlan(Ids.New("fpl"), body, "planned", now, now);
        db.Exec("INSERT INTO file_plans VALUES($Id,$Body,$Status,$Created,$Updated)", p);
        events.Publish("files.plan", new { p.Id }, Origin.System, "files");
        return p;
    }

    public FilePlan? Get(string id) => db.Query("SELECT * FROM file_plans WHERE id=$id", new { id }, Map).FirstOrDefault();
    public FilePlan? Latest(string status) => db.Query("SELECT * FROM file_plans WHERE status=$status ORDER BY created DESC LIMIT 1", new { status }, Map).FirstOrDefault();

    /// <summary>Moves a plan on: planned → done/failed → undone. The body may be replaced (e.g. with the operations actually done).</summary>
    public void SetStatus(string id, string status, string? body = null)
    {
        if (status is not ("planned" or "done" or "failed" or "undone" or "cancelled")) throw new ArgumentException($"Unknown plan status “{status}”.");
        db.Exec("UPDATE file_plans SET status=$status, body=COALESCE($body,body), updated=$now WHERE id=$id", new { id, status, body, now = clock.Now });
        events.Publish("files.plan." + status, new { id }, Origin.System, "files");
    }
}
