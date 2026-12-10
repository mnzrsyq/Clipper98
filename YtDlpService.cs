using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clipper98;

/// <summary>Semua urusan yt-dlp: membaca info video dan mengunduh satu bagian video.</summary>
public sealed class YtDlpService
{
    // Tuas percobaan: ubah ke false untuk membandingkan kecepatan unduh tanpa re-encode di titik potong.
    // Catatan: tanpa ini, awal klip bisa mundur sampai satu keyframe dari titik yang diminta.
    private static readonly bool ForceKeyframesAtCuts = false;

    // 2160p dipilih dulu kalau ada (hanya tersedia sebagai DASH VP9/AV1, bukan HLS), lalu jalur HLS 1080p yang lama.
    // fps tidak dibatasi supaya fps sumber dipertahankan.
    private const string FormatSelector =
        "bestvideo[height>1080][height<=2160]+bestaudio/bestvideo[height<=1080][vcodec^=avc1][protocol^=m3u8]+bestaudio[protocol^=m3u8]/bestvideo[height<=1080][protocol^=m3u8]+bestaudio[protocol^=m3u8]/bestvideo[height<=1080][vcodec^=avc1][ext=mp4]+bestaudio[ext=m4a]/best[height<=1080]";

    // Jalur aman: hanya HLS/H.264 1080p. Dipakai ulang bila n-challenge YouTube gagal diselesaikan
    // (format DASH 4K/AV1 jadi di-throttle atau HTTP 400) atau unduhan macet.
    private const string SafeFormatSelector =
        "bestvideo[height<=1080][vcodec^=avc1][protocol^=m3u8]+bestaudio[protocol^=m3u8]/bestvideo[height<=1080][protocol^=m3u8]+bestaudio[protocol^=m3u8]/bestvideo[height<=1080][vcodec^=avc1][ext=mp4]+bestaudio[ext=m4a]/best[height<=1080]";

    // Unduhan dianggap macet bila yt-dlp/FFmpeg tidak mengeluarkan satu baris pun selama ini.
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(12);
    private static readonly SemaphoreSlim UpdateLock = new(1, 1);
    private static bool _updateChecked;

    // yt-dlp lama tidak mengenal --remote-components; setelah ditolak sekali, jangan dipakai lagi.
    private static bool _remoteComponentsUnsupported;

