using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Mind;
using Itachi.Core.Store;
using Itachi.Hands;

namespace Itachi.Service;

public sealed record ScreenHit(string App, string? Title, string Text, DateTimeOffset At);

/// <summary>
/// A local, text-only memory of what was on screen. While the owner turns it on, every so often the visible words of
/// the front window are read by the Windows OCR on this PC and indexed here; no picture is ever saved, nothing is
/// sent anywhere, and private or incognito windows are skipped. It answers «де я бачив ту синю кнопку?». The whole
/// store can be wiped in one sentence, and it pauses by itself during recording, privacy and quiet modes.
/// </summary>
public sealed partial class ScreenMemory(Kernel k)
{
    DateTimeOffset _last = DateTimeOffset.MinValue; string _hash = "";

    public bool On => k.Settings.Flag("screen.memory");
    public int Count => Convert.ToInt32(k.Db.Scalar("SELECT COUNT(*) FROM screen_memory"));
    /// <summary>How many days of screen text are kept; the owner may keep between one and thirty.</summary>
    public int Keep() => (int)Math.Clamp(k.Settings.Number("screen.memory.days", 7), 1, 30);

    /// <summary>Called on a steady loop; almost always it only compares two times.</summary>
    public async Task Tick(CancellationToken c = default)
    {
        if (!On || k.Guardian.Halted) return;
        var secs = Math.Clamp(k.Settings.Number("screen.memory.seconds", 45), 15, 600);
        if (k.Clock.Now - _last < TimeSpan.FromSeconds(secs)) return;
        if (k.Attention.Mode(k.Presence).Mode is not (Quiet.None or Quiet.Break)) return;
        var f = Desk.Front(); if (f == null || Desk.Own.Contains(f.Pid)) return;
        if (Private().IsMatch(f.Title)) return; // an incognito window is a promise to the owner
        _last = k.Clock.Now;
        try
        {
            c.ThrowIfCancellationRequested();
            var words = await Ocr.Read(f.Handle);
            var text = string.Join("\n", words.GroupBy(w => w.Line).OrderBy(g => g.Key).Select(g => string.Join(' ', g.Select(w => w.Text)).Trim()).Where(x => x.Length > 0));
            if (text.Length < 10) return;
            var hash = Ids.Hash(f.App + "\n" + text);
            if (hash == _hash) return; // the same screen as the last sample: nothing new to remember
            _hash = hash;
            Store(f.App, f.Title, text);
            k.Events.Publish("screen.remembered", new { app = f.App, chars = text.Length }, Origin.System, "screen memory");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { Log.Info("screen memory: " + e.Message); }
    }

    void Store(string app, string? title, string text) => k.Db.Tx(() =>
    {
        var at = k.Clock.Now.ToUnixTimeMilliseconds();
        var rowid = k.Db.Scalar("INSERT INTO screen_memory(at,app,title,text) VALUES($at,$app,$title,$text) RETURNING rowid", new { at, app, title, text });
        k.Db.Exec("INSERT INTO screen_memory_fts(rowid,app,title,text) VALUES($r,$app,$title,$text)", new { r = rowid, app, title, text });
    });

    /// <summary>Every word is a quoted phrase, so «синя кнопка» means both words, not any one of them. Falls back to the first word alone.</summary>
    public List<ScreenHit> Search(string q, int limit = 6)
    {
        var terms = q.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim('«', '"', '\'', ',', '.', '!', '?')).Where(x => x.Length > 1).Take(6).ToArray();
        if (terms.Length == 0) return [];
        string Match(string[] t) => string.Join(' ', t.Select(x => '"' + x.Replace("\"", "") + '"'));
        var since = (k.Clock.Now - TimeSpan.FromDays(Keep())).ToUnixTimeMilliseconds();
        var hits = Look(Match(terms), since, limit);
        if (hits.Count == 0 && terms.Length > 1) hits = Look(Match(terms[..1]), since, limit);
        return hits;
    }

    List<ScreenHit> Look(string match, long since, int limit) => k.Db.Query(
        """
        SELECT s.at, s.app, s.title, s.text FROM screen_memory_fts f JOIN screen_memory s ON s.rowid = f.rowid
        WHERE screen_memory_fts MATCH $m AND s.at > $since ORDER BY s.at DESC LIMIT $limit
        """,
        new { m = match, since, limit },
        r => new ScreenHit(r.Str("app"), r.StrN("title"), r.Str("text"), r.Time("at")));

    public int Prune()
    {
        var n = 0;
        k.Db.Tx(() =>
        {
            var cut = (k.Clock.Now - TimeSpan.FromDays(Keep())).ToUnixTimeMilliseconds();
            var ids = k.Db.Query("SELECT rowid FROM screen_memory WHERE at<$cut", new { cut }, r => r.Int("rowid"));
            k.Db.Exec("DELETE FROM screen_memory WHERE at<$cut", new { cut });
            foreach (var id in ids) k.Db.Exec("DELETE FROM screen_memory_fts WHERE rowid=$id", new { id });
            n = ids.Count;
        });
        return n;
    }

    /// <summary>The owner's «забудь пам'ять екрана»: everything seen is gone at once.</summary>
    public int Wipe()
    {
        var n = 0;
        k.Db.Tx(() => { n = Count; k.Db.Exec("DELETE FROM screen_memory"); k.Db.Exec("DELETE FROM screen_memory_fts"); _hash = ""; });
        k.Events.Publish("screen.memory.wiped", new { removed = n }, Origin.Owner, "screen memory");
        return n;
    }

    [GeneratedRegex(@"incognito|in ?private|приватн\w+ (вікно|вкладин\w+|режим)|private browsing", RegexOptions.IgnoreCase)] private static partial Regex Private();
}
