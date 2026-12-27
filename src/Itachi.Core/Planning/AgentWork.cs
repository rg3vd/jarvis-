using System.Globalization;

namespace Itachi.Core.Planning;

/// <summary>A file as the organizer sees it: where it is, its extension and when it last changed. Pure data, so planning can be tested without touching a disk.</summary>
public sealed record FileStub(string Path, string Ext, DateTimeOffset Modified);

/// <summary>One file operation in a plan: move, copy or rename (rename is a move to a new name in the same folder).</summary>
public sealed record FileOp(string Op, string Source, string Dest);

/// <summary>
/// Expectation → fact checking for the verification agent. The expected side is what a step was supposed to achieve;
/// the actual side is read back from the window, the field, the disk or the volume — never from the model's own words.
/// </summary>
public static class Verify
{
    static string Fold(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Whether reality matches the expectation. Kinds: title_contains, text_contains, field_contains (actual is the read-back text), file_exists (expected is the path), volume_is (expected is a percent, actualNumber the level).</summary>
    public static bool Check(string kind, string expected, string? actualText, double? actualNumber = null)
    {
        if (string.IsNullOrWhiteSpace(expected)) return false;
        return kind switch
        {
            "file_exists" => File.Exists(expected.Trim()),
            "volume_is" => double.TryParse(expected.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var want) && actualNumber is { } n && Math.Abs(n - want) <= 1,
            _ => actualText != null && Fold(actualText).Contains(Fold(expected.Trim()), StringComparison.OrdinalIgnoreCase),
        };
    }
}

/// <summary>
/// Plans tidying files into folders by kind, by month, or both — the preview half of file_manage. Execution lives in
/// the service layer; this only decides where each file would go, avoiding names already taken in the plan or on disk.
/// </summary>
public static class Organizer
{
    public static string KindOf(string ext) => ext.ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp" or ".tif" or ".tiff" or ".heic" or ".svg" or ".psd" or ".ai" => "Images",
        ".mp4" or ".mkv" or ".mov" or ".webm" or ".avi" or ".flv" or ".m4v" => "Video",
        ".mp3" or ".wav" or ".m4a" or ".flac" or ".ogg" or ".aac" => "Audio",
        ".pdf" or ".doc" or ".docx" or ".odt" or ".rtf" or ".txt" or ".md" or ".xls" or ".xlsx" or ".ods" or ".csv" or ".tsv" or ".ppt" or ".pptx" or ".odp" or ".epub" => "Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" => "Archives",
        ".prproj" or ".aep" or ".drp" or ".blend" => "Projects",
        _ => "Other",
    };

    /// <summary>The subfolder a file belongs to under a scheme: type, month, or type/month.</summary>
    public static string Bucket(string ext, DateTimeOffset modified, string by) => by switch
    {
        "month" => modified.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        "type_month" or "type-month" or "typemonth" => KindOf(ext) + "/" + modified.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        _ => KindOf(ext),
    };

    static string Free(string destDir, string name, HashSet<string> taken)
    {
        var dest = Path.Combine(destDir, name);
        if (!taken.Contains(dest) && !File.Exists(dest) && !Directory.Exists(dest)) { taken.Add(dest); return dest; }
        var stem = Path.GetFileNameWithoutExtension(name); var ext = Path.GetExtension(name);
        for (var n = 2; ; n++)
        {
            dest = Path.Combine(destDir, $"{stem} ({n}){ext}");
            if (!taken.Contains(dest) && !File.Exists(dest) && !Directory.Exists(dest)) { taken.Add(dest); return dest; }
        }
    }

    /// <summary>Where each file would go under <paramref name="root"/>. Files already in their place are left out entirely.</summary>
    public static FileOp[] Plan(IReadOnlyList<FileStub> files, string root, string by, string op = "move")
    {
        if (op is not ("move" or "copy")) throw new ArgumentException($"Unknown file op “{op}”.");
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var ops = new List<FileOp>();
        foreach (var f in files)
        {
            var name = Path.GetFileName(f.Path); if (name.Length == 0) continue;
            var dest = Free(Path.Combine(root, Bucket(f.Ext, f.Modified, by)), name, taken);
            if (!string.Equals(Path.GetFullPath(f.Path), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) ops.Add(new(op, f.Path, dest));
        }
        return [.. ops];
    }
}
