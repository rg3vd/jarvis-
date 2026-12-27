using System.Text.RegularExpressions;
using Itachi.Core;
using Itachi.Core.Planning;
using Itachi.Hands;
using Match = Itachi.Hands.Match;

namespace Itachi.Service;

/// <summary>
/// The working hands of the browser and Windows agents, shared by the daytime tools and the night runner:
/// sweeping real shop pages for prices that were actually seen, and applying file plans exactly as previewed
/// (and reversing them). Everything that changes something still goes through the guardian at the call site.
/// </summary>
public static partial class AgentOps
{
    // ------------------------------------------------------------------ shop sweep

    static Win32Window? BrowserWindow()
    {
        var f = Desk.Front();
        if (f is { } x && HandsService.Browser(x.Handle) && !Desk.Own.Contains(x.Pid)) return x;
        return Desk.All().FirstOrDefault(w => HandsService.Browser(w.Handle) && !Desk.Own.Contains(w.Pid));
    }

    /// <summary>
    /// Prices visible in lines of page text: a number with a currency sign, or a grouped number (24 999) on a line
    /// that names the product. Installment lines ("1 999 ₴/міс") are not a price. The cheapest candidate wins —
    /// cards show the current price below the crossed-out one. Null when nothing readable was seen.
    /// </summary>
    public static double? ExtractPrices(IEnumerable<string> lines, string product)
    {
        double? best = null;
        foreach (var line in lines)
        {
            if (line.Contains("/міс") || line.Contains("на місяць", StringComparison.OrdinalIgnoreCase) || line.Contains("щомісяця", StringComparison.OrdinalIgnoreCase)) continue;
            var hasCurrency = line.Contains('₴') || line.Contains("грн", StringComparison.OrdinalIgnoreCase) || line.Contains("UAH", StringComparison.OrdinalIgnoreCase);
            var hasProduct = Match.Score(product, line) >= .55;
            if (!hasCurrency && !hasProduct) continue;
            foreach (System.Text.RegularExpressions.Match m in Regex.Matches(line, "\\d{1,3}(?:[ \\u00A0]\\d{3})+|\\d{4,7}"))
            {
                var grouped = m.Value.Any(ch => ch is ' ' or '\u00A0');
                if (!hasCurrency && !grouped) continue;
                var raw = m.Value.Replace(" ", "").Replace("\u00A0", "");
                if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 500 && v <= 500000)
                    best = best == null ? v : Math.Min(best.Value, v);
            }
        }
        return best;
    }

    /// <summary>
    /// Walks the shop route for a product in the owner's browser: each search page is opened in a tab, read, and its
    /// visible price handed to <paramref name="record"/> (which records it through the guardian). Shops that show
    /// nothing readable are reported as missed — a price is never guessed. Returns JSON.
    /// </summary>
    public static async Task<string> ShopSweep(Kernel k, string product, string? city, int max, CancellationToken c, Func<string, double, string, Task<string>>? record = null, Action<string>? checkpoint = null)
    {
        if (!HandsService.InputArmed) return "NOT DONE. Керування вікнами вимкнено в цій копії ITACHI, тому обхід магазинів неможливий.";
        var found = new List<(string Store, double Price, string Url, string Title)>();
        var missed = new List<string>(); var notes = new List<string>();
        foreach (var source in Shops.Route(product, max))
        {
            c.ThrowIfCancellationRequested();
            checkpoint?.Invoke($"Магазин {source.Store}: відкрити пошук {product}");
            try
            {
                var opened = await k.Hands.NewTab(source.Url, 0, c);
                if (!opened.Ok) { missed.Add(source.Store); continue; }
                await Task.Delay(700, c);
                var b = BrowserWindow(); if (b == null) { missed.Add(source.Store); continue; }
                var sight = await k.Hands.Look(b.Handle, c, true, true);
                var price = ExtractPrices(sight.All.Select(t => t.Name), product);
                var titleSeen = sight.All.Select(t => (t.Name, s: Match.Score(product, t.Name))).Where(x => x.s >= .55).OrderByDescending(x => x.s).Select(x => x.Name).FirstOrDefault() ?? product;
                if (price is { } p)
                {
                    found.Add((source.Store, p, source.Url, titleSeen));
                    if (record != null) notes.Add(await record(source.Store, p, source.Url));
                }
                else missed.Add(source.Store);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { missed.Add(source.Store); }
        }
        var rows = found.OrderBy(x => x.Price).Select(x => new { store = x.Store, price = x.Price, url = x.Url, title = x.Title }).ToList();
        return Json.Write(new { product, city, found = rows, missed, notes, cheapest = rows.FirstOrDefault() });
    }

    // ------------------------------------------------------------------ files

    /// <summary>Whether a path is inside one of the owner's own folders (and never inside ITACHI's own data).</summary>
    public static bool UnderRoots(Kernel k, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var full = Path.GetFullPath(path);
        var data = Path.GetFullPath(Paths.Data);
        if (full.Equals(data, StringComparison.OrdinalIgnoreCase) || full.StartsWith(data + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        foreach (var r in Files.Roots(k).Append(Files.Downloads))
        {
            var root = Path.GetFullPath(r);
            if (full.Equals(root, StringComparison.OrdinalIgnoreCase) || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>A folder by the owner's word ("downloads") or by full path, when it is inside the owner's folders.</summary>
    public static string? ResolveFolder(Kernel k, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return Files.Downloads;
        if (Path.IsPathFullyQualified(folder))
        {
            var f = Path.GetFullPath(folder);
            return UnderRoots(k, f) ? f : null;
        }
        return Files.Folder(k, folder);
    }

    /// <summary>The organize preview for the top level of a folder: where each file would go by type/month.</summary>
    public static FileOp[] PlanOrganize(string folderPath, string by, string op = "move")
    {
        var stubs = new DirectoryInfo(folderPath).EnumerateFiles().Select(f => new FileStub(f.FullName, f.Extension, new DateTimeOffset(f.LastWriteTime))).ToList();
        return Organizer.Plan(stubs, folderPath, by, op);
    }

    /// <summary>Why a plan must not run, or null when it may. Both ends stay inside the owner's folders; nothing existing is overwritten.</summary>
    public static string? ValidateOps(Kernel k, IReadOnlyList<FileOp> ops, bool destsMustBeFree)
    {
        if (ops.Count == 0) return "Nothing to do: the list is empty.";
        foreach (var op in ops)
        {
            if (op.Op is not ("move" or "copy" or "rename")) return $"Unknown operation “{op.Op}”.";
            if (!UnderRoots(k, op.Source)) return $"I only work inside your own folders; this is outside them: {op.Source}";
            if (!UnderRoots(k, op.Dest)) return $"Destination is outside your folders: {op.Dest}";
            if (!File.Exists(op.Source) && !Directory.Exists(op.Source)) return $"It isn't there any more: {op.Source}";
            if (destsMustBeFree && (File.Exists(op.Dest) || Directory.Exists(op.Dest))) return $"Destination already exists: {op.Dest}";
        }
        var dup = ops.GroupBy(o => o.Dest, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        return dup != null ? $"Two operations want the same destination: {dup.Key}" : null;
    }

    /// <summary>Does the operations, in order, remembering each one that succeeded (for undo). Stops at the first failure.</summary>
    public static (int Done, string? Error) Apply(IReadOnlyList<FileOp> ops, List<FileOp>? done = null)
    {
        var n = 0;
        foreach (var op in ops)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(op.Dest)!);
                if (op.Op == "copy") File.Copy(op.Source, op.Dest); else File.Move(op.Source, op.Dest);
                done?.Add(op); n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return (n, e.Message); }
        }
        return (n, null);
    }

    /// <summary>Reverses Apply: moves go back; copies made by the plan are removed (they are the plan's own, nothing else is deleted).</summary>
    public static (int Done, string? Error) Restore(IReadOnlyList<FileOp> ops)
    {
        var n = 0;
        foreach (var op in ops.Reverse())
        {
            try
            {
                if (op.Op == "copy") { if (File.Exists(op.Dest)) File.Delete(op.Dest); }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(op.Source)!);
                    if (File.Exists(op.Dest) || Directory.Exists(op.Dest)) File.Move(op.Dest, op.Source);
                }
                n++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return (n, e.Message); }
        }
        return (n, null);
    }
}
