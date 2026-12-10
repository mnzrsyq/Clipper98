using System.Globalization;

namespace Clipper98;

/// <summary>Render either 9:16 or source aspect ratio, with optional framing, PNG frame, and captions.</summary>
public sealed class ClipRenderer
{
    public async Task RenderAsync(
        string source, string? assFile, string output, string workDir,
        string? cropExpression, bool preserveFullFrame, IReadOnlyList<SmartCropSegment>? fullFrameSegments,
        string? framePngPath, string? fontFilePath, bool preserveSourceAspectRatio,
        bool useFourByFiveContentFrame, IReadOnlyList<NarrationTrack> narrationTracks,
        TtsOptions ttsOptions, CancellationToken ct, string metadataTitle = "", string metadataDescription = "",
        IProgress<JobProgress>? progress = null, string metadataDay = "", int metadataSlot = 0, string metadataMarket = "", string metadataLanguage = "",
        RenderPerformanceOptions? performance = null,
        string sequenceRatio = "9:16", string contentAreaRatio = "9:16",
        string metadataSourceUrl = "", string metadataSourceTitle = "", IReadOnlyList<SourceRange>? metadataSourceRanges = null)
    {
        var perf = performance ?? new RenderPerformanceOptions();
        var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
        var renderThreads = perf.ResolveThreads();
        var hasFrame = !preserveSourceAspectRatio && !string.IsNullOrWhiteSpace(framePngPath);
        var hasSubtitles = !string.IsNullOrWhiteSpace(assFile);
        var hasNarration = narrationTracks.Count > 0;
        var sourceInfo = await MediaProbe.ProbeAsync(source, ct);
        var sourceHasAudio = sourceInfo.HasAudio;
        var highFps = sourceInfo.FrameRate is > 35;
        if (hasFrame && !File.Exists(framePngPath))
            throw new FileNotFoundException("File frame PNG yang dipilih tidak ditemukan.", framePngPath);

        var fontsDir = Path.Combine(AppContext.BaseDirectory, "tools", "fonts");
        if (hasSubtitles && !string.IsNullOrWhiteSpace(fontFilePath))
        {
            if (!File.Exists(fontFilePath))
                throw new FileNotFoundException("File font yang dipilih tidak ditemukan. Pilih ulang font tersebut.", fontFilePath);
            fontsDir = Path.Combine(workDir, "render-fonts");
            Directory.CreateDirectory(fontsDir);
            var selectedFontDirectory = Path.GetDirectoryName(Path.GetFullPath(fontFilePath))!;
            foreach (var font in Directory.EnumerateFiles(selectedFontDirectory)
                         .Where(path => Path.GetExtension(path).Equals(".ttf", StringComparison.OrdinalIgnoreCase)
                                     || Path.GetExtension(path).Equals(".otf", StringComparison.OrdinalIgnoreCase)))
                File.Copy(font, Path.Combine(fontsDir, Path.GetFileName(font)), overwrite: true);
        }
        var subtitleFilter = string.Empty;
        if (hasSubtitles)
        {
            var escapedAss = EscapeFilterPath(assFile!);
            subtitleFilter = $"subtitles=filename='{escapedAss}'";
            if (Directory.Exists(fontsDir)) subtitleFilter += $":fontsdir='{EscapeFilterPath(fontsDir)}'";
        }

        var graph = new List<string>();
        graph.Add("[0:v]setpts=PTS-STARTPTS,format=yuv420p[rate30]");
        var baseLabel = "base";
        if (preserveSourceAspectRatio)
        {
            graph.Add("[rate30]null[base]");
        }
        else
        {
            var isSeqLandscape = string.Equals(sequenceRatio, "16:9", StringComparison.OrdinalIgnoreCase);
            var seqW = isSeqLandscape ? 1920 : 1080;
            var seqH = isSeqLandscape ? 1080 : 1920;
            var bgW = isSeqLandscape ? 640 : 360;
            var bgH = isSeqLandscape ? 360 : 640;

            var effectiveContent = useFourByFiveContentFrame ? "4:5" : contentAreaRatio;
            var (contentW, contentH) = (isSeqLandscape, effectiveContent) switch
            {
                (true, "4:5") => (864, 1080),
                (true, "9:16") => (608, 1080),
                (true, _) => (1920, 1080),
                (false, "4:5") => (1080, 1350),
                (false, "16:9") => (1080, 608),
                _ => (1080, 1920)
            };

            var sameAsSequence = contentW == seqW && contentH == seqH;
            var x = preserveFullFrame || string.IsNullOrWhiteSpace(cropExpression)
                ? "(in_w-out_w)/2"
                : cropExpression;
            var intervals = preserveFullFrame
                ? []
                : fullFrameSegments?.Where(segment => segment.End > segment.Start).ToList() ?? [];

            if (sameAsSequence)
            {
                if (intervals.Count == 0)
                {
                    graph.Add($"[rate30]scale={seqW}:{seqH}:force_original_aspect_ratio=increase,crop={seqW}:{seqH}:x='{x}':y='(ih-oh)/2'[base]");
                }
                else
                {
                    var enable = string.Join("+", intervals.Select(segment =>
                        $"between(t,{F(segment.Start)},{F(segment.End)})"));
                    graph.Add("[rate30]split=3[bgsrc][cropin][fitin]");
                    graph.Add($"[bgsrc]scale={seqW}:{seqH}:force_original_aspect_ratio=increase,crop={seqW}:{seqH},boxblur=40:5,eq=brightness=-0.35,format=yuv420p[blurredbg]");
                    graph.Add($"[cropin]scale={seqW}:{seqH}:force_original_aspect_ratio=increase,crop={seqW}:{seqH}:x='{x}':y='(ih-oh)/2'[cropped]");
                    graph.Add($"[fitin]scale={seqW}:{seqH}:force_original_aspect_ratio=decrease[fit]");
                    graph.Add("[blurredbg][fit]overlay=(W-w)/2:(H-h)/2[fallbackview]");
                    graph.Add($"[cropped][fallbackview]overlay=0:0:enable='{enable}'[base]");
                }
            }
            else
            {
                graph.Add(intervals.Count > 0
                    ? "[rate30]split=3[bgsrc][cropin][fitin]"
                    : "[rate30]split=2[bgsrc][cropin]");
                graph.Add($"[bgsrc]scale={seqW}:{seqH}:force_original_aspect_ratio=increase,crop={seqW}:{seqH},boxblur=40:5,eq=brightness=-0.35,format=yuv420p[blurredbg]");
                graph.Add($"[cropin]scale={contentW}:{contentH}:force_original_aspect_ratio=increase,crop={contentW}:{contentH}:x='{x}':y='(ih-oh)/2'[content]");
                graph.Add("[blurredbg][content]overlay=(W-w)/2:(H-h)/2[base]");

                if (intervals.Count > 0)
                {
                    var enable = string.Join("+", intervals.Select(segment =>
                        $"between(t,{F(segment.Start)},{F(segment.End)})"));
                    graph.Add($"[fitin]scale={contentW}:{contentH}:force_original_aspect_ratio=decrease[fullcontent]");
                    graph.Add($"[base][fullcontent]overlay=(W-w)/2:(H-h)/2:enable='{enable}'[fallbackbase]");
                    baseLabel = "fallbackbase";
                }
            }
        }

        var captionInput = baseLabel;
        if (hasFrame)
        {
            graph.Add("[1:v]scale=1080:1920,format=rgba[frame]");
            graph.Add("[base][frame]overlay=0:0:eof_action=repeat:format=auto[framed]");
            captionInput = "framed";
        }
        graph.Add(hasSubtitles
            ? $"[{captionInput}]{subtitleFilter},setsar=1,format=yuv420p[vout]"
            : $"[{captionInput}]setsar=1,format=yuv420p[vout]");

        if (hasNarration)
        {
            var firstNarrationInput = 1 + (hasFrame ? 1 : 0);
            var pitchFactor = Math.Pow(2, Math.Clamp(ttsOptions.PitchCents, -1200, 1200) / 1200d);
            var tempoFactor = 1 / pitchFactor;
            var voiceInputs = new List<string>();
            for (var i = 0; i < narrationTracks.Count; i++)
            {
                var inputIndex = firstNarrationInput + i;
                var label = $"voice{i}";
                var delayMs = Math.Max(0, (long)Math.Round(narrationTracks[i].StartSeconds * 1000));
                graph.Add($"[{inputIndex}:a]aresample=48000,asetrate=48000*{F(pitchFactor)},aresample=48000,atempo={F(tempoFactor)},volume={F(Math.Clamp(ttsOptions.VolumePercent, 0, 150) / 100d)},adelay={delayMs}|{delayMs},aformat=sample_rates=48000:channel_layouts=stereo[{label}]");
                voiceInputs.Add($"[{label}]");
            }
            graph.Add($"{string.Join(string.Empty, voiceInputs)}amix=inputs={voiceInputs.Count}:duration=longest:normalize=0[voice_mix]");
            if (sourceHasAudio)
            {
                graph.Add($"[0:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,volume={F(Math.Clamp(ttsOptions.OriginalVolumePercent, 0, 150) / 100d)}[original_mix]");
                graph.Add("[original_mix][voice_mix]amix=inputs=2:duration=first:normalize=0[aout]");
            }
            else graph.Add("[voice_mix]anull[aout]");
        }
        else if (sourceHasAudio)
        {
            graph.Add("[0:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo[aout]");
        }

        var filterGraph = string.Join(";", graph);
        var baseArgs = new List<string>
        {
            "-y", "-hwaccel", "auto", "-threads", renderThreads.ToString(CultureInfo.InvariantCulture), "-i", source
        };
        if (hasFrame) baseArgs.AddRange(["-loop", "1", "-i", framePngPath!]);
        foreach (var track in narrationTracks) baseArgs.AddRange(["-i", track.FilePath]);
        baseArgs.AddRange([
            "-filter_complex_threads", renderThreads.ToString(CultureInfo.InvariantCulture),
            "-filter_complex", filterGraph,
            "-map", "[vout]"
        ]);
        if (hasNarration || sourceHasAudio) baseArgs.AddRange(["-map", "[aout]"]);
        baseArgs.AddRange([
            "-shortest", "-metadata", $"title={metadataTitle}", "-metadata", $"description={metadataDescription}",
            "-metadata", $"comment={VideoMetadataCodec.EncodeComment(metadataTitle, metadataDescription, metadataDay, metadataSlot, metadataMarket, metadataLanguage,
                metadataSourceUrl, metadataSourceTitle, metadataSourceRanges)}"
        ]);

        var tailArgs = new List<string>
        {
            "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "320k", "-ar", "48000", "-ac", "2", "-movflags", "+faststart", output
        };

        var result = await FfmpegEncoderHelper.RunWithFallbackAsync(
            ffmpeg, baseArgs, tailArgs, output, workDir, perf, progress, ct, highFps);
        if (result.ExitCode != 0) throw new InvalidOperationException("Render video gagal. " + result.Tail());
    }

    private static string EscapeFilterPath(string path) =>
        path.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'");

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}

