using System.Globalization;
using System.IO;
using System.Text;

namespace Clipper98;

public sealed class CompositeVideoCompiler
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public async Task CompileJobAsync(
        CompositeJobManifest manifest,
        CompositeClipJob job,
        IReadOnlyDictionary<string, string> sourcePaths,
        string outputPath,
        TtsOptions ttsOptions,
        bool skipColdOpening,
        RenderPerformanceOptions performance,
        IProgress<JobProgress> progress,
        CancellationToken ct,
        IReadOnlyDictionary<string, double>? sourceOffsets = null,
        string sequenceRatio = "9:16",
        string contentAreaRatio = "9:16")
    {
        if (job.Segments is null || job.Segments.Count == 0)
            throw new InvalidOperationException($"Job '{job.ClipId}' tidak memiliki segmen composite.");

        var ffmpeg = ProcessRunner.FindTool("ffmpeg")
            ?? throw new FileNotFoundException("ffmpeg.exe tidak ditemukan.");

        var workDir = Path.Combine(Path.GetTempPath(), "Clipper98", "composite_compile", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            var canvasWidth = manifest.Canvas?.Width > 0 ? manifest.Canvas.Width : 1080;
            var canvasHeight = manifest.Canvas?.Height > 0 ? manifest.Canvas.Height : 1920;
            var fps = manifest.Canvas?.Fps is > 0 ? manifest.Canvas.Fps : 30;
            var fpsStr = fps.ToString("0.###", Inv);

            var segmentPaths = new List<string>();
            var ttsService = new TtsService();

            for (var i = 0; i < job.Segments.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var seg = job.Segments[i];
                var segIndex = i + 1;
                progress.Report(JobProgress.Stage($"[{job.ClipId}] Merender layer intro {segIndex}/{job.Segments.Count} ({seg.LayoutMode})..."));

                // 1. Resolve VO TTS jika ada
                string? voWavPath = null;
                double? voDuration = null;
                if (!skipColdOpening && !string.IsNullOrWhiteSpace(seg.VoiceOver))
                {
                    var effectiveTts = ResolveEffectiveTts(ttsOptions, manifest.VoiceProfile);
                    var generatedPath = await ttsService.GenerateAsync(seg.VoiceOver.Trim(), effectiveTts, new Progress<JobProgress>(), ct);
                    if (!File.Exists(generatedPath) || new FileInfo(generatedPath).Length <= 1024)
                        throw new InvalidOperationException($"[{job.ClipId}] Error: Output audio TTS tidak valid atau kosong ({generatedPath}).");
                    voWavPath = generatedPath;
                    voDuration = (await MediaProbe.ProbeAsync(generatedPath, ct)).DurationSeconds;
                }

                // Tentukan durasi segmen: ikuti VO jika lebih panjang dari durasi default, atau minimal 1.2s (maks 3.0s untuk cold_opening)
                var baseDuration = Math.Max(0.8, seg.DurationSeconds > 0 ? seg.DurationSeconds : (seg.Anchor.EndSeconds - seg.Anchor.StartSeconds));
                var segDuration = voDuration is > 0
                    ? Math.Max(baseDuration, Math.Min(4.5, voDuration.Value + 0.15))
                    : baseDuration;
                if (segIndex == 0)
                    segDuration = Math.Min(3.0, segDuration);

                var segOutPath = Path.Combine(workDir, $"seg_{segIndex:00}.mp4");
                await RenderSingleCompositeSegmentAsync(
                    ffmpeg,
                    seg,
                    segDuration,
                    canvasWidth,
                    canvasHeight,
                    fpsStr,
                    contentAreaRatio,
                    sourcePaths,
                    sourceOffsets,
                    voWavPath,
                    ttsOptions,
                    performance,
                    workDir,
                    segOutPath,
                    ct);

                segmentPaths.Add(segOutPath);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

            if (segmentPaths.Count == 1)
            {
                File.Copy(segmentPaths[0], outputPath, overwrite: true);
                return;
            }

            // Gabungkan semua segmen intro jika lebih dari 1
            var concatListPath = Path.Combine(workDir, "intro_concat.txt");
            var lines = segmentPaths.Select(p => $"file '{p.Replace("'", "'\\''")}'");
            await File.WriteAllLinesAsync(concatListPath, lines, Encoding.UTF8, ct);

            var concatArgs = new List<string>
            {
                "-y",
                "-f", "concat",
                "-safe", "0",
                "-i", concatListPath,
                "-c:v", "libx264",
                "-preset", performance.CpuPreset,
                "-crf", "20",
                "-pix_fmt", "yuv420p",
                "-c:a", "aac",
                "-b:a", "192k",
                outputPath
            };

            var res = await ProcessRunner.RunAsync(ffmpeg, concatArgs, workDir, null, ct);
            if (res.ExitCode != 0)
                throw new InvalidOperationException($"Gagal menyatukan segmen intro [{job.ClipId}]: {res.Tail(8)}");
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
        }
    }

    private static TtsOptions ResolveEffectiveTts(TtsOptions baseOptions, CompositeVoiceProfile? profile)
    {
        if (profile is null) return baseOptions;
        return new TtsOptions
        {
            Provider = !string.IsNullOrWhiteSpace(profile.Provider) ? profile.Provider : baseOptions.Provider,
            Voice = !string.IsNullOrWhiteSpace(profile.Voice) ? profile.Voice : baseOptions.Voice,
            RatePercent = profile.RatePercent ?? baseOptions.RatePercent,
            VolumePercent = profile.VolumePercent ?? baseOptions.VolumePercent,
            OriginalVolumePercent = profile.OriginalVolumePercent ?? baseOptions.OriginalVolumePercent,
            PitchCents = profile.PitchCents ?? baseOptions.PitchCents
        };
    }

    private static async Task RenderSingleCompositeSegmentAsync(
        string ffmpeg,
        CompositeSegment seg,
        double duration,
        int width,
        int height,
        string fpsStr,
        string contentAreaRatio,
        IReadOnlyDictionary<string, string> sourcePaths,
        IReadOnlyDictionary<string, double>? sourceOffsets,
        string? voWavPath,
        TtsOptions ttsOptions,
        RenderPerformanceOptions performance,
        string workDir,
        string outputPath,
        CancellationToken ct)
    {
        if (!TryResolveSourceRange(seg.Anchor.SourceId, seg.Anchor.StartSeconds, seg.Anchor.EndSeconds, sourcePaths, sourceOffsets, out var anchorPath, out var anchorOffset))
            anchorPath = ResolveSourcePath(seg.Anchor.SourceId, sourcePaths);
        var anchorStart = Math.Max(0, seg.Anchor.StartSeconds - anchorOffset);

        var durStr = duration.ToString("0.###", Inv);
        var aStartStr = anchorStart.ToString("0.###", Inv);

        var hasOverlay = seg.Overlay is not null && !string.IsNullOrWhiteSpace(seg.Overlay.SourceId);
        var layout = (seg.LayoutMode ?? "center_hero").Trim().ToLowerInvariant();
        if (!hasOverlay && layout is "split_screen" or "pip_card")
            layout = "center_hero";

        var args = new List<string> { "-y" };

        // Input 0: Anchor Video
        args.AddRange(["-ss", aStartStr, "-t", durStr, "-i", anchorPath]);

        var nextInputIndex = 1;
        var overlayInputIndex = -1;
        if (hasOverlay && seg.Overlay is not null)
        {
            if (!TryResolveSourceRange(seg.Overlay.SourceId, seg.Overlay.StartSeconds, seg.Overlay.EndSeconds, sourcePaths, sourceOffsets, out var ovPath, out var ovOffset))
                ovPath = ResolveSourcePath(seg.Overlay.SourceId, sourcePaths);
            var ovStart = Math.Max(0, seg.Overlay.StartSeconds - ovOffset);
            args.AddRange(["-ss", ovStart.ToString("0.###", Inv), "-t", durStr, "-i", ovPath]);
            overlayInputIndex = nextInputIndex++;
        }

        var voInputIndex = -1;
        if (!string.IsNullOrWhiteSpace(voWavPath) && File.Exists(voWavPath))
        {
            args.AddRange(["-i", voWavPath]);
            voInputIndex = nextInputIndex++;
        }

        // Input audio silence fallback
        args.AddRange(["-f", "lavfi", "-t", durStr, "-i", "anullsrc=channel_layout=stereo:sample_rate=48000"]);
        var silenceInputIndex = nextInputIndex++;

        var filter = new StringBuilder();

        // Hitung tinggi area konten jika 4:5 (1080x1350) vs 9:16 (1080x1920)
        var isFourByFive = string.Equals(contentAreaRatio, "4:5", StringComparison.OrdinalIgnoreCase);
        var activeHeight = isFourByFive ? (int)Math.Round(width * 5.0 / 4.0) : height;
        var activeY = (height - activeHeight) / 2;

        if (layout == "split_screen" && overlayInputIndex >= 0)
        {
            var halfH = height / 2;
            filter.Append($"[0:v]fps={fpsStr},scale={width}:{halfH}:force_original_aspect_ratio=increase,crop={width}:{halfH},setsar=1[top];");
            filter.Append($"[{overlayInputIndex}:v]fps={fpsStr},scale={width}:{halfH}:force_original_aspect_ratio=increase,crop={width}:{halfH},setsar=1[bot];");
            filter.Append("[top][bot]vstack=inputs=2[base];");
            filter.Append($"[base]drawbox=x=0:y={halfH - 3}:w={width}:h=6:color=white@0.85:t=fill,format=yuv420p[vout];");
        }
        else if (layout == "pip_card" && overlayInputIndex >= 0)
        {
            // Background blur full 9:16 + Anchor utama + Overlay PiP card di pojok kanan atas
            var pipW = (int)(width * 0.42);
            var pipH = (int)(pipW * 16.0 / 9.0);
            var pipX = width - pipW - 44;
            var pipY = Math.Max(90, activeY + 44);

            filter.Append($"[0:v]fps={fpsStr},split=2[bg_src][fg_src];");
            filter.Append($"[bg_src]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},boxblur=24:6,setsar=1[bg];");
            filter.Append($"[fg_src]scale={width}:{activeHeight}:force_original_aspect_ratio=decrease,pad={width}:{activeHeight}:(ow-iw)/2:(oh-ih)/2:color=black@0,setsar=1[fg];");
            filter.Append($"[bg][fg]overlay=0:{activeY}[stage];");
            filter.Append($"[{overlayInputIndex}:v]fps={fpsStr},scale={pipW}:{pipH}:force_original_aspect_ratio=increase,crop={pipW}:{pipH},pad={pipW + 8}:{pipH + 8}:4:4:color=white,setsar=1[pip];");
            filter.Append($"[stage][pip]overlay={pipX}:{pipY},format=yuv420p[vout];");
        }
        else
        {
            // center_hero: Blur background 9:16 + sharp video di tengah (dengan sedikit zoom punch agar dinamis)
            filter.Append($"[0:v]fps={fpsStr},split=2[bg_src][fg_src];");
            filter.Append($"[bg_src]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},boxblur=26:6,setsar=1[bg];");
            filter.Append($"[fg_src]scale={width}:{activeHeight}:force_original_aspect_ratio=decrease,setsar=1[fg];");
            filter.Append($"[bg][fg]overlay=(W-w)/2:(H-h)/2,format=yuv420p[vout];");
        }

        // Audio mixing: Original audio (volume diatur/ducked saat ada VO) + VO TTS
        var origProbe = await MediaProbe.ProbeAsync(anchorPath, ct);
        var origVol = Math.Clamp(ttsOptions.OriginalVolumePercent, 0, 150) / 100.0;
        if (voInputIndex >= 0)
            origVol = Math.Min(origVol, 0.35); // Ducking otomatis saat VO masuk agar suara jelas

        var origVolStr = origVol.ToString("0.###", Inv);

        if (origProbe.HasAudio)
        {
            filter.Append($"[0:a]aresample=48000,aformat=channel_layouts=stereo,volume={origVolStr}[a_orig];");
        }
        else
        {
            filter.Append($"[{silenceInputIndex}:a]aformat=channel_layouts=stereo[a_orig];");
        }

        if (voInputIndex >= 0)
        {
            var voVol = Math.Clamp(ttsOptions.VolumePercent, 0, 150) / 100.0;
            var voVolStr = voVol.ToString("0.###", Inv);
            filter.Append($"[{voInputIndex}:a]aresample=48000,aformat=channel_layouts=stereo,volume={voVolStr}[a_vo];");
            filter.Append("[a_orig][a_vo]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,apad[a_mix];");
            filter.Append($"[a_mix]atrim=0:{durStr}[aout]");
        }
        else
        {
            filter.Append($"[a_orig]apad,atrim=0:{durStr}[aout]");
        }

        args.AddRange([
            "-filter_complex", filter.ToString(),
            "-map", "[vout]",
            "-map", "[aout]",
            "-t", durStr,
            "-c:v", "libx264",
            "-preset", performance.CpuPreset,
            "-crf", "20",
            "-pix_fmt", "yuv420p",
            "-c:a", "aac",
            "-b:a", "192k",
            outputPath
        ]);

        var res = await ProcessRunner.RunAsync(ffmpeg, args, workDir, null, ct);
        if (res.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg composite error ({layout}): {res.Tail(10)}");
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
            offset = sourceOffsets is not null && sourceOffsets.TryGetValue(sourceId, out var o) ? o : 0.0;
            return true;
        }

        path = string.Empty;
        offset = 0.0;
        return false;
    }

    private static string ResolveSourcePath(string sourceId, IReadOnlyDictionary<string, string> sourcePaths)
    {
        if (!string.IsNullOrWhiteSpace(sourceId) && sourcePaths.TryGetValue(sourceId, out var path) && File.Exists(path))
            return path;

        var first = sourcePaths.Values.FirstOrDefault(File.Exists);
        if (!string.IsNullOrWhiteSpace(first))
            return first;

        throw new FileNotFoundException($"Source video untuk '{sourceId}' tidak ditemukan di cache composite.");
    }
}