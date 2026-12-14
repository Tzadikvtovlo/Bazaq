using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Bazaq.Indexing;
using Bazaq.Models;

namespace Bazaq.Search;

public enum ItemTypeFilter
{
    All,
    FilesOnly,
    FoldersOnly
}

public enum SizeFilterOperator
{
    None,
    GreaterOrEqual,
    LessOrEqual,
    Approx
}

public enum FileCategoryFilter
{
    All,
    Documents,
    Images,
    Audio,
    Video,
    Archives,
    Programs
}

public enum SortColumn
{
    Name,
    Directory,
    Size,
    DateModified,
    Extension
}

public sealed class SearchQuery
{
    public string NameText { get; init; } = string.Empty;
    public bool NameRegex { get; init; }
    public bool NameCaseSensitive { get; init; }
    public ItemTypeFilter ItemType { get; init; } = ItemTypeFilter.All;

    public string PathText { get; init; } = string.Empty;
    public bool PathRegex { get; init; }
    public bool PathCaseSensitive { get; init; }
    public bool IncludeSubdirectories { get; init; } = true;

    public SizeFilterOperator SizeOp { get; init; } = SizeFilterOperator.None;
    public long SizeBytes { get; init; }

    public FileCategoryFilter Category { get; init; } = FileCategoryFilter.All;
    public char DriveFilter { get; init; } = '\0';

    public SortColumn SortBy { get; init; } = SortColumn.Name;
    public bool SortAscending { get; init; } = true;
    public int MaxResults { get; init; } = 100_000;
    public bool ClearWhenEmpty { get; init; } = true;

    public bool IsEffectivelyEmpty =>
        string.IsNullOrWhiteSpace(NameText) &&
        string.IsNullOrWhiteSpace(PathText) &&
        SizeOp == SizeFilterOperator.None &&
        Category == FileCategoryFilter.All &&
        ItemType == ItemTypeFilter.All &&
        DriveFilter == '\0';
}

public sealed class SearchResult
{
    public required FileEntry[] Items { get; init; }
    public int TotalMatches { get; init; }
    public long ElapsedMs { get; init; }
    public string? ErrorMessage { get; init; }
}

