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
        TtsOptions ttsOptions, CancellationToken ct, IProgress<JobProgress>? progress = null)
    {
        var perf = performance ?? new RenderPerformanceOptions();
        var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
        var renderThreads = perf.ResolveThreads();
        var hasFrame = !preserveSourceAspectRatio && !string.IsNullOrWhiteSpace(framePngPath);
        var hasSubtitles = !string.IsNullOrWhiteSpace(assFile);
        var hasNarration = narrationTracks.Count > 0;
        var sourceHasAudio = (await MediaProbe.ProbeAsync(source, ct)).HasAudio;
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
        else if (useFourByFiveContentFrame)
        {
            var x = string.IsNullOrWhiteSpace(cropExpression)
                ? "(in_w-out_w)/2"
                : cropExpression;
            graph.Add("[rate30]split=3[bgsrc][cropin][fitin]");
            graph.Add("[bgsrc]scale=360:640:force_original_aspect_ratio=increase:flags=bilinear,crop=360:640,gblur=sigma=18,scale=1080:1920:flags=bilinear,format=yuv420p[blurredbg]");
            graph.Add($"[cropin]scale=1080:1350:force_original_aspect_ratio=increase,crop=1080:1350:x='{x}':y='(ih-oh)/2'[content45]");
            graph.Add("[blurredbg][content45]overlay=0:(H-h)/2[base]");

            var intervals = fullFrameSegments?.Where(segment => segment.End > segment.Start).ToList() ?? [];
            if (intervals.Count > 0)
            {
                var enable = string.Join("+", intervals.Select(segment =>
                    $"between(t,{F(segment.Start)},{F(segment.End)})"));
                graph.Add("[fitin]scale=1080:1350:force_original_aspect_ratio=decrease[fullcontent45]");
                graph.Add($"[base][fullcontent45]overlay=0:(H-h)/2:enable='{enable}'[fallbackbase]");
                baseLabel = "fallbackbase";
            }
        }
        else if (preserveFullFrame)
        {
            graph.Add("[rate30]split=2[widebg][widefg]");
            graph.Add("[widebg]scale=360:640:force_original_aspect_ratio=increase:flags=bilinear,crop=360:640,gblur=sigma=18,scale=1080:1920:flags=bilinear,format=yuv420p[bg]");
            graph.Add("[widefg]scale=1080:1920:force_original_aspect_ratio=decrease[fg]");
            graph.Add("[bg][fg]overlay=(W-w)/2:(H-h)/2[base]");
        }
        else
        {
            var x = string.IsNullOrWhiteSpace(cropExpression)
                ? "(in_w-out_w)/2"
                : cropExpression;
            var intervals = fullFrameSegments?.Where(segment => segment.End > segment.Start).ToList() ?? [];
            if (intervals.Count == 0)
            {
                // FFmpeg crop evaluates x/y per frame; this bundled build has no `eval` option.
                graph.Add($"[rate30]scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920:x='{x}':y=0[base]");
            }
            else
            {
                var enable = string.Join("+", intervals.Select(segment =>
                    $"between(t,{F(segment.Start)},{F(segment.End)})"));
                graph.Add("[rate30]split=3[cropin][widebg][widefg]");
                graph.Add($"[cropin]scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920:x='{x}':y=0[cropbase]");
                graph.Add("[widebg]scale=360:640:force_original_aspect_ratio=increase:flags=bilinear,crop=360:640,gblur=sigma=18,scale=1080:1920:flags=bilinear,format=yuv420p[blurred]");
                graph.Add("[widefg]scale=1080:1920:force_original_aspect_ratio=decrease[fit]");
                graph.Add($"[cropbase][blurred]overlay=0:0:enable='{enable}'[gapbg]");
                graph.Add($"[gapbg][fit]overlay=(W-w)/2:(H-h)/2:enable='{enable}'[base]");
            }
        }

        var captionInput = baseLabel;
        if (hasFrame)
        {
            graph.Add("[1:v]scale=1080:1920,format=rgba[frame]");
            graph.Add("[base][frame]overlay=0:0:eof_action=repeat:format=auto[framed]");
            captionInput = "framed";
        }
        graph.Add(hasSubtitles ? $"[{captionInput}]{subtitleFilter}[vout]" : $"[{captionInput}]null[vout]");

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
        if (hasNarration) args.AddRange(["-map", "[aout]"]);
        else args.AddRange(["-map", "0:a?"]);
        var perf = SettingsStore.Load().RenderPerformance;
        var encoderArgs = await ResolveVideoEncoderArgsAsync(ffmpeg, perf, workDir, ct);
        progress?.Report(JobProgress.Stage($"Encoder: {encoderArgs[1]} ({perf})"));
        args.AddRange([
            "-shortest",
            .. encoderArgs,
            "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output
        ]);

        var result = await RunFfmpegRenderAsync(ffmpeg, args, workDir, progress, ct);
        if (result.ExitCode != 0 && encoderArgs.Length > 1 && encoderArgs[1] != "libx264")
        {
            progress?.Report(JobProgress.Stage($"GPU encoder ({encoderArgs[1]}) gagal, fallback ke CPU (libx264 veryfast)..."));
            _cachedGpuEncoder = string.Empty;
            var cpuArgs = new List<string>(args);
            var cvIdx = cpuArgs.IndexOf("-c:v");
            if (cvIdx >= 0)
            {
                var pixIdx = cpuArgs.IndexOf("-pix_fmt");
                if (pixIdx > cvIdx)
                {
                    cpuArgs.RemoveRange(cvIdx, pixIdx - cvIdx);
                    cpuArgs.InsertRange(cvIdx, ["-c:v", "libx264", "-preset", "veryfast", "-crf", Crf.ToString(CultureInfo.InvariantCulture)]);
                }
            }
            result = await RunFfmpegRenderAsync(ffmpeg, cpuArgs, workDir, progress, ct);
        }
        if (result.ExitCode != 0) throw new InvalidOperationException("Render video gagal. " + result.Tail());
    }

    private static Task<ProcessResult> RunFfmpegRenderAsync(
        string ffmpeg, List<string> args, string workDir, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var lastProgressReport = DateTime.MinValue;
        return ProcessRunner.RunAsync(ffmpeg, args, workDir, line =>
        {
            if (string.IsNullOrWhiteSpace(line) || !line.Contains("fps=", StringComparison.Ordinal)) return;
            var now = DateTime.UtcNow;
            if ((now - lastProgressReport).TotalSeconds < 1.5) return;
            lastProgressReport = now;

            var fps = ExtractFfmpegField(line, "fps=");
            var time = ExtractFfmpegField(line, "time=");
            var speed = ExtractFfmpegField(line, "speed=");
            var bitrate = ExtractFfmpegField(line, "bitrate=");
            if (time is not null || fps is not null)
            {
                var parts = new List<string>();
                if (time is not null) parts.Add($"time {time}");
                if (fps is not null) parts.Add($"{fps} fps");
                if (speed is not null) parts.Add($"speed {speed}");
                if (bitrate is not null) parts.Add(bitrate);
                progress?.Report(JobProgress.Stage("Render: " + string.Join(" | ", parts)));
            }
        }, ct);
    }

    private static string? _cachedGpuEncoder;

    private static async Task<string[]> ResolveVideoEncoderArgsAsync(string ffmpeg, string perf, string workDir, CancellationToken ct)
    {
        if (string.Equals(perf, "gpu_auto", StringComparison.OrdinalIgnoreCase))
        {
            if (_cachedGpuEncoder is null)
            {
                var lines = new List<string>();
                await ProcessRunner.RunAsync(ffmpeg, ["-hide_banner", "-encoders"], workDir, line => { if (line is not null) lines.Add(line); }, ct);
                var text = string.Join("\n", lines);
                if (text.Contains("h264_nvenc", StringComparison.Ordinal)) _cachedGpuEncoder = "h264_nvenc";
                else if (text.Contains("h264_qsv", StringComparison.Ordinal)) _cachedGpuEncoder = "h264_qsv";
                else if (text.Contains("h264_amf", StringComparison.Ordinal)) _cachedGpuEncoder = "h264_amf";
                else _cachedGpuEncoder = string.Empty;
            }
            if (_cachedGpuEncoder == "h264_nvenc") return ["-c:v", "h264_nvenc", "-preset", "fast", "-rc", "vbr", "-cq", Crf.ToString(CultureInfo.InvariantCulture), "-b:v", "0"];
            if (_cachedGpuEncoder == "h264_qsv") return ["-c:v", "h264_qsv", "-preset", "fast", "-global_quality", Crf.ToString(CultureInfo.InvariantCulture)];
            if (_cachedGpuEncoder == "h264_amf") return ["-c:v", "h264_amf", "-quality", "speed"];
            perf = "fast";
        }

        var preset = perf is "ultrafast" or "veryfast" or "fast" or "medium" ? perf : Preset;
        return ["-c:v", "libx264", "-preset", preset, "-crf", Crf.ToString(CultureInfo.InvariantCulture)];
    }

    private static string? ExtractFfmpegField(string line, string key)
    {
        var idx = line.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0) return null;
        var rest = line[(idx + key.Length)..].TrimStart();
        var end = rest.IndexOf(' ');
        var val = (end >= 0 ? rest[..end] : rest).Trim();
        return string.IsNullOrEmpty(val) || val == "N/A" ? null : val;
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
        CancellationToken ct)
    {
        var threads = perf.ResolveThreads().ToString(CultureInfo.InvariantCulture);
        var cpuPreset = string.IsNullOrWhiteSpace(perf.CpuPreset) ? "ultrafast" : perf.CpuPreset.Trim().ToLowerInvariant();
        var priority = perf.ResolveProcessPriority();
        var candidates = BuildCandidates(perf.EncoderMode, cpuPreset, threads);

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

            if (lastResult.ExitCode == 0 && File.Exists(outputPath))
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
        string? encoderMode, string cpuPreset, string threads)
    {
        var mode = (encoderMode ?? "auto").Trim().ToLowerInvariant();
        var cpu = ("cpu", $"CPU ({threads} threads, {cpuPreset})", new[]
        {
            "-c:v", "libx264", "-profile:v", "high", "-preset", cpuPreset, "-crf", "18", "-threads", threads
        });
        var amf = ("amf", "GPU AMD (h264_amf)", new[] { "-c:v", "h264_amf", "-quality", "quality", "-b:v", "16M" });
        var nvenc = ("nvenc", "GPU NVIDIA (h264_nvenc)", new[] { "-c:v", "h264_nvenc", "-preset", "p1", "-b:v", "16M" });
        var qsv = ("qsv", "GPU Intel QSV (h264_qsv)", new[] { "-c:v", "h264_qsv", "-preset", "veryfast", "-b:v", "16M" });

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
                _ => [amf, nvenc, qsv, cpu]
            }
        };
    }
}
