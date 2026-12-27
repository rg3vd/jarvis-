using System.Text.RegularExpressions;
using Itachi.Core;

namespace Itachi.Service;

/// <summary>One subtask of a multi-agent plan and the agent it belongs to.</summary>
public sealed record AgentTask(string Title, string Agent, string Reason);

/// <summary>
/// Multi-agent planning: a complex task is split into subtasks, each assigned to the local model
/// (private, files, personal — stays on this PC) or a cloud model (public research only). The
/// assignment is checked in code, not just asked of the model: anything that looks private is
/// forced back to local before the plan is returned. Execution stays with the caller's tools.
/// </summary>
public static class MultiAgent
{
    static readonly Regex PrivateWords = new(@"пароль|password|seed|приватн|особист|персональн|файл|документ|пошт|mail|лист|секрет|secret|бюджет|витрат|скарбничк|piggy|bank|картк", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly object Schema = new
    {
        type = "object",
        properties = new
        {
            tasks = new
            {
                type = "array", minItems = 1, maxItems = 5,
                items = new { type = "object", properties = new { title = new { type = "string" }, agent = new { type = "string" }, reason = new { type = "string" } }, required = new[] { "title", "agent", "reason" } },
            },
        },
        required = new[] { "tasks" },
    };

    public static async Task<AgentTask[]> PlanAsync(Kernel k, string task, CancellationToken c)
    {
        if (string.IsNullOrWhiteSpace(task)) throw new ArgumentException("A task is needed to plan.");
        var plan = await k.Cortex.Extract(
            "Split the task into 2-5 subtasks for two agents: 'local' (this PC's own model: private matters, the owner's files, mail, money, anything personal or offline) and 'cloud' (public web research that shares nothing private). Agent names must be exactly \"local\" or \"cloud\". Write titles and reasons in Ukrainian.",
            task, Schema, false, c);
        var list = plan.GetProperty("tasks").EnumerateArray().Select(t =>
        {
            var title = t.Str("title") ?? ""; var reason = t.Str("reason") ?? "";
            var agent = ((t.Str("agent") ?? "local").ToLowerInvariant().Contains("cloud")) ? "cloud" : "local";
            if (agent == "cloud" && PrivateWords.IsMatch(title + " " + reason)) { agent = "local"; reason = (reason + " Переназначено локальному агенту: приватний зміст лишається на цьому ПК.").Trim(); }
            return new AgentTask(title.Trim(), agent, reason.Trim());
        }).Where(t => t.Title.Length > 0).ToArray();
        return list.Length > 0 ? list : [new(task.Trim(), "local", "План не вдалося розбити — задача лишається за локальним агентом.")];
    }
}
