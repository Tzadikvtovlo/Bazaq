using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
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
    public bool IgnoreShortcuts { get; init; }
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
    private enum Kind { MatchAll, ContainsDot, Contains, Suffix, Prefix, Exact, Glob }

    private readonly Kind _kind;
    private readonly string _text;
    private readonly StringComparison _comp;

    public bool IsMatchAll => _kind == Kind.MatchAll;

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

        bool allStars = true;
        for (int i = 0; i < rawToken.Length; i++)
        {
            if (rawToken[i] != '*') { allStars = false; break; }
        }
        if (allStars)
        {
            _kind = Kind.MatchAll;
            _text = string.Empty;
            return;
        }

        if (rawToken == "*.*")
        {
            _kind = Kind.ContainsDot;
            _text = string.Empty;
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsMatch(string input)
    {
        return _kind switch
        {
            Kind.MatchAll => true,
            Kind.ContainsDot => input.IndexOf('.') >= 0,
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CompareNamesFast(string a, string b)
    {
        if (ReferenceEquals(a, b)) return 0;
        int min = Math.Min(a.Length, b.Length);
        for (int i = 0; i < min; i++)
        {
            char ca = a[i];
            char cb = b[i];
            if (ca == cb) continue;

            if ((ca | cb) < 128)
            {
                if ((uint)(ca - 'A') <= ('Z' - 'A')) ca = (char)(ca + 32);
                if ((uint)(cb - 'A') <= ('Z' - 'A')) cb = (char)(cb + 32);
                if (ca != cb) return ca - cb;
            }
            else
            {
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }
        return a.Length - b.Length;
    }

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
                    var list = new List<FastPattern>(tokens.Length);
                    for (int i = 0; i < tokens.Length; i++)
                    {
                        var pat = new FastPattern(tokens[i], nameComp);
                        if (!pat.IsMatchAll)
                            list.Add(pat);
                    }
                    if (list.Count > 0)
                        namePatterns = list.ToArray();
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
                    var list = new List<FastPattern>(tokens.Length);
                    for (int i = 0; i < tokens.Length; i++)
                    {
                        var pat = new FastPattern(tokens[i], pathComp);
                        if (!pat.IsMatchAll)
                            list.Add(pat);
                    }
                    if (list.Count > 0)
                        pathPatterns = list.ToArray();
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
        bool ignoreShortcuts = query.IgnoreShortcuts;

        const int ChunkSize = 32_768;
        var perDriveResults = new List<(FileEntry[] Matches, bool IsSortedByName)>(snapshots.Length);
        int totalMatched = 0;

        foreach (DriveSnapshot snap in snapshots)
        {
            ct.ThrowIfCancellationRequested();
            FileEntry[] driveEntries = snap.Entries;
            if (driveEntries.Length == 0) continue;

            if (driveEntries.Length < 40_000)
            {
                var list = new List<FileEntry>(256);
                FilterRange(driveEntries, 0, driveEntries.Length, list, ct);
                if (list.Count > 0)
                {
                    totalMatched += list.Count;
                    perDriveResults.Add((list.ToArray(), snap.IsSortedByName));
                }
            }
            else
            {
                int numChunks = (driveEntries.Length + ChunkSize - 1) / ChunkSize;
                var chunkLists = new List<FileEntry>?[numChunks];
                int driveCount = 0;

                System.Threading.Tasks.Parallel.For(
                    0,
                    numChunks,
                    new System.Threading.Tasks.ParallelOptions { CancellationToken = ct },
                    chunkIdx =>
                    {
                        int start = chunkIdx * ChunkSize;
                        int end = Math.Min(driveEntries.Length, start + ChunkSize);
                        var list = new List<FileEntry>(128);
                        FilterRange(driveEntries, start, end, list, ct);
                        if (list.Count > 0)
                        {
                            chunkLists[chunkIdx] = list;
                            Interlocked.Add(ref driveCount, list.Count);
                        }
                    });

                if (driveCount > 0)
                {
                    var driveMatches = new FileEntry[driveCount];
                    int offset = 0;
                    for (int c = 0; c < numChunks; c++)
                    {
                        var chunk = chunkLists[c];
                        if (chunk is null) continue;
                        chunk.CopyTo(driveMatches, offset);
                        offset += chunk.Count;
                    }
                    totalMatched += driveCount;
                    perDriveResults.Add((driveMatches, snap.IsSortedByName));
                }
            }
        }

        ct.ThrowIfCancellationRequested();

        if (totalMatched == 0)
        {
            sw.Stop();
            return new SearchResult
            {
                DisplayItems = Array.Empty<FileEntry>(),
                AllMatches = Array.Empty<FileEntry>(),
                TotalMatches = 0,
                ElapsedMs = sw.ElapsedMilliseconds
            };
        }

        FileEntry[] combined;
        if (perDriveResults.Count == 1)
        {
            combined = perDriveResults[0].Matches;
        }
        else
        {
            combined = new FileEntry[totalMatched];
            int copyOffset = 0;
            for (int d = 0; d < perDriveResults.Count; d++)
            {
                FileEntry[] arr = perDriveResults[d].Matches;
                Array.Copy(arr, 0, combined, copyOffset, arr.Length);
                copyOffset += arr.Length;
            }
        }

        // Resolve Size/Date on demand for smaller result sets
        if ((query.SizeOp != SizeFilterOperator.None || query.SortBy == SortColumn.Size || query.SortBy == SortColumn.DateModified) &&
            combined.Length <= 15_000)
        {
            NtfsMftScanner.EnrichEntriesOnDemand(combined, ct);
        }

        bool sizeFilteredRan = false;
        if (query.SizeOp != SizeFilterOperator.None && combined.Length > 0)
        {
            sizeFilteredRan = true;
            var sizeFiltered = new List<FileEntry>(combined.Length);
            for (int i = 0; i < combined.Length; i++)
            {
                if (MatchesSize(combined[i], query.SizeOp, query.SizeBytes))
                    sizeFiltered.Add(combined[i]);
            }
            combined = sizeFiltered.ToArray();
            totalMatched = combined.Length;
        }

        FileEntry[] sortedDisplay;
        if (!sizeFilteredRan &&
            query.SortBy == SortColumn.Name &&
            perDriveResults.Count > 0 &&
            perDriveResults.All(d => d.IsSortedByName))
        {
            sortedDisplay = perDriveResults.Count == 1
                ? TakeCapFromSorted(perDriveResults[0].Matches, query.SortAscending, query.MaxResults)
                : MergeSortedDrives(perDriveResults, query.SortAscending, query.MaxResults, ct);
        }
        else
        {
            sortedDisplay = SortAndCap(combined, query.SortBy, query.SortAscending, query.MaxResults, ct);
        }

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
                if (ignoreShortcuts && IsShortcutFile(entry)) continue;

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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsShortcutFile(FileEntry entry)
    {
        if (entry.IsDirectory) return false;
        string name = entry.Name;
        return name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".pif", StringComparison.OrdinalIgnoreCase);
    }

    private static FileEntry[] TakeCapFromSorted(FileEntry[] sortedAsc, bool asc, int maxResults)
    {
        int count = Math.Min(sortedAsc.Length, maxResults);
        if (count == 0) return Array.Empty<FileEntry>();
        var result = new FileEntry[count];
        if (asc)
        {
            Array.Copy(sortedAsc, 0, result, 0, count);
        }
        else
        {
            int src = sortedAsc.Length - 1;
            for (int i = 0; i < count; i++)
                result[i] = sortedAsc[src - i];
        }
        return result;
    }

    private static FileEntry[] MergeSortedDrives(
        List<(FileEntry[] Matches, bool IsSortedByName)> drives,
        bool asc,
        int maxResults,
        CancellationToken ct)
    {
        int total = 0;
        for (int i = 0; i < drives.Count; i++)
            total += drives[i].Matches.Length;

        int cap = Math.Min(total, maxResults);
        if (cap == 0) return Array.Empty<FileEntry>();

        var result = new FileEntry[cap];
        int k = drives.Count;
        var indices = new int[k];
        if (!asc)
        {
            for (int d = 0; d < k; d++)
                indices[d] = drives[d].Matches.Length - 1;
        }

        for (int outIdx = 0; outIdx < cap; outIdx++)
        {
            if ((outIdx & 4095) == 0 && ct.IsCancellationRequested)
                ct.ThrowIfCancellationRequested();

            int bestDrive = -1;
            FileEntry? bestEntry = null;

            for (int d = 0; d < k; d++)
            {
                int idx = indices[d];
                FileEntry[] arr = drives[d].Matches;
                if (asc ? idx >= arr.Length : idx < 0)
                    continue;

                FileEntry candidate = arr[idx];
                if (bestEntry is null)
                {
                    bestEntry = candidate;
                    bestDrive = d;
                }
                else
                {
                    int cmp = CompareNamesFast(candidate.Name, bestEntry.Name);
                    if (asc ? cmp < 0 : cmp > 0)
                    {
                        bestEntry = candidate;
                        bestDrive = d;
                    }
                }
            }

            result[outIdx] = bestEntry!;
            indices[bestDrive] += asc ? 1 : -1;
        }

        return result;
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

    public static FileEntry[] SortAndCap(
        FileEntry[] items,
        SortColumn sortBy,
        bool asc,
        int maxResults,
        CancellationToken ct = default)
    {
        if (items.Length == 0 || maxResults <= 0) return Array.Empty<FileEntry>();
        ct.ThrowIfCancellationRequested();

        Comparison<FileEntry> cmp = sortBy switch
        {
            SortColumn.Directory => (a, b) =>
            {
                int c = string.Compare(a.DirectoryPath, b.DirectoryPath, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = CompareNamesFast(a.Name, b.Name);
                return asc ? c : -c;
            },
            SortColumn.Size => (a, b) =>
            {
                long sa = a.Size < 0 ? -1 : a.Size;
                long sb = b.Size < 0 ? -1 : b.Size;
                int c = sa.CompareTo(sb);
                if (c != 0) return asc ? c : -c;
                int nc = CompareNamesFast(a.Name, b.Name);
                return asc ? nc : -nc;
            },
            SortColumn.DateModified => (a, b) =>
            {
                int c = a.LastModifiedUtcTicks.CompareTo(b.LastModifiedUtcTicks);
                if (c != 0) return asc ? c : -c;
                int nc = CompareNamesFast(a.Name, b.Name);
                return asc ? nc : -nc;
            },
            SortColumn.Extension => (a, b) =>
            {
                int c = string.Compare(a.ExtensionDisplay, b.ExtensionDisplay, StringComparison.OrdinalIgnoreCase);
                if (c == 0) c = CompareNamesFast(a.Name, b.Name);
                return asc ? c : -c;
            },
            _ => (a, b) =>
            {
                int c = CompareNamesFast(a.Name, b.Name);
                return asc ? c : -c;
            }
        };

        var copy = new FileEntry[items.Length];
        Array.Copy(items, copy, items.Length);

        if (copy.Length <= maxResults)
        {
            Array.Sort(copy, cmp);
            return copy;
        }

        // Bounded 3-way QuickSelect O(N) + sort only the top maxResults entries
        int left = 0, right = copy.Length - 1;
        int target = maxResults - 1;
        while (left < right)
        {
            ct.ThrowIfCancellationRequested();
            int mid = left + ((right - left) >> 1);
            if (cmp(copy[mid], copy[left]) < 0) (copy[left], copy[mid]) = (copy[mid], copy[left]);
            if (cmp(copy[right], copy[left]) < 0) (copy[left], copy[right]) = (copy[right], copy[left]);
            if (cmp(copy[mid], copy[right]) < 0) (copy[mid], copy[right]) = (copy[right], copy[mid]);

            FileEntry pivot = copy[right];
            int lt = left, i = left, gt = right;
            while (i <= gt)
            {
                int c = cmp(copy[i], pivot);
                if (c < 0)
                {
                    (copy[lt], copy[i]) = (copy[i], copy[lt]);
                    lt++;
                    i++;
                }
                else if (c > 0)
                {
                    (copy[i], copy[gt]) = (copy[gt], copy[i]);
                    gt--;
                }
                else
                {
                    i++;
                }
            }

            if (target < lt) right = lt - 1;
            else if (target > gt) left = gt + 1;
            else break;
        }

        ct.ThrowIfCancellationRequested();
        var capped = new FileEntry[maxResults];
        Array.Copy(copy, 0, capped, 0, maxResults);
        Array.Sort(capped, cmp);
        return capped;
    }
}
