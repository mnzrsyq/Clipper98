using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Google.Apis.Auth.OAuth2;

namespace Clipper98;

/// <summary>A time range (seconds) of a source video that a clip uses.</summary>
public sealed class SourceRange
{
    [JsonPropertyName("start")]
    public double Start { get; set; }

    [JsonPropertyName("end")]
    public double End { get; set; }
}

/// <summary>
/// Per-Google-account settings of the used-moments log, stored as plain JSON in
/// %APPDATA%\Clipper98\used-moments.&lt;account&gt;.config.json.
/// </summary>
public sealed class UsedMomentsConfig
{
    /// <summary>Filled in automatically once the tracker spreadsheet is found or created.</summary>
    [JsonPropertyName("spreadsheet_id")]
    public string SpreadsheetId { get; set; } = string.Empty;

    /// <summary>File name used to find (or create) the tracker spreadsheet in Google Drive.</summary>
    [JsonPropertyName("tracker_name")]
    public string TrackerName { get; set; } = "Clipper98 Tracker";

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(SpreadsheetId);

    /// <summary>True when this run created the tracker spreadsheet (so the user can be told where it is).</summary>
    [JsonIgnore]
    public bool JustCreated { get; set; }
}

/// <summary>One logged clip: the source video and the ranges of it that were used. No ranges = block the whole video.</summary>
public sealed class LogRow
{
    [JsonPropertyName("row")]
    public int Row { get; set; }

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("video_id")]
    public string VideoId { get; set; } = string.Empty;

    [JsonPropertyName("ranges")]
    public List<SourceRange> Ranges { get; set; } = [];
}

public sealed record OverlapHit(string ClipName, string ClipTitle, int Row, string RowTitle, bool WholeVideo);

public sealed class CheckResult
{
    public List<OverlapHit> Hits { get; } = [];
    public List<string> LogLines { get; } = [];
    public string? Notice { get; set; }
}

/// <param name="NewSheetUrl">Set when this call created the tracker spreadsheet, so the user can be told where it is.</param>
public sealed record LogOutcome(string Message, bool Failed, string? NewSheetUrl = null);

public sealed class PendingRow
{
    [JsonPropertyName("tab")]
    public string Tab { get; set; } = string.Empty;

    [JsonPropertyName("values")]
    public List<string> Values { get; set; } = [];

    [JsonPropertyName("row")]
    public LogRow Row { get; set; } = new();
}

/// <summary>
/// Keeps a log of source-video moments that were already used, in one Google spreadsheet per Google account
/// ("Clipper98 Tracker", tabs US, ID and RINGKAS).
/// - On manifest import it reads the sheet and warns when a clip overlaps a logged moment.
/// - After a clip is uploaded and scheduled on YouTube it appends one row to the sheet.
/// It uses the same Google OAuth login as the YouTube upload, with the narrow drive.file scope: the app can only
/// reach the spreadsheet it created itself, so every Google account has its own tracker. The tracker is found again
/// on any PC through Drive (by name), and local helper files are kept per Google account (permissionId).
/// It talks to the Drive and Sheets REST APIs directly (no extra NuGet package).
/// If the sheet cannot be reached, imports continue with a warning (using the last local copy) and rows that could
/// not be written are queued locally and sent later.
/// </summary>
public static class UsedMomentsLog
{
    public const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";

    private const double ToleranceSeconds = 1.0;
    private const string UnresolvedKey = "unresolved";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly object FileGate = new();
    private static readonly object KeyGate = new();
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private static readonly string[] DayNames = ["Minggu", "Senin", "Selasa", "Rabu", "Kamis", "Jumat", "Sabtu"];
    private static readonly string[] TabNames = ["US", "ID", "RINGKAS"];
    private static readonly string[] HeaderTabs = ["US", "ID"];
    private static readonly string[] Header =
    [
        "Tanggal Upload", "Hari", "Slot", "Judul Short", "Video ID Sumber",
        "URL Sumber", "Judul Video Sumber", "Timestamp (keep_segments)", "Durasi (Detik)", "Status"
    ];
    private static readonly Regex RangePattern = new(
        @"(\d{1,3}(?::\d{1,2}){1,2})\s*[-–—]\s*(\d{1,3}(?::\d{1,2}){1,2})", RegexOptions.Compiled);

    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Clipper98");

    private static ITokenAccess? _keyedToken;
    private static string? _keyedAccount;

