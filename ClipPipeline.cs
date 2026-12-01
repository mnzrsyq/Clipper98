using System.Text.RegularExpressions;

namespace Clipper98;

/// <summary>Menyambungkan tahap lokal: unduh bagian, transkrip, caption, dan render.</summary>
public sealed class ClipPipeline
{
    private readonly string _workRoot = Path.Combine(Path.GetTempPath(), "Clipper98");
    private readonly YtDlpService _ytDlp = new();
    private readonly WhisperService _whisper = new();
    private readonly ClipRenderer _renderer = new();
    private readonly TtsService _tts = new();
    private readonly ClipRenderCache _cache = new();

    public async Task<string> RenderAsync(
        string url, ScanResult scan, ClipCandidate clip, CaptionStyle style, ThumbnailHookStyle thumbnailStyle,
        string outputFolder, string language, string subtitleSource, string framePngPath,
        bool useSubtitles, bool preserveSourceAspectRatio, bool useFourByFiveContentFrame,
        bool useNarration, TtsOptions ttsOptions, IProgress<JobProgress> progress, CancellationToken ct,
        bool useGoogleFlowIntro = false, string? googleFlowAssetPath = null)
    {
        var perf = performance ?? new RenderPerformanceOptions();
        ProcessRunner.DefaultPriority = perf.ResolveProcessPriority();
        Directory.CreateDirectory(outputFolder);
        var job = Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        using var activeLock = TempCacheService.AcquireActiveLock(job);
        using var cacheLock = _cache.AcquireActiveLock();

        var output = Path.Combine(outputFolder, BuildFileName(scan.Title, clip) + ".mp4");

        string source;
        if (clip.KeptSegments.Count > 0)
        {
            source = await DownloadAndJoinSegmentsAsync(url, clip.KeptSegments, job, progress, ct);
        }
        else
        {
            var cachedVideo = _cache.GetVideoPath(url, clip.Start, clip.End);
            if (_cache.TryGetVideo(cachedVideo))
            {
                source = cachedVideo;
                progress.Report(JobProgress.Stage("Cache video cocok; melewati unduhan."));
            }
            else
            {
                progress.Report(JobProgress.Stage("Downloading selected video segments..."));
                source = await _ytDlp.DownloadSectionAsync(
                    url, clip.Start, clip.End, Path.Combine(job, "source.mp4"), job, p => progress.Report(p), ct);
                try
                {
                    _cache.StoreVideo(source, cachedVideo);
                    source = cachedVideo;
                    progress.Report(JobProgress.Stage("Video segments saved to the local cache."));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    progress.Report(JobProgress.Stage("Could not save video segments to the cache. Rendering will continue."));
                }
            }
        }

        var narrationTracks = new List<NarrationTrack>();
        var narrationCues = new List<SubtitleCue>();
        if (useNarration)
        {
            if (clip.KeptSegments.Count == 0)
                throw new InvalidOperationException("Voice-over narration is only available in Condense Video mode.");
            progress.Report(JobProgress.Stage("Preparing narration for the video segments..."));
            var cursor = 0d;
            var previousVoiceEnd = 0d;
            foreach (var segment in clip.KeptSegments)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(segment.Narration))
                    throw new InvalidOperationException("A segment has no narration text. Update the Gemini manifest or turn off narration.");
                var audio = await _tts.GenerateAsync(segment.Narration, ttsOptions, progress, ct);
                var media = await MediaProbe.ProbeAsync(audio, ct);
                if (media.DurationSeconds is not > 0)
                    throw new InvalidOperationException("Could not read the narration audio duration.");
                var offset = Math.Clamp(segment.NarrationOffsetSeconds, 0, Math.Max(0, segment.DurationSeconds));
                var start = cursor + offset;
                if (start < previousVoiceEnd) start = previousVoiceEnd + 0.12;
                narrationTracks.Add(new NarrationTrack(audio, start));
                previousVoiceEnd = start + media.DurationSeconds.Value;
                narrationCues.Add(new SubtitleCue
                {
                    Start = start,
                    End = previousVoiceEnd,
                    Text = segment.Narration.Trim()
                });
                cursor += segment.DurationSeconds;
            }
        }

        var cues = new List<SubtitleCue>();
        string? subtitleProblem = null;
        const string whisperModel = "large-v3-turbo";
        var isCondensed = clip.KeptSegments.Count > 0;
        var transcriptCache = isCondensed
            ? _cache.GetTranscriptPathForSegments(url, clip.KeptSegments, subtitleSource, language, whisperModel)
            : _cache.GetTranscriptPath(url, clip.Start, clip.End, subtitleSource, language, whisperModel);
        var hasTranscriptCache = useSubtitles && !useNarration && _cache.TryGetTranscript(transcriptCache, out cues);
        if (!useSubtitles)
        {
            progress.Report(JobProgress.Stage("Subtitles skipped as requested."));
        }
        else if (useNarration)
        {
            cues = narrationCues;
            progress.Report(JobProgress.Stage("Using subtitles from the Gemini narration to match the voice-over."));
        }
        else if (hasTranscriptCache)
        {
            progress.Report(JobProgress.Stage("Transcript cache found. Skipping subtitle download and transcription."));
        }
        else if (!isCondensed && subtitleSource.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            progress.Report(JobProgress.Stage("Looking for YouTube subtitles..."));
            try
            {
                var subtitle = await _ytDlp.DownloadSubtitleAsync(url, language, job, ct);
                if (subtitle is not null)
                {
                    var sourceCues = SubtitleParser.ParseFile(subtitle.Path);
                    cues = SubtitleParser.TrimToRange(sourceCues, clip.Start, clip.End);
                    if (cues.Count > 0)
                    {
                        var sourceType = subtitle.IsAutomatic ? "automatic" : "manual";
                        progress.Report(JobProgress.Stage($"Using {sourceType} YouTube subtitles ({subtitle.Language})."));
                    }
                    else subtitleProblem = "YouTube subtitles contain no text in this clip range.";
                }
                else subtitleProblem = "YouTube subtitles are unavailable in the selected language.";
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                subtitleProblem = "Could not retrieve YouTube subtitles: " + ex.Message;
            }
        }

        if (useSubtitles && !useNarration && cues.Count == 0)
        {
            var message = subtitleSource.Equals("whisper", StringComparison.OrdinalIgnoreCase)
                ? "Using Whisper Large-v3-Turbo for local transcription..."
                : $"{subtitleProblem ?? "YouTube subtitles are unavailable."} Continuing with Whisper Large-v3-Turbo...";
            progress.Report(JobProgress.Stage(message));
            cues = await _whisper.TranscribeAsync(source, language, job, ct);
        }

        if (useSubtitles && !useNarration && !hasTranscriptCache)
        {
            try { _cache.StoreTranscript(transcriptCache, cues); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { progress.Report(JobProgress.Stage("Could not save the transcript cache. Rendering will continue.")); }
        }

        string? assFile = null;
        if (useSubtitles)
        {
            assFile = Path.Combine(job, "caption.ass");
            CaptionWriter.WriteAss(assFile, cues, style);
        }

        string? cropExpression = null;
        IReadOnlyList<SmartCropSegment> fullFrameSegments = [];
        if (useFourByFiveContentFrame && !clip.PreserveFullFrame)
        {
            progress.Report(JobProgress.Stage("Analyzing faces for the main 4:5 crop..."));
            var analysis = await AnalyzeFramingCachedAsync(source, job, ct, cropHeight: 1350);
            cropExpression = analysis.CropExpression;
            fullFrameSegments = analysis.FullFrameSegments;
            progress.Report(JobProgress.Stage(!analysis.IsAvailable
                ? "Face analysis is unavailable. The 4:5 area will use a centered crop."
                : !analysis.HasDetectedFace
                    ? "No face was detected. The full image will appear in the 4:5 area over a blurred background."
                    : "The main face is tracked in the 4:5 crop area."));
        }
        else if (!preserveSourceAspectRatio && !useFourByFiveContentFrame && !clip.PreserveFullFrame)
        {
            progress.Report(JobProgress.Stage("Analyzing faces for Smart Crop..."));
            var analysis = await AnalyzeFramingCachedAsync(source, job, ct, cropHeight: 1920);
            cropExpression = analysis.CropExpression;
            fullFrameSegments = analysis.FullFrameSegments;
            var fallbackSummary = fullFrameSegments.Count == 0
                ? string.Empty
                : $" {fullFrameSegments.Count} segments without a detected face will show the full video over a blurred background.";
            progress.Report(JobProgress.Stage(!analysis.IsAvailable
                ? "Face analysis is unavailable. Using a centered crop as a fallback."
                : !analysis.HasDetectedFace
                    ? "No face was detected. The full clip will appear over a blurred background."
                    : $"The main face is tracked. Smart Crop is active.{fallbackSummary}"));
        }

        progress.Report(JobProgress.Stage(preserveSourceAspectRatio
            ? "Preserving the source aspect ratio..."
            : "Rendering 9:16 video..."));

        var thumbnailPath = Path.ChangeExtension(output, ".jpg");
        var heroSec = clip.HeroFrameSeconds ?? clip.Start;
        var relativeHero = ThumbnailComposer.CalculateRelativeHeroTime(clip, heroSec);
        var hookText = !string.IsNullOrWhiteSpace(clip.ThumbnailHook)
            ? clip.ThumbnailHook
            : (!string.IsNullOrWhiteSpace(clip.Hook) ? clip.Hook : "KLIP TERBAIK");

        var openingDuration = clip.OpeningMotionDurationSeconds > 0 ? clip.OpeningMotionDurationSeconds : 3.0;
        var transitionPreset = !string.IsNullOrWhiteSpace(clip.OpeningTransitionPreset)
            ? clip.OpeningTransitionPreset
            : thumbnailStyle.OpeningTransitionPreset;

        try
        {
            progress.Report(JobProgress.Stage("Membuat cover thumbnail 9:16 dari hero frame video..."));
            await ThumbnailComposer.GenerateStaticThumbnailAsync(
                source, relativeHero, hookText, thumbnailPath, job, cropExpression,
                clip.PreserveFullFrame, thumbnailStyle, ct, fullFrameSegments);
            progress.Report(JobProgress.Stage("Cover thumbnail selesai. Memulai render video utama..."));

            if (clip.EnableOpeningMotion && thumbnailStyle.HookEnabled && !preserveSourceAspectRatio)
            {
                string? coldOpenVoPath = null;
                string? coldOpenAssPath = null;
                var spokenHookText = !string.IsNullOrWhiteSpace(clip.Hook) ? clip.Hook.Trim() : hookText;

                if (clip.EnableColdOpenVo && !string.IsNullOrWhiteSpace(spokenHookText))
                {
                    try
                    {
                        progress.Report(JobProgress.Stage("Membuat VO Cold-Open Hook..."));
                        coldOpenVoPath = await _tts.GenerateAsync(spokenHookText, ttsOptions, progress, ct);
                        var voProbe = await MediaProbe.ProbeAsync(coldOpenVoPath, ct);
                        if (useSubtitles && voProbe.DurationSeconds is > 0.2)
                        {
                            coldOpenAssPath = Path.Combine(job, "cold_open_caption.ass");
                            CaptionWriter.WriteAss(coldOpenAssPath,
                            [
                                new SubtitleCue
                                {
                                    Start = 0.05,
                                    End = voProbe.DurationSeconds.Value + 0.10,
                                    Text = spokenHookText
                                }
                            ], style);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        progress.Report(JobProgress.Stage($"VO Cold-Open dilewati ({ex.Message}); lanjut dengan audio klip."));
                        coldOpenVoPath = null;
                        coldOpenAssPath = null;
                    }
                }

                progress.Report(JobProgress.Stage($"Rendering Opening Video Motion Composite ({openingDuration:0.#}s)..."));
                var openingMp4 = Path.Combine(job, "opening_motion.mp4");
                await ThumbnailComposer.RenderOpeningMotionCompositeAsync(
                    source, relativeHero, hookText, openingMp4, job, cropExpression,
                    clip.PreserveFullFrame, thumbnailStyle, openingDuration, ct, fullFrameSegments, perf,
                    coldOpenVoPath, ttsOptions, coldOpenAssPath);

                var mainRenderedMp4 = Path.Combine(job, "main_rendered.mp4");
                await _renderer.RenderAsync(source, assFile, mainRenderedMp4, job, cropExpression, clip.PreserveFullFrame,
                    fullFrameSegments, framePngPath, style.FontFilePath, preserveSourceAspectRatio,
                    useFourByFiveContentFrame, narrationTracks, ttsOptions, ct, progress);

                progress.Report(JobProgress.Stage($"Menyatukan Cold-Open ke video utama (transisi: {transitionPreset})..."));
                await ThumbnailComposer.PrependOpeningToVideoAsync(
                    openingMp4, mainRenderedMp4, output, job, ct, perf, transitionPreset);
                await VideoMetadataCodec.WriteAsync(output, metadataTitle, metadataDescription, job, ct, clip.PublishDay, clip.PublishSlot);
            }
            else
            {
                await _renderer.RenderAsync(source, assFile, output, job, cropExpression, clip.PreserveFullFrame,
                    fullFrameSegments, framePngPath, style.FontFilePath, preserveSourceAspectRatio,
                    useFourByFiveContentFrame, narrationTracks, ttsOptions, ct, progress);

                progress.Report(JobProgress.Stage("Membuat cover thumbnail 9:16 statis dengan teks hook..."));
                await ThumbnailComposer.GenerateStaticThumbnailAsync(
                    source, relativeHero, hookText, thumbnailPath, job, cropExpression,
                    clip.PreserveFullFrame, thumbFont, fontsDir, ct);
            }

            progress.Report(JobProgress.Stage("Cover thumbnail 9:16 siap: " + Path.GetFileName(thumbnailPath)));

            if (useGoogleFlowIntro && !string.IsNullOrWhiteSpace(googleFlowAssetPath) && File.Exists(googleFlowAssetPath))
            {
                await PrependGoogleFlowIntroAsync(
                    output, googleFlowAssetPath, clip.ThumbnailHook, ttsOptions, job, progress, ct);
            }
        }
        catch
        {
            TryDeleteFile(output); // jangan tinggalkan mp4 setengah jadi
            TryDeleteFile(thumbnailPath);
            throw;
        }

        activeLock.Dispose();
        TryDeleteFolder(job); // hanya folder kerja milik job ini, hanya bila sukses
        return output;
    }

    public async Task<byte[]> RenderThumbnailPreviewAsync(
        string url, ClipCandidate clip, string hookText, ThumbnailHookStyle thumbnailStyle,
        bool preserveSourceAspectRatio, bool useFourByFiveContentFrame,
        IProgress<JobProgress> progress, CancellationToken ct)
    {
        var job = Path.Combine(_workRoot, "thumbnail-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        using var activeLock = TempCacheService.AcquireActiveLock(job);
        using var cacheLock = _cache.AcquireActiveLock();
        try
        {
            string source;
            if (clip.KeptSegments.Count > 0)
            {
                source = await DownloadAndJoinSegmentsAsync(url, clip.KeptSegments, job, progress, ct);
            }
            else
            {
                var cachedVideo = _cache.GetVideoPath(url, clip.Start, clip.End);
                if (_cache.TryGetVideo(cachedVideo))
                {
                    source = cachedVideo;
                }
                else
                {
                    progress.Report(JobProgress.Stage("Downloading the selected clip once to build an exact thumbnail preview..."));
                    var downloaded = await _ytDlp.DownloadSectionAsync(
                        url, clip.Start, clip.End, Path.Combine(job, "preview-source.mp4"), job,
                        progress.Report, ct);
                    try
                    {
                        _cache.StoreVideo(downloaded, cachedVideo);
                        source = cachedVideo;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        source = downloaded;
                    }
                }
            }

            string? cropExpression = null;
            if (useFourByFiveContentFrame && !clip.PreserveFullFrame)
            {
                var analysis = await AnalyzeFramingCachedAsync(source, job, ct, cropHeight: 1350);
                cropExpression = analysis.CropExpression;
            }
            else if (!preserveSourceAspectRatio && !useFourByFiveContentFrame && !clip.PreserveFullFrame)
            {
                var analysis = await AnalyzeFramingCachedAsync(source, job, ct, cropHeight: 1920);
                cropExpression = analysis.CropExpression;
            }

            var heroSeconds = clip.HeroFrameSeconds ?? clip.Start;
            var relativeHero = ThumbnailComposer.CalculateRelativeHeroTime(clip, heroSeconds);
            var previewPath = Path.Combine(job, "thumbnail-preview.jpg");
            await ThumbnailComposer.GenerateStaticThumbnailAsync(
                source, relativeHero, hookText, previewPath, job, cropExpression,
                clip.PreserveFullFrame, thumbnailStyle, ct);
            return await File.ReadAllBytesAsync(previewPath, ct);
        }
        finally
        {
            TryDeleteFolder(job);
        }
    }

    public async Task<byte[]> ExtractRawHeroFrameAsync(
        string url, ClipCandidate clip, IProgress<JobProgress> progress, CancellationToken ct)
    {
        var job = Path.Combine(_workRoot, "raw-frame-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(job);
        using var activeLock = TempCacheService.AcquireActiveLock(job);
        using var cacheLock = _cache.AcquireActiveLock();
        try
        {
            string source;
            if (clip.KeptSegments.Count > 0)
            {
                source = await DownloadAndJoinSegmentsAsync(url, clip.KeptSegments, job, progress, ct);
            }
            else
            {
                var cachedVideo = _cache.GetVideoPath(url, clip.Start, clip.End);
                if (_cache.TryGetVideo(cachedVideo))
                {
                    source = cachedVideo;
                }
                else
                {
                    progress.Report(JobProgress.Stage("Downloading clip segment for clean raw frame extraction..."));
                    var downloaded = await _ytDlp.DownloadSectionAsync(
                        url, clip.Start, clip.End, Path.Combine(job, "raw-source.mp4"), job,
                        progress.Report, ct);
                    try
                    {
                        _cache.StoreVideo(downloaded, cachedVideo);
                        source = cachedVideo;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        source = downloaded;
                    }
                }
            }

            var heroSeconds = clip.HeroFrameSeconds ?? clip.Start;
            var relativeHero = Math.Max(0, ThumbnailComposer.CalculateRelativeHeroTime(clip, heroSeconds));
            var rawFramePath = Path.Combine(job, "raw_hero_frame.jpg");
            var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
            var seek = relativeHero.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

            var args = new[]
            {
                "-y",
                "-ss", seek,
                "-i", source,
                "-frames:v", "1",
                "-q:v", "2",
                rawFramePath
            };

            var res = await ProcessRunner.RunAsync(ffmpeg, args, job, cancellationToken: ct);
            if (res.ExitCode != 0 || !File.Exists(rawFramePath))
                throw new InvalidOperationException("Failed to extract raw hero frame: " + (res.Tail() ?? $"FFmpeg exited with code {res.ExitCode}."));

            return await File.ReadAllBytesAsync(rawFramePath, ct);
        }
        finally
        {
            TryDeleteFolder(job);
        }
    }
    private async Task<SmartCropAnalysis> AnalyzeFramingCachedAsync(
        string source, string job, CancellationToken ct, int cropHeight)
    {
        var cachePath = _cache.GetFramingPath(source, cropHeight);
        if (_cache.TryGetFraming(cachePath, out var cached)) return cached;
        var analysis = await new SmartCropAnalyzer().AnalyzeAsync(source, job, ct, cropHeight);
        try { _cache.StoreFraming(cachePath, analysis); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return analysis;
    }

    private async Task<string> DownloadAndJoinSegmentsAsync(
        string url, IReadOnlyList<CondensedSegment> segments, string job,
        IProgress<JobProgress> progress, CancellationToken ct)
    {
        var joinedCachePath = _cache.GetJoinedSegmentsPath(url, segments);
        if (_cache.TryGetVideo(joinedCachePath))
        {
            progress.Report(JobProgress.Stage("Cache rangkaian potongan cocok; melewati unduhan dan penyambungan."));
            return joinedCachePath;
        }

        var partPaths = new List<string>(segments.Count);
        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var cachedPart = _cache.GetVideoPath(url, segment.StartSeconds, segment.EndSeconds);
            if (_cache.TryGetVideo(cachedPart))
            {
                progress.Report(JobProgress.Stage($"Segment cache found for {i + 1}/{segments.Count}. Skipping download."));
                partPaths.Add(cachedPart);
                continue;
            }

            progress.Report(JobProgress.Stage($"Downloading segment {i + 1}/{segments.Count} ({segment.TimeRange})..."));
            var path = Path.Combine(job, $"part-{i + 1:000}.mp4");
            await _ytDlp.DownloadSectionAsync(url, segment.StartSeconds, segment.EndSeconds,
                path, job, p => progress.Report(p with
                {
                    Message = $"Downloading segment {i + 1}/{segments.Count}",
                    Percent = p.Percent is { } percent ? (i + percent / 100d) / segments.Count * 100 : null
                }), ct);
            try
            {
                _cache.StoreVideo(path, cachedPart);
                partPaths.Add(cachedPart);
                progress.Report(JobProgress.Stage($"Segment {i + 1}/{segments.Count} saved to the cache."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                partPaths.Add(path);
                progress.Report(JobProgress.Stage($"Could not cache segment {i + 1}. Rendering will continue."));
            }
        }

        var concatList = Path.Combine(job, "kept-segments.ffconcat");
        var lines = new List<string> { "ffconcat version 1.0" };
        lines.AddRange(partPaths.Select(path => "file '" + Path.GetFullPath(path).Replace("\\", "/").Replace("'", "'\\''") + "'"));
        await File.WriteAllLinesAsync(concatList, lines, new System.Text.UTF8Encoding(false), ct);

        var joined = Path.Combine(job, "video-ringkas-source.mp4");
        progress.Report(JobProgress.Stage($"Joining {segments.Count} segments in source order without changing playback speed..."));
        var result = await ProcessRunner.RunAsync(ProcessRunner.RequireTool("ffmpeg"),
            ["-y", "-fflags", "+genpts", "-f", "concat", "-safe", "0", "-i", concatList, "-c", "copy", "-movflags", "+faststart", joined],
            job, line =>
            {
                if (!string.IsNullOrWhiteSpace(line)) progress.Report(JobProgress.Stage(line.Trim()));
            }, ct);
        if (result.ExitCode != 0 || !File.Exists(joined) || new FileInfo(joined).Length < 20_000)
            throw new InvalidOperationException("Could not join the video segments. " + (result.Tail() ?? "The joined output file is empty."));
        try
        {
            _cache.StoreVideo(joined, joinedCachePath);
            progress.Report(JobProgress.Stage("Joined video saved to the cache. Subtitle and narration edits will not require another download."));
            return joinedCachePath;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            progress.Report(JobProgress.Stage("Could not cache the joined video. Rendering will continue."));
        }
        return joined;
    }

    /// <summary>Nama unik per video + klip + rentang waktu, supaya scan video lain tidak menimpa hasil sebelumnya.</summary>
    internal static string BuildFileName(string title, ClipCandidate clip)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var slug = new string(title.Select(c => invalid.Contains(c) || char.IsWhiteSpace(c) ? '_' : c).ToArray());
        slug = Regex.Replace(slug, "_+", "_").Trim('_', '.');
        if (slug.Length > 40) slug = slug[..40].TrimEnd('_', '.');
        if (slug.Length == 0) slug = "video";
        var prefix = clip.KeptSegments.Count > 0 ? "ringkas_" : string.Empty;
        return $"{slug}_{prefix}{clip.Name}_{TimeSpan.FromSeconds(clip.Start):hhmmss}-{TimeSpan.FromSeconds(clip.End):hhmmss}";
    }

    private async Task PrependGoogleFlowIntroAsync(
        string outputPath,
        string assetPath,
        string? thumbnailHook,
        TtsOptions ttsOptions,
        string job,
        IProgress<JobProgress> progress,
        CancellationToken ct)
    {
        var ffmpeg = ProcessRunner.FindTool("ffmpeg")
            ?? throw new FileNotFoundException("ffmpeg.exe tidak ditemukan untuk merender intro Google Flow.");
        var ext = Path.GetExtension(assetPath).ToLowerInvariant();
        var isImage = ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";
        var introPath = Path.Combine(job, "google_flow_intro.mp4");

        if (isImage)
        {
            string? voPath = null;
            var introDuration = 2.5;
            if (!string.IsNullOrWhiteSpace(thumbnailHook))
            {
                progress.Report(JobProgress.Stage("Membuat VO Text Hook untuk intro Google Flow..."));
                voPath = await _tts.GenerateAsync(thumbnailHook, ttsOptions, progress, ct);
                var voInfo = await MediaProbe.ProbeAsync(voPath, ct);
                if (voInfo.DurationSeconds is { } voDur && voDur > 0)
                    introDuration = Math.Max(1.5, voDur + 0.35);
            }

            var frames = Math.Max(45, (int)Math.Ceiling(introDuration * 30.0));
            var durStr = introDuration.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            var vol = Math.Clamp(ttsOptions.VolumePercent, 0, 200) / 100.0;
            var volStr = vol.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

            var args = new List<string> { "-y", "-loop", "1", "-i", assetPath };
            if (voPath is not null)
            {
                args.AddRange(["-i", voPath]);
            }
            else
            {
                args.AddRange(["-f", "lavfi", "-i", "anullsrc=channel_layout=stereo:sample_rate=44100"]);
            }

            args.AddRange([
                "-vf", $"scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,zoompan=z='min(zoom+0.0012,1.12)':d={frames}:x='iw/2-(iw/zoom/2)':y='ih/2-(ih/zoom/2)':s=1080x1920:fps=30,format=yuv420p",
                "-af", voPath is not null ? $"volume={volStr},apad=whole_dur={durStr}" : "anull",
                "-t", durStr,
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-ar", "44100", "-ac", "2", "-b:a", "192k",
                introPath
            ]);

            progress.Report(JobProgress.Stage($"Merender intro foto + VO ({durStr}s)..."));
            await ProcessRunner.RunAsync(ffmpeg, args, job, null, ct);
        }
        else
        {
            progress.Report(JobProgress.Stage("Menyesuaikan video intro Google Flow..."));
            var args = new List<string>
            {
                "-y", "-i", assetPath,
                "-vf", "scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,fps=30,format=yuv420p",
                "-c:v", "libx264", "-preset", "veryfast", "-crf", "20", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-ar", "44100", "-ac", "2", "-b:a", "192k",
                introPath
            };
            await ProcessRunner.RunAsync(ffmpeg, args, job, null, ct);
        }

        var mergedPath = Path.Combine(job, "merged_with_intro.mp4");
        progress.Report(JobProgress.Stage("Menggabungkan intro Google Flow dengan klip utama..."));
        var concatArgs = new List<string>
        {
            "-y", "-i", introPath, "-i", outputPath,
            "-filter_complex", "[0:v][0:a][1:v][1:a]concat=n=2:v=1:a=1[v][a]",
            "-map", "[v]", "-map", "[a]",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "19", "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-ar", "44100", "-ac", "2", "-b:a", "192k",
            "-movflags", "+faststart",
            mergedPath
        };
        await ProcessRunner.RunAsync(ffmpeg, concatArgs, job, null, ct);
        File.Move(mergedPath, outputPath, overwrite: true);
        progress.Report(JobProgress.Stage("Intro Google Flow berhasil digabungkan ke video."));
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
