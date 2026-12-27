namespace Itachi.Service;

/// <summary>
/// Overnight Mode: queued research and reports run only when the owner turned the night mode on,
/// only between 23:00 and 06:00, and never while the emergency stop is active. Jobs are research
/// and briefings — quiet work that stores its result — not actions on the owner's apps or files.
/// </summary>
public static class OvernightRunner
{
    public static bool IsNight(DateTimeOffset now) => now.LocalDateTime.Hour >= 23 || now.LocalDateTime.Hour < 6;

    public static async Task<int> RunDueAsync(Kernel k, CancellationToken c)
    {
        if (!k.Settings.Flag("overnight.enabled") || k.Guardian.Halted || !IsNight(k.Clock.Now)) return 0;
        var ran = 0;
        foreach (var job in k.Overnight.Pending().Take(3))
        {
            c.ThrowIfCancellationRequested();
            try
            {
                var result = job.Kind switch
                {
                    "research" => (await Research.Topic(k, job.Payload, "uk", c)).Text,
                    "report" => MorningReport(k),
                    _ => "Невідомий вид нічного завдання.",
                };
                k.Overnight.Mark(job.Id, "done", result); ran++;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { k.Overnight.Mark(job.Id, "failed", e.Message); ran++; }
        }
        return ran;
    }

    static string MorningReport(Kernel k)
    {
        var p = k.Plan();
        var brief = k.Briefer.Start(p, k.Issues(p), null, null);
        var overnight = k.Overnight.All(5);
        var recent = overnight.Count == 0 ? "" : " Нічні завдання: " + string.Join("; ", overnight.Take(3).Select(j => $"{j.Title} — {j.Status}"));
        return brief.Spoken + recent;
    }
}