    private static readonly Regex NumberPattern = new(@"\d+(?:[.,]\d+)?", RegexOptions.Compiled);
    private static readonly Regex FfmpegTime = new(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex FfmpegSpeed = new(@"speed=\s*([\d.]+)x", RegexOptions.Compiled);

    /// <summary>Argumen JS-challenge YouTube. Solver dari GitHub dipakai bila solver bawaan yt-dlp.exe sudah usang.</summary>
    private static IEnumerable<string> ChallengeArgs() =>
        _remoteComponentsUnsupported
            ? ["--js-runtimes", "node"]
            : ["--js-runtimes", "node", "--remote-components", "ejs:github"];

    private static bool IsUnknownOption(ProcessResult result) =>
        (result.Error + result.Output).Contains("no such option", StringComparison.OrdinalIgnoreCase)
        && (result.Error + result.Output).Contains("remote-components", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Memperbarui yt-dlp.exe (paling lama sekali per 12 jam). Penyebab utama "n challenge solving failed":
    /// yt-dlp lama tidak cocok dengan player YouTube terbaru. Kegagalan update diabaikan.
    /// </summary>
    public static async Task EnsureUpToDateAsync(CancellationToken ct)
    {
        if (_updateChecked) return;
        await UpdateLock.WaitAsync(ct);
        try
        {
            if (_updateChecked) return;
            _updateChecked = true;
            var ytdlp = ProcessRunner.FindTool("yt-dlp");
            if (ytdlp is null) return;
            var marker = Path.Combine(Path.GetDirectoryName(ytdlp)!, ".yt-dlp-update-check");
            try
            {
                if (File.Exists(marker) && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < UpdateInterval) return;
            }
            catch { /* abaikan */ }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(90));
            try
            {
                var result = await ProcessRunner.RunAsync(ytdlp, ["-U", "--no-warnings"], cancellationToken: timeout.Token);
                if (result.ExitCode == 0) File.WriteAllText(marker, DateTime.UtcNow.ToString("O"));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* update terlalu lama; lanjut */ }
            catch (OperationCanceledException) { throw; }
            catch { /* offline atau exe tidak bisa menimpa dirinya; lanjut dengan versi sekarang */ }
        }
        finally { UpdateLock.Release(); }
    }

    private static async Task<ProcessResult> RunWithChallengeArgsAsync(
        string ytdlp, Func<IEnumerable<string>, List<string>> buildArgs, string? workDir, CancellationToken ct)
    {
        var result = await ProcessRunner.RunAsync(ytdlp, buildArgs(ChallengeArgs()), workDir, cancellationToken: ct);
        if (result.ExitCode != 0 && !_remoteComponentsUnsupported && IsUnknownOption(result))
        {
            _remoteComponentsUnsupported = true;
            result = await ProcessRunner.RunAsync(ytdlp, buildArgs(ChallengeArgs()), workDir, cancellationToken: ct);
        }
        return result;
    }

    public async Task<(string Title, double Duration)> GetInfoAsync(string url, CancellationToken ct)
    {
        var ytdlp = ProcessRunner.RequireTool("yt-dlp");
        await EnsureUpToDateAsync(ct);
        var result = await RunWithChallengeArgsAsync(
            ytdlp,
            js => [.. js, "--no-playlist", "--skip-download", "--dump-single-json", "--no-warnings", "--no-progress", url],
            null, ct);
        if (result.ExitCode != 0) throw new InvalidOperationException("Could not read the video. " + result.LastLine);

        using var document = JsonDocument.Parse(result.Output);
        var root = document.RootElement;
        var title = root.TryGetProperty("title", out var titleNode) && titleNode.ValueKind == JsonValueKind.String
            ? titleNode.GetString() ?? "Video YouTube"
            : "Video YouTube";
        var duration = root.TryGetProperty("duration", out var durationNode) && durationNode.ValueKind == JsonValueKind.Number
            ? durationNode.GetDouble()
            : 0;
        return (title, duration);
    }

    /// <summary>Downloads one matching YouTube subtitle track without downloading the video.</summary>
    public async Task<SubtitleDownload?> DownloadSubtitleAsync(
        string url, string language, string workDir, CancellationToken ct)
    {
        var ytdlp = ProcessRunner.RequireTool("yt-dlp");
        await EnsureUpToDateAsync(ct);
        var info = await RunWithChallengeArgsAsync(
            ytdlp,
            js => [.. js, "--no-playlist", "--skip-download", "--dump-single-json", "--no-warnings", "--no-progress", url],
            workDir, ct);
        if (info.ExitCode != 0) throw new InvalidOperationException("Could not read the YouTube subtitle list. " + info.LastLine);

        using var document = JsonDocument.Parse(info.Output);
        var choice = ChooseSubtitle(document.RootElement, language);
        if (choice is null) return null;

        var outputTemplate = Path.Combine(workDir, "youtube-subtitles.%(ext)s");
        var result = await RunWithChallengeArgsAsync(
            ytdlp,
            js => [.. js,
                "--no-playlist", "--skip-download", "--no-warnings", "--no-progress",
                choice.IsAutomatic ? "--write-auto-subs" : "--write-subs",
                "--sub-langs", choice.Language,
                "--sub-format", "vtt/srt/best",
                "--convert-subs", "vtt",
                "-o", outputTemplate,
                url],
            workDir, ct);
        if (result.ExitCode != 0) throw new InvalidOperationException("Could not download YouTube subtitles. " + result.LastLine);

        var subtitlePath = Directory.EnumerateFiles(workDir, "youtube-subtitles*.vtt").FirstOrDefault()
            ?? Directory.EnumerateFiles(workDir, "youtube-subtitles*.srt").FirstOrDefault();
        return subtitlePath is null ? null : new SubtitleDownload(subtitlePath, choice.Language, choice.IsAutomatic);
    }

    private static SubtitleChoice? ChooseSubtitle(JsonElement root, string requestedLanguage)
    {
        var manual = GetSubtitleLanguages(root, "subtitles", isAutomatic: false);
        var automatic = GetSubtitleLanguages(root, "automatic_captions", isAutomatic: true);
        var requested = requestedLanguage.Trim();

        if (requested.Equals("id", StringComparison.OrdinalIgnoreCase)
            || requested.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            return FindLanguage(manual, requested) ?? FindLanguage(automatic, requested);
        }

        var sourceLanguage = ReadString(root, "language") ?? ReadString(root, "language_code");
        if (!string.IsNullOrWhiteSpace(sourceLanguage))
        {
            var sourceTrack = FindLanguage(manual, sourceLanguage) ?? FindLanguage(automatic, sourceLanguage);
            if (sourceTrack is not null) return sourceTrack;
        }

        return manual.FirstOrDefault(IsOriginalTrack)
            ?? automatic.FirstOrDefault(IsOriginalTrack)
            ?? (manual.Concat(automatic).Select(track => track.Language).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1
                ? manual.FirstOrDefault() ?? automatic.FirstOrDefault()
                : null);
    }

    private static List<SubtitleChoice> GetSubtitleLanguages(JsonElement root, string property, bool isAutomatic)
    {
        if (!root.TryGetProperty(property, out var languages) || languages.ValueKind != JsonValueKind.Object) return [];
        return languages.EnumerateObject()
            .Where(item => !item.Name.Contains("live_chat", StringComparison.OrdinalIgnoreCase))
            .Select(item => new SubtitleChoice(item.Name, isAutomatic))
            .OrderBy(track => IsOriginalTrack(track) ? 0 : 1)
            .ToList();
    }

    private static SubtitleChoice? FindLanguage(IEnumerable<SubtitleChoice> choices, string requested)
    {
        var requestedBase = BaseLanguage(requested);
        return choices
            .Where(track => BaseLanguage(track.Language).Equals(requestedBase, StringComparison.OrdinalIgnoreCase))
            .OrderBy(track => IsOriginalTrack(track) ? 0 : 1)
            .FirstOrDefault();
    }

    private static string BaseLanguage(string language) =>
        language.Split('-', '_', '.')[0];

    private static bool IsOriginalTrack(SubtitleChoice track) =>
        track.Language.EndsWith("-orig", StringComparison.OrdinalIgnoreCase)
        || track.Language.EndsWith("_orig", StringComparison.OrdinalIgnoreCase)
        || track.Language.EndsWith(".orig", StringComparison.OrdinalIgnoreCase);

    private static string? ReadString(JsonElement root, string property) =>
        root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Mengunduh rentang [start, end] detik. Mengembalikan path file mp4 hasil unduhan.</summary>
    public async Task<string> DownloadSectionAsync(
        string url, double start, double end, string destination, string workDir,
        Action<JobProgress> report, CancellationToken ct)
    {
        var ytdlp = ProcessRunner.RequireTool("yt-dlp");
        await EnsureUpToDateAsync(ct);
        var sectionLength = Math.Max(1, end - start);

        // Percobaan 1: selector lengkap (boleh 4K). Bila n-challenge gagal atau unduhan macet,
        // percobaan 2 memakai jalur HLS 1080p yang terbukti stabil.
        var (result, fallbackNeeded, stalled) = await RunDownloadAttemptAsync(
            ytdlp, FormatSelector, allowEarlyAbort: true, url, start, end, destination, workDir, sectionLength, report, ct);

        if (fallbackNeeded || stalled || (result.ExitCode != 0 && !File.Exists(destination)))
        {
            report(JobProgress.Stage(stalled
                ? "Download stalled; retrying with the stable 1080p stream..."
                : "YouTube challenge failed; retrying with the stable 1080p stream..."));
            CleanupPartial(destination, workDir);
            (result, _, stalled) = await RunDownloadAttemptAsync(
                ytdlp, SafeFormatSelector, allowEarlyAbort: false, url, start, end, destination, workDir, sectionLength, report, ct);
            if (stalled)
                throw new InvalidOperationException(
                    "The download stalled and was stopped. Check your internet connection and update yt-dlp.exe in the tools folder.");
        }

        if (result.ExitCode != 0) throw new InvalidOperationException("Could not download the clip. " + result.Tail());

        var downloaded = File.Exists(destination) ? destination : Directory.EnumerateFiles(workDir, "*.mp4").FirstOrDefault()
            ?? throw new InvalidOperationException("The clip video could not be found after download.");

        var size = new FileInfo(downloaded).Length;
        if (size < 20_000)
            throw new InvalidOperationException($"The download produced an empty file ({size} bytes). yt-dlp log: {result.Tail(8)}");
        return downloaded;
    }

    private async Task<(ProcessResult Result, bool ChallengeFailed, bool Stalled)> RunDownloadAttemptAsync(
        string ytdlp, string formatSelector, bool allowEarlyAbort, string url, double start, double end,
        string destination, string workDir, double sectionLength, Action<JobProgress> report, CancellationToken ct)
    {
        for (var pass = 0; pass < 2; pass++)
        {
            var args = new List<string>(ChallengeArgs());
            args.AddRange([
                "--no-playlist", "-N", "4", "--newline",
                "--socket-timeout", "30", "--retries", "5", "--fragment-retries", "5",
                "--progress-template",
                "download:CLIPPER|%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s|%(progress._downloaded_bytes_str)s",
                "-f", formatSelector,
                "--download-sections", $"*{Seconds(start)}-{Seconds(end)}"
            ]);
            if (ForceKeyframesAtCuts) args.Add("--force-keyframes-at-cuts");
            args.AddRange(["--merge-output-format", "mp4", "-o", destination, url]);

            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var lastActivity = Environment.TickCount64;
            var challengeFailed = false;
            var stalled = false;

            void OnLine(string line)
            {
                Interlocked.Exchange(ref lastActivity, Environment.TickCount64);
                if (line.Contains("n challenge solving failed", StringComparison.OrdinalIgnoreCase))
                {
                    challengeFailed = true;
                    // Format DASH/4K tanpa n-challenge pasti di-throttle: batalkan sekarang, jangan menunggu menit-menit.
                    if (allowEarlyAbort) attempt.Cancel();
                }
                HandleLine(line, sectionLength, report);
            }

            var watchdog = Task.Run(async () =>
            {
                while (!attempt.IsCancellationRequested)
                {
                    try { await Task.Delay(5000, attempt.Token); } catch (OperationCanceledException) { return; }
                    if (Environment.TickCount64 - Interlocked.Read(ref lastActivity) > StallTimeout.TotalMilliseconds)
                    {
                        stalled = true;
                        attempt.Cancel();
                        return;
                    }
                }
            });

            ProcessResult result;
            try
            {
                result = await ProcessRunner.RunAsync(ytdlp, args, workDir, OnLine, attempt.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Dibatalkan oleh kita sendiri (challenge gagal / macet), bukan oleh pengguna.
                return (new ProcessResult(-1, string.Empty, "yt-dlp attempt aborted"), challengeFailed, stalled);
            }
            finally
            {
                attempt.Cancel();
                try { await watchdog; } catch { /* abaikan */ }
            }

            if (result.ExitCode != 0 && !_remoteComponentsUnsupported && IsUnknownOption(result))
            {
                _remoteComponentsUnsupported = true;
                continue;
            }
            return (result, challengeFailed, stalled);
        }
        throw new InvalidOperationException("yt-dlp rejected its command-line options.");
    }

    private static void CleanupPartial(string destination, string workDir)
    {
        try
        {
            foreach (var path in new[] { destination + ".part", destination + ".ytdl", destination })
                if (File.Exists(path) && (path != destination || new FileInfo(path).Length <= 20_000)) File.Delete(path);
            foreach (var part in Directory.EnumerateFiles(workDir, Path.GetFileName(destination) + "*.part")) File.Delete(part);
        }
        catch { /* file sedang dipakai; yt-dlp akan menimpanya */ }
    }

    private static void HandleLine(string line, double sectionLength, Action<JobProgress> report)
    {
        const string message = "Downloading the selected video segment...";

        if (line.StartsWith("CLIPPER|", StringComparison.Ordinal))
        {
            var fields = line.Split('|');
            if (fields.Length < 4) return;
            report(JobProgress.Download(
                message,
                ParsePercent(fields[1]),
                fields.Length > 4 ? Clean(fields[4]) : null,
                Clean(fields[2]),
                Clean(fields[3])));
            return;
        }

        // Cadangan: bila unduhan dipegang FFmpeg dan yt-dlp tidak memberi persen, baca statistik "time=" dari FFmpeg.
        var time = FfmpegTime.Match(line);
        if (!time.Success)
        {
            if (!string.IsNullOrWhiteSpace(line))
                report(JobProgress.Stage("yt-dlp: " + (line.Length > 300 ? line[..300] + "..." : line.Trim())));
            return;
        }
        var seconds = int.Parse(time.Groups[1].Value, CultureInfo.InvariantCulture) * 3600
                      + int.Parse(time.Groups[2].Value, CultureInfo.InvariantCulture) * 60
                      + double.Parse(time.Groups[3].Value, CultureInfo.InvariantCulture);
        var speed = FfmpegSpeed.Match(line);
        report(JobProgress.Download(
            message,
            Math.Clamp(seconds / sectionLength * 100, 0, 100),
            speed: speed.Success ? speed.Groups[1].Value + "x" : null));
    }

    private static double? ParsePercent(string text)
    {
        var match = NumberPattern.Match(text);
        if (!match.Success) return null;
        return double.TryParse(match.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? Math.Clamp(value, 0, 100)
            : null;
    }

    /// <summary>yt-dlp menulis "N/A", "NA" atau "Unknown..." untuk nilai yang belum diketahui.</summary>
    private static string? Clean(string text)
    {
        var value = text.Trim();
        if (value.Length == 0) return null;
        if (value.StartsWith("N/A", StringComparison.OrdinalIgnoreCase)) return null;
        if (value.StartsWith("NA", StringComparison.OrdinalIgnoreCase)) return null;
        if (value.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)) return null;
        return value;
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private sealed record SubtitleChoice(string Language, bool IsAutomatic);
}

public sealed record SubtitleDownload(string Path, string Language, bool IsAutomatic);