    private static string PathFor(string key, string kind) => Path.Combine(Folder, $"used-moments.{key}.{kind}.json");
    private static string LastAccountPath => Path.Combine(Folder, "used-moments.last-account.txt");

    private sealed class SheetsApiException(int status, string message) : InvalidOperationException(message)
    {
        public int Status { get; } = status;
    }

    public static string SpreadsheetUrl(string spreadsheetId) =>
        $"https://docs.google.com/spreadsheets/d/{spreadsheetId}/edit";

    // ------------------------------------------------------------------
    // Source info helpers (used by the render, queue and upload code)
    // ------------------------------------------------------------------

    /// <summary>The ranges of the source video a clip uses: its kept segments, or its start and end.</summary>
    public static List<SourceRange> RangesOf(ClipCandidate clip)
    {
        var ranges = new List<SourceRange>();
        if (clip.KeptSegments.Count > 0)
        {
            foreach (var segment in clip.KeptSegments)
                ranges.Add(new SourceRange { Start = segment.StartSeconds, End = segment.EndSeconds });
        }
        else if (clip.End > clip.Start)
        {
            ranges.Add(new SourceRange { Start = clip.Start, End = clip.End });
        }
        return ranges;
    }

    /// <summary>Copies the source info of a clip (video, kept ranges) onto its upload queue item.</summary>
    public static void FillSource(YouTubeUploadItem item, ClipCandidate clip)
    {
        if (string.IsNullOrWhiteSpace(clip.SourceUrl)) return;
        item.SourceUrl = clip.SourceUrl;
        item.SourceTitle = clip.SourceTitle ?? string.Empty;
        item.SourceRanges = RangesOf(clip);
    }

    /// <summary>Takes the source info embedded in the rendered video, when the item has none yet.</summary>
    public static void ApplyMetadataSource(YouTubeUploadItem item, VideoMetadata metadata)
    {
        if (!string.IsNullOrWhiteSpace(item.SourceUrl) || string.IsNullOrWhiteSpace(metadata.SourceUrl)) return;
        item.SourceUrl = metadata.SourceUrl;
        item.SourceTitle = metadata.SourceTitle;
        item.SourceRanges = metadata.SourceRanges?.Select(range => new SourceRange { Start = range.Start, End = range.End }).ToList() ?? [];
    }

    // ------------------------------------------------------------------
    // Public API
    // ------------------------------------------------------------------

