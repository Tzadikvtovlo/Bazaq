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
    Folders,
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
    public bool IgnoreHidden { get; init; }
    public string[] ExcludedFolders { get; init; } = Array.Empty<string>();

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
    public required FileEntry[] DisplayItems { get; init; }
    public required FileEntry[] AllMatches { get; init; }
    public int TotalMatches { get; init; }
    public long ElapsedMs { get; init; }
    public string? ErrorMessage { get; init; }
}

internal readonly struct FastPattern
{
    private enum Kind { Contains, Suffix, Prefix, Exact, Glob }

    private readonly Kind _kind;
    private readonly string _text;
    private readonly StringComparison _comp;

    public FastPattern(string rawToken, StringComparison comp)
    {
        _comp = comp;
        bool hasWild = rawToken.Contains('*') || rawToken.Contains('?');
        if (!hasWild)
        {
            _kind = Kind.Contains;
            _text = rawToken;
            return;
        }

        if (!rawToken.Contains('?'))
        {
            int firstStar = rawToken.IndexOf('*');
            int lastStar = rawToken.LastIndexOf('*');

            if (firstStar == 0 && lastStar == 0)
            {
                _kind = Kind.Suffix;
                _text = rawToken.Substring(1);
                return;
            }
            if (firstStar == rawToken.Length - 1 && lastStar == rawToken.Length - 1)
            {
                _kind = Kind.Prefix;
                _text = rawToken.Substring(0, rawToken.Length - 1);
                return;
            }
            if (firstStar == 0 && lastStar == rawToken.Length - 1 && rawToken.IndexOf('*', 1) == lastStar)
            {
                _kind = Kind.Contains;
                _text = rawToken.Substring(1, rawToken.Length - 2);
                return;
            }
        }

        _kind = Kind.Glob;
        _text = rawToken;
    }

    public bool IsMatch(string input)
    {
        return _kind switch
        {
            Kind.Contains => input.Contains(_text, _comp),
            Kind.Suffix => input.EndsWith(_text, _comp),
            Kind.Prefix => input.StartsWith(_text, _comp),
            Kind.Exact => input.Equals(_text, _comp),
            _ => MatchGlobSpan(input.AsSpan(), _text.AsSpan(), _comp == StringComparison.Ordinal)
        };
    }

    private static bool MatchGlobSpan(ReadOnlySpan<char> text, ReadOnlySpan<char> pat, bool caseSensitive)
    {
        int ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
        while (ti < text.Length)
        {
            if (pi < pat.Length && (pat[pi] == '?' || CharsEqual(text[ti], pat[pi], caseSensitive)))
            {
                ti++;
                pi++;
            }
            else if (pi < pat.Length && pat[pi] == '*')
            {
                starIdx = pi;
                matchIdx = ti;
                pi++;
            }
            else if (starIdx != -1)
            {
                pi = starIdx + 1;
                matchIdx++;
                ti = matchIdx;
            }
            else
            {
                return false;
            }
        }
        while (pi < pat.Length && pat[pi] == '*') pi++;
        return pi == pat.Length;
    }

    private static bool CharsEqual(char a, char b, bool caseSensitive)
    {
        if (a == b) return true;
        if (caseSensitive) return false;
        return char.ToUpperInvariant(a) == char.ToUpperInvariant(b);
    }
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
            return new SearchResult
            {
                DisplayItems = Array.Empty<FileEntry>(),
                AllMatches = Array.Empty<FileEntry>(),
                TotalMatches = 0,
                ElapsedMs = 0
            };
        }

        StringComparison nameComp = query.NameCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        StringComparison pathComp = query.PathCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        Regex? nameRegex = null;
        FastPattern[]? namePatterns = null;
        if (!string.IsNullOrWhiteSpace(query.NameText))
        {
            if (query.NameRegex)
            {
                var regexOpts = RegexOptions.Compiled | RegexOptions.CultureInvariant |
                                (query.NameCaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                try
                {
                    nameRegex = new Regex(query.NameText, regexOpts, TimeSpan.FromMilliseconds(250));
                }
                catch (ArgumentException ex)
                {
                    return new SearchResult
                    {
                        DisplayItems = Array.Empty<FileEntry>(),
                        AllMatches = Array.Empty<FileEntry>(),
                        TotalMatches = 0,
                        ElapsedMs = 0,
                        ErrorMessage = $"ביטוי רגולרי לא תקין בשם: {ex.Message}"
                    };
                }
            }
            else
            {
                string[] tokens = query.NameText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (tokens.Length > 0)
                {
                    namePatterns = new FastPattern[tokens.Length];
                    for (int i = 0; i < tokens.Length; i++)
                        namePatterns[i] = new FastPattern(tokens[i], nameComp);
                }
            }
        }

        Regex? pathRegex = null;
        FastPattern[]? pathPatterns = null;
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
                        DisplayItems = Array.Empty<FileEntry>(),
                        AllMatches = Array.Empty<FileEntry>(),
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
            else
            {
                string[] tokens = trimmedPath.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (tokens.Length > 0)
                {
                    pathPatterns = new FastPattern[tokens.Length];
                    for (int i = 0; i < tokens.Length; i++)
                        pathPatterns[i] = new FastPattern(tokens[i], pathComp);
                }
            }
        }
        else if (!query.IncludeSubdirectories && query.DriveFilter != '\0')
        {
            exactDirTarget = $"{query.DriveFilter}:\\";
        }

        var snapshots = manager.GetSnapshots()
            .Where(kv => query.DriveFilter == '\0' || kv.Key == query.DriveFilter)
            .Select(kv => kv.Value)
            .ToArray();

        if (snapshots.Length == 0)
        {
            return new SearchResult
            {
                DisplayItems = Array.Empty<FileEntry>(),
                AllMatches = Array.Empty<FileEntry>(),
                TotalMatches = 0,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }

        string[] excluded = query.ExcludedFolders;
        bool hasExcluded = excluded.Length > 0;
        bool ignoreHidden = query.IgnoreHidden;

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

        var combined = new FileEntry[totalMatched];
        int copyOffset = 0;
        foreach (var chunk in localMatches)
        {
            chunk.CopyTo(combined, copyOffset);
            copyOffset += chunk.Count;
        }

        // If user explicitly filters by Size or sorts by Size/Date and any matched entries still have -2, resolve them on demand!
        if ((query.SizeOp != SizeFilterOperator.None || query.SortBy == SortColumn.Size || query.SortBy == SortColumn.DateModified) &&
            combined.Length <= 15_000)
        {
            NtfsMftScanner.EnrichEntriesOnDemand(combined, ct);
        }

        if (query.SizeOp != SizeFilterOperator.None && combined.Length > 0)
        {
            var sizeFiltered = new List<FileEntry>(combined.Length);
            for (int i = 0; i < combined.Length; i++)
            {
                if (MatchesSize(combined[i], query.SizeOp, query.SizeBytes))
                    sizeFiltered.Add(combined[i]);
            }
            combined = sizeFiltered.ToArray();
            totalMatched = combined.Length;
        }

        FileEntry[] sortedDisplay = SortAndCap(combined, query.SortBy, query.SortAscending, query.MaxResults);
        sw.Stop();

        return new SearchResult
        {
            DisplayItems = sortedDisplay,
            AllMatches = combined,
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
                if (entry.IsRemoved) continue;
                if (ignoreHidden && entry.IsHidden) continue;

                if (query.ItemType == ItemTypeFilter.FilesOnly && entry.IsDirectory) continue;
                if (query.ItemType == ItemTypeFilter.FoldersOnly && !entry.IsDirectory) continue;

                if (query.Category != FileCategoryFilter.All && !MatchesCategory(entry, query.Category))
                    continue;

                if (namePatterns is not null)
                {
                    bool allOk = true;
                    for (int p = 0; p < namePatterns.Length; p++)
                    {
                        if (!namePatterns[p].IsMatch(entry.Name))
                        {
                            allOk = false;
                            break;
                        }
                    }
                    if (!allOk) continue;
                }
                else if (nameRegex is not null)
                {
                    try { if (!nameRegex.IsMatch(entry.Name)) continue; }
                    catch (RegexMatchTimeoutException) { continue; }
                }

                if (exactDirTarget is not null)
                {
                    if (!entry.DirectoryPath.Equals(exactDirTarget, pathComp))
                        continue;
                }
                else if (pathPatterns is not null)
                {
                    bool allOk = true;
                    for (int p = 0; p < pathPatterns.Length; p++)
                    {
                        if (!pathPatterns[p].IsMatch(entry.DirectoryPath))
                        {
                            allOk = false;
                            break;
                        }
                    }
                    if (!allOk) continue;
                }
                else if (pathRegex is not null)
                {
                    try { if (!pathRegex.IsMatch(entry.DirectoryPath)) continue; }
                    catch (RegexMatchTimeoutException) { continue; }
                }

                if (hasExcluded && IsExcludedRuntime(entry, excluded))
                    continue;

                if (query.SizeOp != SizeFilterOperator.None)
                {
                    if (entry.IsDirectory) continue;
                    if (entry.Size >= 0 && !MatchesSize(entry, query.SizeOp, query.SizeBytes))
                        continue;
                }

                output.Add(entry);
            }
        }
    }

    private static bool IsExcludedRuntime(FileEntry entry, string[] excluded)
    {
        for (int i = 0; i < excluded.Length; i++)
        {
            string ex = excluded[i];
            if (entry.DirectoryPath.Equals(ex, StringComparison.OrdinalIgnoreCase) ||
                (entry.DirectoryPath.Length > ex.Length &&
                 entry.DirectoryPath.StartsWith(ex, StringComparison.OrdinalIgnoreCase) &&
                 entry.DirectoryPath[ex.Length] == '\\'))
            {
                return true;
            }
            if (entry.IsDirectory && entry.FullPath.Equals(ex, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool MatchesCategory(FileEntry entry, FileCategoryFilter cat)
    {
        if (cat == FileCategoryFilter.Folders)
            return entry.IsDirectory;
        if (entry.IsDirectory) return false;
        ReadOnlySpan<char> ext = entry.ExtensionSpan;
        if (ext.IsEmpty) return false;
        string extStr = ext.ToString();

        return cat switch
        {
            FileCategoryFilter.Documents => DocumentExts.Contains(extStr),
            FileCategoryFilter.Images => ImageExts.Contains(extStr),
            FileCategoryFilter.Audio => AudioExts.Contains(extStr),
            FileCategoryFilter.Video => VideoExts.Contains(extStr),
            FileCategoryFilter.Archives => ArchiveExts.Contains(extStr),
            FileCategoryFilter.Programs => ProgramExts.Contains(extStr),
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

    public static FileEntry[] SortAndCap(FileEntry[] items, SortColumn sortBy, bool asc, int maxResults)
    {
        if (items.Length == 0) return Array.Empty<FileEntry>();

        var copy = new FileEntry[items.Length];
        Array.Copy(items, copy, items.Length);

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
                if (c != 0) return asc ? c : -c;
                return asc
                    ? string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
                    : string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
            },
            SortColumn.DateModified => (a, b) =>
            {
                int c = a.LastModifiedUtcTicks.CompareTo(b.LastModifiedUtcTicks);
                if (c != 0) return asc ? c : -c;
                return asc
                    ? string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase)
                    : string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
            },
            SortColumn.Extension => (a, b) =>
            {
                int c = string.Compare(a.ExtensionDisplay, b.ExtensionDisplay, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            },
            _ => (a, b) =>
            {
                int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                return asc ? c : -c;
            }
        };

        Array.Sort(copy, cmp);

        if (copy.Length <= maxResults)
            return copy;

        var capped = new FileEntry[maxResults];
        Array.Copy(copy, capped, maxResults);
        return capped;
    }
}