internal static class FfmpegEncoderHelper
{
    private static string? _cachedAutoGpu;

    public static async Task<ProcessResult> RunWithFallbackAsync(
        string ffmpeg,
        IReadOnlyList<string> baseArgs,
        IReadOnlyList<string> tailArgs,
        string outputPath,
        string workDir,
        RenderPerformanceOptions perf,
        IProgress<JobProgress>? progress,
        CancellationToken ct,
        bool highFps = false)
    {
        var threads = perf.ResolveThreads().ToString(CultureInfo.InvariantCulture);
        var cpuPreset = string.IsNullOrWhiteSpace(perf.CpuPreset) ? "ultrafast" : perf.CpuPreset.Trim().ToLowerInvariant();
        var priority = perf.ResolveProcessPriority();
        var candidates = BuildCandidates(perf.EncoderMode, cpuPreset, threads, highFps);

        ProcessResult lastResult = default;
        for (var i = 0; i < candidates.Count; i++)
        {
            var (key, label, codecArgs) = candidates[i];
            if (i > 0 && File.Exists(outputPath)) File.Delete(outputPath);

            var args = new List<string>(baseArgs.Count + codecArgs.Length + tailArgs.Count);
            args.AddRange(baseArgs);
            args.AddRange(codecArgs);
            args.AddRange(tailArgs);

            progress?.Report(JobProgress.Stage($"Render dengan {label}..."));
            lastResult = await ProcessRunner.RunAsync(ffmpeg, args, workDir, line =>
            {
                if (progress is not null && line.Contains("frame=", StringComparison.OrdinalIgnoreCase))
                {
                    var summary = string.Join(" ", line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                    progress.Report(JobProgress.Stage($"Render {label}: {summary}"));
                }
            }, ct, priority: priority);

            if (lastResult.ExitCode == 0 && File.Exists(outputPath) && new FileInfo(outputPath).Length > 10_000)
            {
                if (string.Equals(perf.EncoderMode, "auto", StringComparison.OrdinalIgnoreCase) && key != "cpu")
                    _cachedAutoGpu = key;
                return lastResult;
            }

            if (i + 1 < candidates.Count)
            {
                var reason = lastResult.Tail(2);
                progress?.Report(JobProgress.Stage(string.IsNullOrWhiteSpace(reason)
                    ? $"{label} gagal; mencoba encoder berikutnya..."
                    : $"{label} gagal ({reason}); mencoba encoder berikutnya..."));
            }
        }

        if (string.Equals(perf.EncoderMode, "auto", StringComparison.OrdinalIgnoreCase))
            _cachedAutoGpu = "none";

        return lastResult;
    }

    private static List<(string Key, string Label, string[] CodecArgs)> BuildCandidates(
        string? encoderMode, string cpuPreset, string threads, bool highFps)
    {
        // Batas bitrate mengikuti rekomendasi upload YouTube: sekitar 8 Mbps untuk 30fps, 12 Mbps untuk 60fps.
        var rate = highFps ? "12M" : "8M";
        var buffer = highFps ? "24M" : "16M";
        var mode = (encoderMode ?? "auto").Trim().ToLowerInvariant();
        var cpu = ("cpu", $"CPU ({threads} threads, {cpuPreset})", new[]
        {
            "-c:v", "libx264", "-profile:v", "high", "-preset", cpuPreset, "-crf", "18", "-maxrate", rate, "-bufsize", buffer, "-threads", threads
        });
        var amf = ("amf", "GPU AMD (h264_amf)", new[] { "-c:v", "h264_amf", "-quality", "quality", "-b:v", rate, "-maxrate", rate, "-bufsize", buffer });
        var nvenc = ("nvenc", "GPU NVIDIA (h264_nvenc)", new[] { "-c:v", "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", "19", "-b:v", rate, "-maxrate", rate, "-bufsize", buffer });
        var qsv = ("qsv", "GPU Intel QSV (h264_qsv)", new[] { "-c:v", "h264_qsv", "-preset", "medium", "-b:v", rate, "-maxrate", rate, "-bufsize", buffer });

        return mode switch
        {
            "cpu" => [cpu],
            "amf" => [amf, cpu],
            "nvenc" => [nvenc, cpu],
            "qsv" => [qsv, cpu],
            _ => _cachedAutoGpu switch
            {
                "amf" => [amf, cpu],
                "nvenc" => [nvenc, cpu],
                "qsv" => [qsv, cpu],
                "none" => [cpu],
                _ => [qsv, amf, nvenc, cpu]
            }
        };
    }
}