    /// <summary>Checks the imported clips against the logged moments. Never throws except on cancellation.</summary>
    public static async Task<CheckResult> CheckImportAsync(
        IEnumerable<ClipCandidate> clips, ITokenAccess? token, CancellationToken ct)
    {
        var result = new CheckResult();

        var byTab = new Dictionary<string, List<ClipCandidate>>(StringComparer.OrdinalIgnoreCase);
        foreach (var clip in clips)
        {
            if (string.IsNullOrWhiteSpace(clip.SourceUrl)) continue;
            if (!TryResolveTab(clip.TargetMarket, out var tab)) continue;
            if (!byTab.TryGetValue(tab, out var list))
            {
                list = new List<ClipCandidate>();
                byTab[tab] = list;
            }
            list.Add(clip);
        }
        if (byTab.Count == 0) return result;

        string? key = null;
        string? keyProblem = null;
        var activeToken = token;
        if (token is not null)
        {
            try
            {
                key = await ResolveAccountKeyAsync(token, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                keyProblem = $"ID akun Google tidak bisa diambil ({ex.Message})";
                activeToken = null;
            }
        }
        key ??= LoadLastAccount();
        if (key is null)
        {
            result.Notice = token is null
                ? "Belum terhubung ke Google dan belum ada data lokal, jadi cek momen terpakai dilewati. Tekan CONNECT YOUTUBE lalu impor ulang kalau mau dicek."
                : $"{keyProblem}. Cek momen terpakai dilewati.";
            return result;
        }

        var config = LoadConfig(key);
        if (!config.IsConfigured && activeToken is not null)
        {
            try
            {
                var created = await EnsureSpreadsheetAsync(config, activeToken, key, ct);
                if (created)
                {
                    result.Notice = $"Sheet log baru dibuat di Google Drive dan masih kosong, jadi belum ada yang dicek: {SpreadsheetUrl(config.SpreadsheetId)} Salin baris lama ke tab yang sesuai kalau mau dicek, lalu impor ulang.";
                    return result;
                }
                result.LogLines.Add("Cek momen terpakai: sheet log ditemukan di Drive.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                result.Notice = $"Sheet log tidak bisa disiapkan ({ex.Message}) Cek momen terpakai dilewati.";
                return result;
            }
        }

        var offlineReason = token is null
            ? "Belum terhubung ke Google (tekan CONNECT YOUTUBE dulu supaya sheet bisa dibaca)."
            : keyProblem;
        var notices = new List<string>();
        foreach (var pair in byTab)
        {
            var (rows, notice) = await LoadRowsForCheckAsync(config, pair.Key, activeToken, key, offlineReason, result, ct);
            if (notice is not null) notices.Add(notice);
            Compare(pair.Value, rows, result);
        }

        if (notices.Count > 0) result.Notice = string.Join(" ", notices.Distinct());
        return result;
    }

    public static string DescribeHits(CheckResult result)
    {
        var text = new StringBuilder();
        text.AppendLine($"{result.Hits.Count} momen bertabrakan dengan log yang sudah ada:");
        text.AppendLine();
        foreach (var hit in result.Hits.Take(8))
        {
            var where = hit.Row > 0 ? $"baris {hit.Row}" : "antrean (belum terkirim ke sheet)";
            var whole = hit.WholeVideo ? " [seluruh video diblok]" : string.Empty;
            text.AppendLine($"• {hit.ClipName}: {Shorten(hit.ClipTitle)}  ↔  {where}: {Shorten(hit.RowTitle)}{whole}");
        }
        if (result.Hits.Count > 8) text.AppendLine($"…dan {result.Hits.Count - 8} lainnya.");
        if (!string.IsNullOrWhiteSpace(result.Notice))
        {
            text.AppendLine();
            text.AppendLine(result.Notice);
        }
        text.AppendLine();
        text.Append("Tetap lanjutkan impor?");
        return text.ToString();
    }

    /// <summary>Appends the scheduled clip to the sheet. On failure the row is queued locally. Never throws except on cancellation.</summary>
    public static async Task<LogOutcome> AppendScheduledAsync(YouTubeUploadItem item, ITokenAccess? token, CancellationToken ct)
    {
        var videoId = ExtractVideoId(item.SourceUrl);
        if (videoId.Length == 0 || item.SourceRanges.Count == 0)
            return new LogOutcome($"Log sheet dilewati untuk {item.FileName}: info video sumber tidak ada (klip lama atau ditambah manual).", false);

        if (!TryResolveTab(item.TargetMarket, out var tab))
            return new LogOutcome($"Log sheet dilewati untuk {item.FileName}: market '{item.TargetMarket}' belum punya tab (hanya US dan ID).", false);

        var values = BuildRow(item, videoId);
        var row = new LogRow
        {
            Row = 0,
            Title = item.Title ?? string.Empty,
            VideoId = videoId,
            Ranges = item.SourceRanges.Select(range => new SourceRange { Start = range.Start, End = range.End }).ToList()
        };

        string? key = null;
        try
        {
            if (token is null) throw new InvalidOperationException("Belum terhubung ke Google.");
            key = await ResolveAccountKeyAsync(token, ct);
            var config = LoadConfig(key);
            if (!config.IsConfigured) await EnsureSpreadsheetAsync(config, token, key, ct);
            await WithHealAsync(config, token, key, ct, async () =>
            {
                await SendRowAsync(config, tab, values, token, ct);
                return true;
            });
            AddToCache(tab, row, key);
            return new LogOutcome(
                $"Dicatat ke sheet log (tab {tab}): {item.Title}",
                false,
                config.JustCreated ? SpreadsheetUrl(config.SpreadsheetId) : null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var pendingKey = key ?? LoadLastAccount() ?? UnresolvedKey;
            EnqueuePending(new PendingRow { Tab = tab, Values = values, Row = row }, pendingKey);
            AddToCache(tab, row, pendingKey);
            return new LogOutcome(
                $"PERINGATAN: gagal mencatat ke sheet ({ex.Message}) Baris disimpan lokal dan dikirim ulang saat upload atau import berikutnya.",
                true);
        }
    }

    /// <summary>Sends rows that were queued earlier. Returns a log message, or null when nothing was pending.</summary>
    public static async Task<string?> FlushPendingAsync(ITokenAccess? token, CancellationToken ct)
    {
        if (token is null)
        {
            var count = CountPendingForLastAccount();
            return count == 0 ? null : $"{count} baris log menunggu dikirim ke sheet (belum terhubung ke Google).";
        }

        string key;
        try
        {
            key = await ResolveAccountKeyAsync(token, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var count = CountPendingForLastAccount();
            return count == 0 ? null : $"{count} baris log masih menunggu, ID akun Google tidak bisa diambil ({ex.Message})";
        }

        AdoptUnresolvedPending(key);
        var pending = LoadPending(key);
        if (pending.Count == 0) return null;

        var config = LoadConfig(key);
        var remaining = new List<PendingRow>();
        var sent = 0;
        string? lastError = null;
        for (var i = 0; i < pending.Count; i++)
        {
            var queued = pending[i];
            try
            {
                if (!config.IsConfigured) await EnsureSpreadsheetAsync(config, token, key, ct);
                await WithHealAsync(config, token, key, ct, async () =>
                {
                    await SendRowAsync(config, queued.Tab, queued.Values, token, ct);
                    return true;
                });
                sent++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                SavePending(remaining.Concat(pending.Skip(i)).ToList(), key);
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                remaining.AddRange(pending.Skip(i));
                break;
            }
        }

        SavePending(remaining, key);
        return remaining.Count == 0
            ? $"{sent} baris log yang tertunda berhasil dikirim ke sheet."
            : $"{sent} baris log terkirim, {remaining.Count} masih menunggu ({lastError})";
    }

    public static string ExtractVideoId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return string.Empty;

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal)) host = host[4..];
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (host == "youtu.be") return segments.Length > 0 ? segments[0] : string.Empty;
        if (host is not ("youtube.com" or "m.youtube.com" or "music.youtube.com" or "youtube-nocookie.com"))
            return string.Empty;

        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0] == "v") return Uri.UnescapeDataString(kv[1]);
        }

        if (segments.Length >= 2 && segments[0] is "shorts" or "embed" or "live" or "v") return segments[1];
        return string.Empty;
    }

    // ------------------------------------------------------------------
    // Checking
    // ------------------------------------------------------------------

    private static async Task<(List<LogRow> Rows, string? Notice)> LoadRowsForCheckAsync(
        UsedMomentsConfig config, string tab, ITokenAccess? token, string key, string? offlineReason,
        CheckResult result, CancellationToken ct)
    {
        var reason = offlineReason;
        if (token is not null && config.IsConfigured)
        {
            try
            {
                var fetched = await WithHealAsync(config, token, key, ct, () => FetchRowsAsync(config, tab, token, ct));
                result.LogLines.Add($"Cek momen terpakai: tab {tab} dibaca, {fetched.Count} baris.");
                var merged = new List<LogRow>(fetched);
                foreach (var pending in LoadPending(key).Where(p => string.Equals(p.Tab, tab, StringComparison.OrdinalIgnoreCase)))
                    merged.Add(pending.Row);
                SaveCache(tab, merged, key);
                return (merged, config.JustCreated
                    ? $"Sheet log lama tidak bisa dibuka, jadi dibuat ulang di Google Drive dan masih kosong: {SpreadsheetUrl(config.SpreadsheetId)}"
                    : null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                reason = $"Sheet tidak bisa dibaca ({ex.Message})";
            }
        }

        reason ??= "Sheet log belum tersedia.";
        var cached = LoadCache(tab, key);
        if (cached is not null)
        {
            result.LogLines.Add($"Cek momen terpakai: memakai salinan lokal tab {tab} ({cached.Rows.Count} baris).");
            return (cached.Rows, $"{reason} Cek memakai salinan lokal dari {cached.FetchedAt.ToLocalTime():yyyy-MM-dd HH:mm}, mungkin belum yang terbaru.");
        }

        var pendingOnly = LoadPending(key)
            .Where(p => string.Equals(p.Tab, tab, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Row)
            .ToList();
        return (pendingOnly, $"{reason} Belum ada salinan lokal, jadi cek momen terpakai untuk tab {tab} belum lengkap.");
    }

    private static void Compare(IEnumerable<ClipCandidate> clips, List<LogRow> rows, CheckResult result)
    {
        foreach (var clip in clips)
        {
            var videoId = ExtractVideoId(clip.SourceUrl);
            if (videoId.Length == 0) continue;

            var mine = new List<(double Start, double End)>();
            if (clip.KeptSegments.Count > 0)
            {
                foreach (var segment in clip.KeptSegments) mine.Add((segment.StartSeconds, segment.EndSeconds));
            }
            else
            {
                mine.Add((clip.Start, clip.End));
            }

            var title = !string.IsNullOrWhiteSpace(clip.YouTubeTitle) ? clip.YouTubeTitle
                : !string.IsNullOrWhiteSpace(clip.Hook) ? clip.Hook
                : clip.Name;

            foreach (var row in rows)
            {
                if (!string.Equals(row.VideoId, videoId, StringComparison.OrdinalIgnoreCase)) continue;
                var whole = row.Ranges.Count == 0;
                var overlaps = whole || row.Ranges.Any(logged => mine.Any(m =>
                    m.Start < logged.End + ToleranceSeconds && logged.Start < m.End + ToleranceSeconds));
                if (overlaps) result.Hits.Add(new OverlapHit(clip.Name, title, row.Row, row.Title, whole));
            }
        }
    }

    // ------------------------------------------------------------------
    // Google account identity (Drive about.get)
    // ------------------------------------------------------------------

    /// <summary>Stable key of the signed-in Google account (Drive permissionId), cached for the life of the login.</summary>
    private static async Task<string> ResolveAccountKeyAsync(ITokenAccess token, CancellationToken ct)
    {
        lock (KeyGate)
        {
            if (ReferenceEquals(_keyedToken, token) && _keyedAccount is not null) return _keyedAccount;
        }

        var url = "https://www.googleapis.com/drive/v3/about?fields=" + Uri.EscapeDataString("user(permissionId)");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await SendAsync(request, token, ct);
        if (!response.IsSuccessStatusCode) throw await BuildExceptionAsync(response);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var permissionId = document.RootElement.GetProperty("user").GetProperty("permissionId").GetString();
        var key = SanitizeKey(permissionId);
        if (key.Length == 0) throw new InvalidOperationException("Google tidak mengembalikan ID akun.");

        lock (KeyGate)
        {
            _keyedToken = token;
            _keyedAccount = key;
        }
        SaveLastAccount(key);
        return key;
    }

    private static string SanitizeKey(string? id) => new((id ?? string.Empty).Where(char.IsLetterOrDigit).ToArray());

    private static string? LoadLastAccount()
    {
        lock (FileGate)
        {
            try
            {
                if (!File.Exists(LastAccountPath)) return null;
                var key = SanitizeKey(File.ReadAllText(LastAccountPath));
                return key.Length == 0 ? null : key;
            }
            catch
            {
                return null;
            }
        }
    }

    private static void SaveLastAccount(string key)
    {
        lock (FileGate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(LastAccountPath, key);
            }
            catch
            {
                // Only used as an offline fallback.
            }
        }
    }

    // ------------------------------------------------------------------
    // Google Drive / Sheets REST
    // ------------------------------------------------------------------

    private static string SheetUrl(string spreadsheetId, string tab, string cells, string suffix)
    {
        var range = Uri.EscapeDataString($"'{tab.Replace("'", "''")}'!{cells}");
        return $"https://sheets.googleapis.com/v4/spreadsheets/{Uri.EscapeDataString(spreadsheetId)}/values/{range}{suffix}";
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, ITokenAccess token, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", await token.GetAccessTokenForRequestAsync(cancellationToken: ct));
        return await Http.SendAsync(request, ct);
    }

    /// <summary>
    /// Runs a sheet operation. If Google says the saved spreadsheet is not reachable (404, or 403 for another account),
    /// the saved ID is dropped, the tracker is looked up (or created) again, and the operation is retried once.
    /// </summary>
    private static async Task<T> WithHealAsync<T>(
        UsedMomentsConfig config, ITokenAccess token, string key, CancellationToken ct, Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (SheetsApiException ex) when ((ex.Status is 403 or 404) && config.IsConfigured)
        {
            config.SpreadsheetId = string.Empty;
            SaveConfig(config, key);
            await EnsureSpreadsheetAsync(config, token, key, ct);
            return await action();
        }
    }

    /// <summary>
    /// Makes sure config.SpreadsheetId points at the tracker spreadsheet: finds the one this app created earlier
    /// (by name, via Drive), or creates a new one with the US, ID and RINGKAS tabs. Returns true when it was created.
    /// With drive.file, Drive only lists files this app created, so a hand-made sheet of the same name is never picked.
    /// </summary>
    private static async Task<bool> EnsureSpreadsheetAsync(UsedMomentsConfig config, ITokenAccess token, string key, CancellationToken ct)
    {
        if (config.IsConfigured) return false;

        var name = string.IsNullOrWhiteSpace(config.TrackerName) ? "Clipper98 Tracker" : config.TrackerName.Trim();
        var query = $"name = '{name.Replace("\\", "\\\\").Replace("'", "\\'")}' and mimeType = 'application/vnd.google-apps.spreadsheet' and trashed = false";
        var listUrl = "https://www.googleapis.com/drive/v3/files?q=" + Uri.EscapeDataString(query)
            + "&fields=" + Uri.EscapeDataString("files(id,name)") + "&orderBy=createdTime&pageSize=5";

        using (var listRequest = new HttpRequestMessage(HttpMethod.Get, listUrl))
        using (var listResponse = await SendAsync(listRequest, token, ct))
        {
            if (!listResponse.IsSuccessStatusCode) throw await BuildExceptionAsync(listResponse);
            using var listDocument = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync(ct));
            if (listDocument.RootElement.TryGetProperty("files", out var files) && files.GetArrayLength() > 0)
            {
                var existing = files[0].GetProperty("id").GetString();
                if (!string.IsNullOrWhiteSpace(existing))
                {
                    config.SpreadsheetId = existing;
                    SaveConfig(config, key);
                    return false;
                }
            }
        }

        var createBody = JsonSerializer.Serialize(new
        {
            properties = new { title = name },
            sheets = TabNames.Select(tabName => new { properties = new { title = tabName } }).ToList()
        });
        string newId;
        using (var createRequest = new HttpRequestMessage(HttpMethod.Post, "https://sheets.googleapis.com/v4/spreadsheets")
        {
            Content = new StringContent(createBody, Encoding.UTF8, "application/json")
        })
        using (var createResponse = await SendAsync(createRequest, token, ct))
        {
            if (!createResponse.IsSuccessStatusCode) throw await BuildExceptionAsync(createResponse);
            using var createDocument = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync(ct));
            newId = createDocument.RootElement.GetProperty("spreadsheetId").GetString() ?? string.Empty;
        }
        if (newId.Length == 0) throw new InvalidOperationException("Google tidak mengembalikan ID spreadsheet.");

        config.SpreadsheetId = newId;
        config.JustCreated = true;
        SaveConfig(config, key);

        // Header row for the US and ID tabs, same columns the Gemini skill reads. A failure here is not fatal.
        foreach (var headerTab in HeaderTabs)
        {
            try
            {
                var headerBody = JsonSerializer.Serialize(new { values = new List<string[]> { Header } });
                using var headerRequest = new HttpRequestMessage(HttpMethod.Put, SheetUrl(newId, headerTab, "A1:J1", "?valueInputOption=RAW"))
                {
                    Content = new StringContent(headerBody, Encoding.UTF8, "application/json")
                };
                using var headerResponse = await SendAsync(headerRequest, token, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // The user can type the header manually.
            }
        }

        return true;
    }

    private static async Task<List<LogRow>> FetchRowsAsync(UsedMomentsConfig config, string tab, ITokenAccess token, CancellationToken ct)
    {
        var url = SheetUrl(config.SpreadsheetId, tab, "A2:J", "?valueRenderOption=FORMATTED_VALUE");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await SendAsync(request, token, ct);
        if (!response.IsSuccessStatusCode) throw await BuildExceptionAsync(response);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var rows = new List<LogRow>();
        if (!document.RootElement.TryGetProperty("values", out var values)) return rows;

        var index = 0;
        foreach (var row in values.EnumerateArray())
        {
            var rowNumber = 2 + index++;
            var title = Cell(row, 3);
            var videoId = Cell(row, 4).Trim();
            if (videoId.Length == 0) videoId = ExtractVideoId(Cell(row, 5));
            if (videoId.Length == 0) continue;
            rows.Add(new LogRow { Row = rowNumber, Title = title, VideoId = videoId, Ranges = ParseRanges(Cell(row, 7)) });
        }
        return rows;
    }

    private static async Task SendRowAsync(
        UsedMomentsConfig config, string tab, IReadOnlyList<string> values, ITokenAccess token, CancellationToken ct)
    {
        var cells = new List<object>();
        for (var i = 0; i < values.Count; i++)
        {
            if (i == 8 && long.TryParse(values[i], NumberStyles.Integer, Inv, out var number)) cells.Add(number);
            else cells.Add(values[i]);
        }

        var url = SheetUrl(config.SpreadsheetId, tab, "A:J", ":append?valueInputOption=RAW&insertDataOption=INSERT_ROWS");
        var body = JsonSerializer.Serialize(new { values = new List<List<object>> { cells } });
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        using var response = await SendAsync(request, token, ct);
        if (!response.IsSuccessStatusCode) throw await BuildExceptionAsync(response);
    }

    private static async Task<SheetsApiException> BuildExceptionAsync(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        var detail = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("message", out var message))
                detail = message.GetString() ?? string.Empty;
        }
        catch
        {
            // Non-JSON error body; the status code alone is enough.
        }

        var text = status switch
        {
            401 => "Token Google ditolak (HTTP 401). Putuskan lalu hubungkan ulang YouTube.",
            403 => "Akses Google ditolak (HTTP 403). Pastikan izin Drive dicentang saat login Google, serta Google Drive API dan Google Sheets API sudah aktif di project Cloud.",
            404 => "Spreadsheet tidak ditemukan (HTTP 404). Dengan scope drive.file, app hanya bisa membuka sheet buatannya sendiri.",
            _ => $"HTTP {status}: {detail}"
        };
        return new SheetsApiException(status, text);
    }

    private static string Cell(JsonElement row, int index) =>
        row.ValueKind == JsonValueKind.Array && index < row.GetArrayLength() ? row[index].ToString() : string.Empty;

    // ------------------------------------------------------------------
    // Row building and timestamp text
    // ------------------------------------------------------------------

    private static List<string> BuildRow(YouTubeUploadItem item, string videoId)
    {
        var wib = item.PublishAt?.ToOffset(TimeSpan.FromHours(7));
        var date = wib is { } at ? at.ToString("yyyy-MM-dd", Inv) : string.Empty;

        var day = item.PublishDay?.Trim() ?? string.Empty;
        if (day.Length == 0 && wib is { } dayAt) day = DayNames[(int)dayAt.DayOfWeek];

        var slot = string.Empty;
        if (item.PublishSlot > 0)
            slot = wib is { } slotAt
                ? $"Slot {item.PublishSlot} ({slotAt.ToString("HH:mm", Inv)} WIB)"
                : $"Slot {item.PublishSlot}";

        var ordered = item.SourceRanges.OrderBy(range => range.Start).ToList();
        var timestamps = string.Join(", ", ordered.Select(range =>
            $"{FormatClock(Math.Floor(range.Start))} - {FormatClock(Math.Ceiling(range.End))}"));
        var duration = (int)ordered.Sum(range => Math.Max(0, Math.Ceiling(range.End) - Math.Floor(range.Start)));

        return
        [
            date,
            day,
            slot,
            item.Title ?? string.Empty,
            videoId,
            $"https://www.youtube.com/watch?v={videoId}",
            item.SourceTitle ?? string.Empty,
            timestamps,
            duration.ToString(Inv),
            "Scheduled"
        ];
    }

    private static string FormatClock(double seconds)
    {
        var total = Math.Max(0, (int)seconds);
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var secs = total % 60;
        return hours > 0
            ? $"{hours}:{minutes:00}:{secs:00}"
            : $"{minutes:00}:{secs:00}";
    }

    /// <summary>Parses text like "00:45 - 00:58, 06:50 - 07:04". Empty or unreadable text returns no ranges.</summary>
    private static List<SourceRange> ParseRanges(string text)
    {
        var ranges = new List<SourceRange>();
        foreach (Match match in RangePattern.Matches(text ?? string.Empty))
        {
            var start = ParseClock(match.Groups[1].Value);
            var end = ParseClock(match.Groups[2].Value);
            if (start >= 0 && end > start) ranges.Add(new SourceRange { Start = start, End = end });
        }
        return ranges;
    }

    private static double ParseClock(string text)
    {
        var parts = text.Split(':');
        if (parts.Length is < 2 or > 3) return -1;
        var numbers = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!int.TryParse(parts[i], NumberStyles.None, Inv, out numbers[i])) return -1;
        return parts.Length == 2
            ? numbers[0] * 60 + numbers[1]
            : numbers[0] * 3600 + numbers[1] * 60 + numbers[2];
    }

    private static string Shorten(string text)
    {
        text = (text ?? string.Empty).Trim();
        return text.Length <= 60 ? text : text[..57] + "...";
    }

    /// <summary>US and ID clips have their own tab. A clip without a market is treated as US.</summary>
    private static bool TryResolveTab(string? market, out string tab)
    {
        var key = string.IsNullOrWhiteSpace(market) ? "US" : market.Trim().ToUpperInvariant();
        tab = key is "US" or "ID" ? key : string.Empty;
        return tab.Length > 0;
    }

    // ------------------------------------------------------------------
    // Local files per Google account: config, cache of the last read, queue of unsent rows
    // ------------------------------------------------------------------

    private sealed class CacheTab
    {
        [JsonPropertyName("fetched_at")]
        public DateTimeOffset FetchedAt { get; set; }

        [JsonPropertyName("rows")]
        public List<LogRow> Rows { get; set; } = [];
    }

    private sealed class CacheFile
    {
        [JsonPropertyName("tabs")]
        public Dictionary<string, CacheTab> Tabs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static UsedMomentsConfig LoadConfig(string key)
    {
        lock (FileGate)
        {
            try
            {
                var path = PathFor(key, "config");
                if (!File.Exists(path))
                {
                    var created = new UsedMomentsConfig();
                    Directory.CreateDirectory(Folder);
                    File.WriteAllText(path, JsonSerializer.Serialize(created, Pretty));
                    return created;
                }
                return JsonSerializer.Deserialize<UsedMomentsConfig>(File.ReadAllText(path)) ?? new UsedMomentsConfig();
            }
            catch
            {
                return new UsedMomentsConfig();
            }
        }
    }

    private static void SaveConfig(UsedMomentsConfig config, string key)
    {
        lock (FileGate)
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(PathFor(key, "config"), JsonSerializer.Serialize(config, Pretty));
        }
    }

    private static CacheFile LoadCacheFile(string key)
    {
        try
        {
            var path = PathFor(key, "cache");
            if (!File.Exists(path)) return new CacheFile();
            var file = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path)) ?? new CacheFile();
            file.Tabs = new Dictionary<string, CacheTab>(file.Tabs ?? [], StringComparer.OrdinalIgnoreCase);
            return file;
        }
        catch
        {
            return new CacheFile();
        }
    }

    private static CacheTab? LoadCache(string tab, string key)
    {
        lock (FileGate)
        {
            return LoadCacheFile(key).Tabs.TryGetValue(tab, out var cached) ? cached : null;
        }
    }

    private static void SaveCache(string tab, List<LogRow> rows, string key)
    {
        lock (FileGate)
        {
            try
            {
                var file = LoadCacheFile(key);
                file.Tabs[tab] = new CacheTab { FetchedAt = DateTimeOffset.UtcNow, Rows = rows };
                Directory.CreateDirectory(Folder);
                File.WriteAllText(PathFor(key, "cache"), JsonSerializer.Serialize(file));
            }
            catch
            {
                // The cache is only a convenience for offline checks.
            }
        }
    }

    /// <summary>Adds a row to an existing local copy so offline checks see it. Does nothing when there is no copy yet.</summary>
    private static void AddToCache(string tab, LogRow row, string key)
    {
        lock (FileGate)
        {
            try
            {
                var file = LoadCacheFile(key);
                if (!file.Tabs.TryGetValue(tab, out var cached)) return;
                cached.Rows.Add(row);
                Directory.CreateDirectory(Folder);
                File.WriteAllText(PathFor(key, "cache"), JsonSerializer.Serialize(file));
            }
            catch
            {
                // The cache is only a convenience for offline checks.
            }
        }
    }

    private static List<PendingRow> LoadPending(string key)
    {
        lock (FileGate)
        {
            try
            {
                var path = PathFor(key, "pending");
                if (!File.Exists(path)) return [];
                return JsonSerializer.Deserialize<List<PendingRow>>(File.ReadAllText(path)) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    private static void SavePending(List<PendingRow> rows, string key)
    {
        lock (FileGate)
        {
            try
            {
                var path = PathFor(key, "pending");
                if (rows.Count == 0)
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                Directory.CreateDirectory(Folder);
                File.WriteAllText(path, JsonSerializer.Serialize(rows));
            }
            catch
            {
                // Nothing more can be done if the local queue cannot be written.
            }
        }
    }

    private static void EnqueuePending(PendingRow row, string key)
    {
        var pending = LoadPending(key);
        pending.Add(row);
        SavePending(pending, key);
    }

    private static int CountPendingForLastAccount()
    {
        var last = LoadLastAccount();
        return (last is null ? 0 : LoadPending(last).Count) + LoadPending(UnresolvedKey).Count;
    }

    /// <summary>Rows queued while the account was unknown go to the account that connects next.</summary>
    private static void AdoptUnresolvedPending(string key)
    {
        if (key == UnresolvedKey) return;
        var unresolved = LoadPending(UnresolvedKey);
        if (unresolved.Count == 0) return;
        var pending = LoadPending(key);
        pending.AddRange(unresolved);
        SavePending(pending, key);
        SavePending([], UnresolvedKey);
    }
}
