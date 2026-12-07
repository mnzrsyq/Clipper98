using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Clipper98;

/// <summary>
/// Compiles a COMPOSITE_JOB manifest into a 4-layer vertical video using Audio-First TTS Timeline,
/// auto-generated .ass subtitles, and FFmpeg filter_complex.
/// </summary>
public sealed class CompositeVideoCompiler
{
    private readonly TtsService _tts = new();

    public async Task<string> CompileJobAsync(
        CompositeJobManifest composite,
        CompositeClipJob job,
        IReadOnlyDictionary<string, string> sourcePaths,
        string outputPath,
        TtsOptions ttsOverride,
        bool skipColdOpening,
        RenderPerformanceOptions performance,
        IProgress<JobProgress> progress,
        CancellationToken ct,
        IReadOnlyDictionary<string, double>? sourceOffsets = null)
    {
        var ffmpeg = ProcessRunner.FindTool("ffmpeg")
            ?? throw new FileNotFoundException("ffmpeg.exe tidak ditemukan.");

        var activeSegments = job.Segments
            .Where(s => !(skipColdOpening && string.Equals(s.Role, "cold_opening", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (activeSegments.Count == 0)
            throw new InvalidOperationException($"Job '{job.ClipId}' tidak memiliki segmen aktif untuk dirender.");

        var workDir = Path.Combine(Path.GetTempPath(), "Clipper98", "composite", $"{job.ClipId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var canvas = composite.Canvas;
            var width = canvas.Width > 0 ? canvas.Width : 1080;
            var height = canvas.Height > 0 ? canvas.Height : 1920;
            var fps = canvas.Fps > 0 ? canvas.Fps : 30;
            var blurSigma = canvas.BgBlurSigma > 0 ? canvas.BgBlurSigma : 30;
            var brightness = canvas.BgBrightness;

            var effectiveTts = ResolveTtsOptions(composite.VoiceProfile, ttsOverride);
            var renderedSegments = new List<(string VideoPath, string AudioPath, double DurationSec, CompositeSegment Segment, double StartTimeSec)>();
            double timelineCursor = 0;

            for (var i = 0; i < activeSegments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var seg = activeSegments[i];
                progress.Report(JobProgress.Stage($"[{job.ClipId}] Segmen {i + 1}/{activeSegments.Count}: Generate TTS..."));

                var voPath = await _tts.GenerateAsync(seg.VoText, effectiveTts, progress, ct);
                if (string.IsNullOrWhiteSpace(voPath) || !File.Exists(voPath) || new FileInfo(voPath).Length <= 1024)
                {
                    var errMsg = $"[{job.ClipId}] Error: Output audio TTS tidak valid atau kosong ({voPath}).";
                    progress.Report(JobProgress.Stage(errMsg));
                    throw new InvalidOperationException(errMsg);
                }
                var voProbe = await MediaProbe.ProbeAsync(voPath, ct);
                var durationSec = voProbe.DurationSeconds ?? 0;
                if (durationSec <= 0.1) durationSec = Math.Max(1.0, seg.Anchor.EndSeconds - seg.Anchor.StartSeconds);
                if (string.Equals(seg.Role, "cold_opening", StringComparison.OrdinalIgnoreCase))
                    durationSec = Math.Min(3.0, durationSec);

                var segVideoPath = Path.Combine(workDir, $"seg_{i:D3}.mp4");
                progress.Report(JobProgress.Stage($"[{job.ClipId}] Segmen {i + 1}/{activeSegments.Count}: Render 4-layer ({seg.Pattern}, {durationSec:0.00}s)..."));

                await RenderSegmentVideoAsync(
                    ffmpeg, seg, sourcePaths, sourceOffsets, segVideoPath,
                    width, height, fps, blurSigma, brightness, durationSec, performance, ct);

                renderedSegments.Add((segVideoPath, voPath, durationSec, seg, timelineCursor));
                timelineCursor += durationSec;
            }

            // Concat video segments
            var videoConcatList = Path.Combine(workDir, "video_concat.txt");
            await File.WriteAllLinesAsync(videoConcatList,
                renderedSegments.Select(s => $"file '{s.VideoPath.Replace("'", "'\\''")}'"),
                new UTF8Encoding(false), ct);

            // Concat audio segments
            var audioConcatList = Path.Combine(workDir, "audio_concat.txt");
            await File.WriteAllLinesAsync(audioConcatList,
                renderedSegments.Select(s => $"file '{s.AudioPath.Replace("'", "'\\''")}'"),
                new UTF8Encoding(false), ct);

            var mergedVoPath = Path.Combine(workDir, "merged_vo.m4a");
            var audioConcatRes = await ProcessRunner.RunAsync(ffmpeg,
                ["-y", "-f", "concat", "-safe", "0", "-i", audioConcatList, "-c:a", "aac", "-b:a", "192k", mergedVoPath],
                workDir, null, ct);
            if (audioConcatRes.ExitCode != 0)
                throw new InvalidOperationException("Gagal menggabungkan audio VO: " + audioConcatRes.Tail(8));

            // Mix SFX if available
            var finalAudioPath = await MixSfxIfAvailableAsync(ffmpeg, mergedVoPath, renderedSegments, workDir, ct);

            // Mux video + final audio (without burning .ass; subtitle handled by Tab 1 Whisper pipeline)
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            var threads = performance.ResolveThreads().ToString(CultureInfo.InvariantCulture);

            progress.Report(JobProgress.Stage($"[{job.ClipId}] Finalisasi Intro Composite (4-layer + audio mix)..."));
            var finalRes = await ProcessRunner.RunAsync(ffmpeg,
            [
                "-y",
                "-f", "concat", "-safe", "0", "-i", videoConcatList,
                "-i", finalAudioPath,
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", "libx264", "-preset", performance.CpuPreset, "-crf", "20", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "192k",
                "-threads", threads,
                "-shortest",
                outputPath
            ], workDir, null, ct);

            if (finalRes.ExitCode != 0)
                throw new InvalidOperationException("Gagal merender final composite video: " + finalRes.Tail(10));

            progress.Report(JobProgress.Stage($"[{job.ClipId}] Selesai -> {Path.GetFileName(outputPath)}"));
            return outputPath;
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
        }
    }

    private static TtsOptions ResolveTtsOptions(CompositeVoiceProfile profile, TtsOptions uiOverride)
    {
        if (!string.IsNullOrWhiteSpace(uiOverride.Voice))
            return uiOverride;

        var provider = profile.Engine.Contains("fish", StringComparison.OrdinalIgnoreCase) ? "fish" : "edge";
        var rateStr = (profile.Rate ?? "+0%").Trim().TrimEnd('%');
        _ = int.TryParse(rateStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ratePercent);
        return new TtsOptions
        {
            Provider = provider,
            Voice = string.IsNullOrWhiteSpace(profile.VoiceId) ? "en-US-GuyNeural" : profile.VoiceId,
            RatePercent = ratePercent
        };
    }

    private static async Task RenderSegmentVideoAsync(
        string ffmpeg,
        CompositeSegment seg,
        IReadOnlyDictionary<string, string> sourcePaths,
        IReadOnlyDictionary<string, double>? sourceOffsets,
        string outputPath,
        int width,
        int height,
        int fps,
        double blurSigma,
        double brightness,
        double durationSec,
        RenderPerformanceOptions performance,
        CancellationToken ct)
    {
        if (!TryResolveSourceRange(seg.Anchor.SourceId, seg.Anchor.StartSeconds, seg.Anchor.EndSeconds, sourcePaths, sourceOffsets, out var anchorPath, out var anchorOffset)
            || !File.Exists(anchorPath))
            throw new FileNotFoundException($"Source '{seg.Anchor.SourceId}' tidak ditemukan untuk segmen {seg.SegId}.");

        var inv = CultureInfo.InvariantCulture;
        var dur = durationSec.ToString("0.000", inv);
        var anchorStart = Math.Max(0, seg.Anchor.StartSeconds - anchorOffset).ToString("0.000", inv);
        var anchorScale = seg.Anchor.Scale > 0 ? seg.Anchor.Scale : 1.0;

        var args = new List<string>
        {
            "-y",
            "-ss", anchorStart, "-t", dur, "-i", anchorPath
        };

        string overlayPath = string.Empty;
        double ovOffset = 0;
        var hasOverlay = seg.Overlay is not null
            && !string.IsNullOrWhiteSpace(seg.Overlay.SourceId)
            && TryResolveSourceRange(seg.Overlay.SourceId, seg.Overlay.StartSeconds, seg.Overlay.EndSeconds, sourcePaths, sourceOffsets, out overlayPath, out ovOffset)
            && File.Exists(overlayPath);

        if (hasOverlay)
        {
            var ovStart = Math.Max(0, seg.Overlay!.StartSeconds - ovOffset).ToString("0.000", inv);
            args.AddRange(["-ss", ovStart, "-t", dur, "-i", overlayPath]);
        }
        var v1 = $"[0:v]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},gblur=sigma={blurSigma.ToString("0.##", inv)},eq=brightness={brightness.ToString("0.##", inv)}[v1]";
        string filterComplex;

        var pattern = (seg.Pattern ?? "center_hero").ToLowerInvariant();
        if (pattern == "split_screen" && hasOverlay)
        {
            var halfH = (height - 8) / 2; // 956 for 1920
            var v2 = $"[0:v]scale={width}:{halfH}:force_original_aspect_ratio=increase,crop={width}:{halfH}[v2]";
            var v3 = $"[1:v]scale={width}:{halfH}:force_original_aspect_ratio=increase,crop={width}:{halfH}[v3]";
            filterComplex = $"{v1};{v2};{v3};[v1][v2]overlay=0:0[tmp1];[tmp1][v3]overlay=0:{halfH + 8}[vout]";
        }
        else if (pattern == "pip_card" && hasOverlay)
        {
            var v2W = (int)Math.Round(width * 0.9);
            var v2H = (int)Math.Round(810 * 0.9);
            var v2X = (width - v2W) / 2;
            var v2Y = 640;
            var v2 = $"[0:v]scale={v2W}:{v2H}:force_original_aspect_ratio=increase,crop={v2W}:{v2H}[v2]";
            var v3 = $"[1:v]scale=800:450:force_original_aspect_ratio=increase,crop=800:450,pad=808:458:4:4:white@0.85[v3]";
            filterComplex = $"{v1};{v2};{v3};[v1][v2]overlay={v2X}:{v2Y}[tmp1];[tmp1][v3]overlay=(W-w)/2:150[vout]";
        }
        else
        {
            // center_hero (V1 + V2 4:3 centered at y=555)
            var scaledW = (int)Math.Round(width * anchorScale);
            var scaledH = (int)Math.Round(810 * anchorScale);
            var v2 = $"[0:v]scale={scaledW}:{scaledH}:force_original_aspect_ratio=increase,crop={width}:810[v2]";
            filterComplex = $"{v1};{v2};[v1][v2]overlay=0:555[vout]";
        }

        args.AddRange([
            "-filter_complex", filterComplex,
            "-map", "[vout]",
            "-r", fps.ToString(inv),
            "-t", dur,
            "-an",
            "-c:v", "libx264", "-preset", performance.CpuPreset, "-crf", "20", "-pix_fmt", "yuv420p",
            outputPath
        ]);

        var res = await ProcessRunner.RunAsync(ffmpeg, args, Path.GetDirectoryName(outputPath)!, null, ct);
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"Gagal merender segmen {seg.SegId}: {res.Tail(8)}");
    }

    private static bool TryResolveSourceRange(
        string sourceId,
        double startSeconds,
        double endSeconds,
        IReadOnlyDictionary<string, string> sourcePaths,
        IReadOnlyDictionary<string, double>? sourceOffsets,
        out string path,
        out double offset)
    {
        var prefix = sourceId + "@";
        foreach (var kvp in sourcePaths)
        {
            if (!kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var span = kvp.Key.AsSpan(prefix.Length);
            var dashIdx = span.IndexOf('-');
            if (dashIdx <= 0) continue;
            if (double.TryParse(span[..dashIdx], NumberStyles.Float, CultureInfo.InvariantCulture, out var dlStart)
                && double.TryParse(span[(dashIdx + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var dlEnd)
                && startSeconds >= dlStart - 0.5 && endSeconds <= dlEnd + 0.5)
            {
                path = kvp.Value;
                offset = sourceOffsets is not null && sourceOffsets.TryGetValue(kvp.Key, out var o) ? o : dlStart;
                return true;
            }
        }

        if (sourcePaths.TryGetValue(sourceId, out var fallbackPath))
        {
            path = fallbackPath;
            offset = sourceOffsets is not null && sourceOffsets.TryGetValue(sourceId, out var o) ? o : 0;
            return true;
        }

        path = string.Empty;
        offset = 0;
        return false;
    }

    private static async Task<string> MixSfxIfAvailableAsync(
        string ffmpeg,
        string mergedVoPath,
        List<(string VideoPath, string AudioPath, double DurationSec, CompositeSegment Segment, double StartTimeSec)> segments,
        string workDir,
        CancellationToken ct)
    {
        var sfxDir = Path.Combine(AppContext.BaseDirectory, "assets", "sfx");
        var sfxInputs = new List<(string Path, long DelayMs)>();

        foreach (var seg in segments)
        {
            if (string.IsNullOrWhiteSpace(seg.Segment.Sfx)) continue;
            var wav = Path.Combine(sfxDir, seg.Segment.Sfx + ".wav");
            var mp3 = Path.Combine(sfxDir, seg.Segment.Sfx + ".mp3");
            var found = File.Exists(wav) ? wav : File.Exists(mp3) ? mp3 : null;
            if (found is not null)
                sfxInputs.Add((found, (long)Math.Round(seg.StartTimeSec * 1000)));
        }

        if (sfxInputs.Count == 0) return mergedVoPath;

        var args = new List<string> { "-y", "-i", mergedVoPath };
        var filterParts = new List<string> { "[0:a]volume=1.2[vo_main]" };
        var mixLabels = new List<string> { "[vo_main]" };

        for (var i = 0; i < sfxInputs.Count; i++)
        {
            args.AddRange(["-i", sfxInputs[i].Path]);
            var idx = i + 1;
            var delay = sfxInputs[i].DelayMs;
            filterParts.Add($"[{idx}:a]adelay={delay}|{delay},volume=0.35[sfx{i}]");
            mixLabels.Add($"[sfx{i}]");
        }

        filterParts.Add($"{string.Join("", mixLabels)}amix=inputs={mixLabels.Count}:duration=first:dropout_transition=2:normalize=0[aout]");
        var mixedPath = Path.Combine(workDir, "mixed_audio.m4a");

        args.AddRange([
            "-filter_complex", string.Join(";", filterParts),
            "-map", "[aout]",
            "-c:a", "aac", "-b:a", "192k",
            mixedPath
        ]);

        var res = await ProcessRunner.RunAsync(ffmpeg, args, workDir, null, ct);
        return res.ExitCode == 0 ? mixedPath : mergedVoPath;
    }

    private static void WriteCompositeAss(
        string assPath,
        List<(string VideoPath, string AudioPath, double DurationSec, CompositeSegment Segment, double StartTimeSec)> segments,
        int width,
        int height)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {width}");
        sb.AppendLine($"PlayResY: {height}");
        sb.AppendLine("WrapStyle: 2");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine("Style: Default,Arial,62,&H00FFFFFF,&H0000FFFF,&H00000000,&H80000000,-1,0,0,0,100,100,0,0,1,4,2,2,60,60,260,1");
        sb.AppendLine("Style: Badge,Arial,44,&H00000000,&H0000FFFF,&H0000FFFF,&H0000FFFF,-1,0,0,0,100,100,0,0,3,12,0,8,40,40,90,1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");

        foreach (var seg in segments)
        {
            var start = FormatAssTime(seg.StartTimeSec);
            var end = FormatAssTime(seg.StartTimeSec + seg.DurationSec);
            var text = (seg.Segment.VoText ?? string.Empty).Replace("\r", " ").Replace("\n", "\\N");
            sb.AppendLine($"Dialogue: 0,{start},{end},Default,,0,0,0,,{text}");

            if (!string.IsNullOrWhiteSpace(seg.Segment.BadgeText))
            {
                var badge = seg.Segment.BadgeText.Replace("\r", " ").Replace("\n", " ");
                sb.AppendLine($"Dialogue: 1,{start},{end},Badge,,0,0,0,,{badge}");
            }
        }

        File.WriteAllText(assPath, sb.ToString(), new UTF8Encoding(false));
    }

    private static string FormatAssTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}.{ts.Milliseconds / 10:D2}";
    }
}