public static class SearchEngine
{
    private static readonly HashSet<string> DocumentExts = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf", ".csv", ".md", ".odt", ".ods" };
    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".raw" };
    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".wma", ".m4a", ".opus" };
    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpeg", ".mpg" };
    private static readonly HashSet<string> ArchiveExts = new(StringComparer.OrdinalIgnoreCase)
        { ".zip", ".rar", ".7z", ".tar", ".gz", ".xz", ".iso", ".cab" };
    private static readonly HashSet<string> ProgramExts = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".msi", ".bat", ".cmd", ".ps1", ".msix", ".appx" };

    public static SearchResult Execute(DriveIndexManager manager, SearchQuery query, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        if (query.ClearWhenEmpty && query.IsEffectivelyEmpty)
        {
            return new SearchResult { Items = Array.Empty<FileEntry>(), TotalMatches = 0, ElapsedMs = 0 };
        }

        Regex? nameRegex = null;
        string[]? nameTokens = null;
        if (!string.IsNullOrWhiteSpace(query.NameText))
        {
            var regexOpts = RegexOptions.Compiled | RegexOptions.CultureInvariant |
                            (query.NameCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
            if (query.NameRegex)
            {
                try
                {
                    nameRegex = new Regex(query.NameText, regexOpts, TimeSpan.FromMilliseconds(250));
                }
                catch (ArgumentException ex)
                {
                    return new SearchResult
                    {
                        Items = Array.Empty<FileEntry>(),
                        TotalMatches = 0,
                        ElapsedMs = 0,
                        ErrorMessage = $"ביטוי רגולרי לא תקין בשם: {ex.Message}"
                    };
                }
            }
            else if (query.NameText.Contains('*') || query.NameText.Contains('?'))
            {
                string pat = WildcardToRegex(query.NameText.Trim());
                nameRegex = new Regex(pat, regexOpts, TimeSpan.FromMilliseconds(250));
            }
            else
            {
                nameTokens = query.NameText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }

        Regex? pathRegex = null;
        string[]? pathTokens = null;
        string? exactDirTarget = null;
        if (!string.IsNullOrWhiteSpace(query.PathText))
        {
            string trimmedPath = query.PathText.Trim();
            if (query.PathRegex)
            {
                var regexOpts = RegexOptions.Compiled | RegexOptions.CultureInvariant |
                                (query.PathCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                try
                {
                    pathRegex = new Regex(trimmedPath, regexOpts, TimeSpan.FromMilliseconds(250));
                }
                catch (ArgumentException ex)
                {
                    return new SearchResult
                    {
                        Items = Array.Empty<FileEntry>(),
                        TotalMatches = 0,
                        ElapsedMs = 0,
                        ErrorMessage = $"ביטוי רגולרי לא תקין בנתיב: {ex.Message}"
                    };
                }
            }
            else if (!query.IncludeSubdirectories &&
                     trimmedPath.Length >= 2 &&
                     (trimmedPath.Contains('\\') || trimmedPath.Contains(':')))
            {
                exactDirTarget = trimmedPath.Length > 3 ? trimmedPath.TrimEnd('\\') : $"{char.ToUpperInvariant(trimmedPath[0])}:\\";
            }
            else if (trimmedPath.Contains('*') || trimmedPath.Contains('?'))
            {
                var regexOpts = RegexOptions.Compiled | RegexOptions.CultureInvariant |
                                (query.PathCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                pathRegex = new Regex(WildcardToRegex(trimmedPath), regexOpts, TimeSpan.FromMilliseconds(250));
            }
            else
            {
                pathTokens = trimmedPath.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }
        else if (!query.IncludeSubdirectories && query.DriveFilter != '\0')
        {
            exactDirTarget = $"{query.DriveFilter}:\\";
        }

        StringComparison nameComp = query.NameCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        StringComparison pathComp = query.PathCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        var snapshots = manager.GetSnapshots()
            .Where(kv => query.DriveFilter == '\0' || kv.Key == query.DriveFilter)
            .Select(kv => kv.Value)
            .ToArray();

        if (snapshots.Length == 0)
        {
            return new SearchResult { Items = Array.Empty<FileEntry>(), TotalMatches = 0, ElapsedMs = sw.ElapsedMilliseconds };
        }

        var localMatches = new ConcurrentBag<List<FileEntry>>();
        int totalMatched = 0;

        foreach (FileEntry[] driveEntries in snapshots)
        {
            ct.ThrowIfCancellationRequested();
            if (driveEntries.Length == 0) continue;

            if (driveEntries.Length < 40_000)
            {
                var list = new List<FileEntry>(256);
                FilterRange(driveEntries, 0, driveEntries.Length, list, ct);
                Interlocked.Add(ref totalMatched, list.Count);
                if (list.Count > 0) localMatches.Add(list);
            }
            else
            {
                var rangePartitioner = Partitioner.Create(0, driveEntries.Length, 32_768);
                System.Threading.Tasks.Parallel.ForEach(
                    rangePartitioner,
                    new System.Threading.Tasks.ParallelOptions { CancellationToken = ct },
                    range =>
                    {
                        var list = new List<FileEntry>(128);
                        FilterRange(driveEntries, range.Item1, range.Item2, list, ct);
                        if (list.Count > 0)
                        {
                            Interlocked.Add(ref totalMatched, list.Count);
                            localMatches.Add(list);
                        }
                    });
            }
        }

        ct.ThrowIfCancellationRequested();

        var combined = new List<FileEntry>(Math.Min(totalMatched, query.MaxResults + 1024));
        foreach (var chunk in localMatches)
        {
            combined.AddRange(chunk);
        }

        FileEntry[] sorted = SortAndCap(combined, query.SortBy, query.SortAscending, query.MaxResults);
        sw.Stop();

        return new SearchResult
        {
            Items = sorted,
            TotalMatches = totalMatched,
            ElapsedMs = sw.ElapsedMilliseconds
        };

        void FilterRange(FileEntry[] arr, int start, int end, List<FileEntry> output, CancellationToken token)
        {
            for (int i = start; i < end; i++)
            {
                if ((i & 4095) == 0 && token.IsCancellationRequested)
                    token.ThrowIfCancellationRequested();

                FileEntry entry = arr[i];

                // 1. Item type filter
                if (query.ItemType == ItemTypeFilter.FilesOnly && entry.IsDirectory) continue;
                if (query.ItemType == ItemTypeFilter.FoldersOnly && !entry.IsDirectory) continue;

                // 2. Category filter
                if (query.Category != FileCategoryFilter.All && !MatchesCategory(entry, query.Category))
                    continue;

                // 3. Size filter
                if (query.SizeOp != SizeFilterOperator.None && !MatchesSize(entry, query.SizeOp, query.SizeBytes))
                    continue;

                // 4. Name filter
                if (nameRegex is not null)
                {
                    try
                    {
                        if (!nameRegex.IsMatch(entry.Name)) continue;
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        continue;
                    }
                }
                else if (nameTokens is not null)
                {
                    bool allOk = true;
                    for (int t = 0; t < nameTokens.Length; t++)
                    {
                        if (!entry.Name.Contains(nameTokens[t], nameComp))
                        {
                            allOk = false;
                            break;
                        }
                    }
                    if (!allOk) continue;
                }

                // 5. Path filter
                if (exactDirTarget is not null)
                {
                    if (!entry.DirectoryPath.Equals(exactDirTarget, pathComp))
                        continue;
                }
                else if (pathRegex is not null)
                {
                    try
                    {
                        if (!pathRegex.IsMatch(entry.DirectoryPath)) continue;
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        continue;
                    }
                }
                else if (pathTokens is not null)
                {
                    bool allOk = true;
                    for (int t = 0; t < pathTokens.Length; t++)
                    {
                        if (!entry.DirectoryPath.Contains(pathTokens[t], pathComp))
                        {
                            allOk = false;
                            break;
                        }
                    }
                    if (!allOk) continue;
                }

                output.Add(entry);
            }
        }
    }

    private static bool MatchesCategory(FileEntry entry, FileCategoryFilter cat)
    {
        if (entry.IsDirectory) return false;
        string ext = entry.ExtensionSpan.ToString();
        if (string.IsNullOrEmpty(ext)) return false;

        return cat switch
        {
            FileCategoryFilter.Documents => DocumentExts.Contains(ext),
            FileCategoryFilter.Images => ImageExts.Contains(ext),
            FileCategoryFilter.Audio => AudioExts.Contains(ext),
            FileCategoryFilter.Video => VideoExts.Contains(ext),
            FileCategoryFilter.Archives => ArchiveExts.Contains(ext),
            FileCategoryFilter.Programs => ProgramExts.Contains(ext),
            _ => true
        };
    }

    private static bool MatchesSize(FileEntry entry, SizeFilterOperator op, long targetBytes)
    {
        long sz = entry.Size;
        if (sz < 0) return false;
        return op switch
        {
            SizeFilterOperator.GreaterOrEqual => sz >= targetBytes,
            SizeFilterOperator.LessOrEqual => sz <= targetBytes,
            SizeFilterOperator.Approx => Math.Abs(sz - targetBytes) <= Math.Max(4096L, (long)(targetBytes * 0.15)),
            _ => true
        };
    }

    private static FileEntry[] SortAndCap(List<FileEntry> list, SortColumn sortBy, bool asc, int maxResults)
    {
        if (list.Count == 0) return Array.Empty<FileEntry>();

        Comparison<FileEntry> cmp = sortBy switch
        {
            SortColumn.Directory => (a, b) =>
            {
                int c = string.Compare(a.DirectoryPath, b.DirectoryPath, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            },
            SortColumn.Size => (a, b) =>
            {
                long sa = a.Size < 0 ? -1 : a.Size;
                long sb = b.Size < 0 ? -1 : b.Size;
                int c = sa.CompareTo(sb);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            },
            SortColumn.DateModified => (a, b) =>
            {
                int c = a.LastModifiedUtcTicks.CompareTo(b.LastModifiedUtcTicks);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            },
            SortColumn.Extension => (a, b) =>
            {
                int c = string.Compare(a.ExtensionDisplay, b.ExtensionDisplay, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            },
            _ => (a, b) =>
            {
                // Directories naturally first when sorting by name ascending, or pure alphabetical
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            }
        };

        list.Sort(cmp);

        if (list.Count <= maxResults)
            return list.ToArray();

        var capped = new FileEntry[maxResults];
        list.CopyTo(0, capped, 0, maxResults);
        return capped;
    }

    private static string WildcardToRegex(string wildcard)
    {
        string escaped = Regex.Escape(wildcard)
            .Replace("\\*", ".*")
            .Replace("\\?", ".");
        return $"^{escaped}$";
    }
}
