using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfFlowDirection = System.Windows.FlowDirection;
using WpfPoint = System.Windows.Point;
using WpfSize = System.Windows.Size;
using HookPath = System.Windows.Shapes.Path;

namespace Clipper98;

public static class ThumbnailComposer
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static (string Line1, string Line2) SplitHookWords(string rawHook)
    {
        var clean = (rawHook ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(clean))
            return ("KLIP POPULER", "TONTON SAMPAI HABIS");

        var words = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 1)
            return (words[0], string.Empty);
        if (words.Length == 2)
            return (words[0], words[1]);
        if (words.Length == 3)
            return (words[0], $"{words[1]} {words[2]}");
        
        // Balance the two lines so long hooks stay visually centered as a block.
        var split = 1;
        var bestDifference = int.MaxValue;
        for (var candidate = 1; candidate < words.Length; candidate++)
        {
            var firstLength = string.Join(" ", words.Take(candidate)).Length;
            var secondLength = string.Join(" ", words.Skip(candidate)).Length;
            var difference = Math.Abs(firstLength - secondLength);
            if (difference < bestDifference)
            {
                bestDifference = difference;
                split = candidate;
            }
        }

        var l1 = string.Join(" ", words.Take(split));
        var l2 = string.Join(" ", words.Skip(split));
        return (l1, l2);
    }

    public static void WriteHookOverlayPng(string outputPath, string rawHook, ThumbnailHookStyle style)
    {
        var (line1, line2) = SplitHookWords(rawHook);
        var hasLine2 = !string.IsNullOrWhiteSpace(line2);
        var canvas = new Canvas { Width = 1080, Height = 1920, ClipToBounds = false };
        var familyName = string.IsNullOrWhiteSpace(style.FontName) ? "Anton" : style.FontName.Trim();
        var family = !string.IsNullOrWhiteSpace(style.FontFilePath) && File.Exists(style.FontFilePath)
            ? SubtitleFonts.ResolvePreviewFamily(new SubtitleFontOption { FamilyName = familyName, FilePath = style.FontFilePath })
            : new WpfFontFamily(familyName);
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
        var size = Math.Clamp(style.FontSize, 48, 220);
        var firstSize = hasLine2 ? size * 0.72 : size;
        var first = MakeHookText(line1, typeface, firstSize, ParseColor(style.FirstLineColor, Colors.White));
        var secondLines = hasLine2
            ? WrapHookLine(line2, typeface, size, ParseColor(style.SecondLineColor, Colors.Yellow))
            : [];

        var lineSpacing = Math.Clamp(style.LineSpacing, 0, 100);
        var secondHeight = secondLines.Sum(line => line.Layout.Height) + Math.Max(0, secondLines.Count - 1) * lineSpacing;
        var totalHeight = first.Layout.Height + (secondLines.Count == 0 ? 0 : lineSpacing + secondHeight);
        var top = Math.Clamp(style.PositionY, 150, 1770) - totalHeight / 2;
        AddHookLine(canvas, first, top, style, isFirstLine: true);
        var secondTop = top + first.Layout.Height + lineSpacing;
        foreach (var second in secondLines)
        {
            AddHookLine(canvas, second, secondTop, style, isFirstLine: false);
            secondTop += second.Layout.Height + lineSpacing;
        }

        canvas.Measure(new WpfSize(1080, 1920));
        canvas.Arrange(new Rect(0, 0, 1080, 1920));
        canvas.UpdateLayout();
        var bitmap = new RenderTargetBitmap(1080, 1920, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(canvas);
        bitmap.Freeze();
        using var stream = File.Create(outputPath);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
    }

    private static (FormattedText Layout, Geometry Geometry, WpfBrush Fill) MakeHookText(
        string text, Typeface typeface, double size, WpfColor color)
    {
        var layout = new FormattedText(text, Inv, WpfFlowDirection.LeftToRight, typeface, size,
            new SolidColorBrush(color), 1.0)
        {
            MaxTextWidth = 960,
            TextAlignment = TextAlignment.Center,
            Trimming = TextTrimming.CharacterEllipsis
        };
        return (layout, layout.BuildGeometry(new WpfPoint(0, 0)), new SolidColorBrush(color));
    }

    private static List<(FormattedText Layout, Geometry Geometry, WpfBrush Fill)> WrapHookLine(
        string text, Typeface typeface, double size, WpfColor color)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<(FormattedText Layout, Geometry Geometry, WpfBrush Fill)>();
        var current = new StringBuilder();
        foreach (var word in words)
        {
            var candidate = current.Length == 0 ? word : current + " " + word;
            var measured = MakeHookText(candidate, typeface, size, color);
            if (current.Length > 0 && measured.Geometry.Bounds.Width > 960)
            {
                result.Add(MakeHookText(current.ToString(), typeface, size, color));
                current.Clear();
                current.Append(word);
            }
            else
            {
                if (current.Length > 0) current.Append(' ');
                current.Append(word);
            }
        }

        if (current.Length > 0)
            result.Add(MakeHookText(current.ToString(), typeface, size, color));
        return result;
    }

    private static void AddHookLine(
        Canvas canvas, (FormattedText Layout, Geometry Geometry, WpfBrush Fill) text,
        double top, ThumbnailHookStyle style, bool isFirstLine)
    {
        var bounds = text.Geometry.Bounds;
        var left = (1080 - bounds.Width) / 2 - bounds.X;
        var glyphTop = top - bounds.Y;
        var outline = Math.Clamp(style.OutlineSize, 0, 40);

        if (isFirstLine && style.BadgeEnabled && !style.BadgeShape.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            const double paddingX = 28;
            const double paddingY = 14;
            // Measure actual glyph bounds so the badge stays centered under the visible text.
            var badgeWidth = Math.Min(1024, bounds.Width + paddingX * 2);
            var badgeHeight = text.Layout.Height + paddingY * 2;
            var isTelemetry = style.BadgeShape.Equals("telemetry", StringComparison.OrdinalIgnoreCase);
            var radius = style.BadgeShape.ToLowerInvariant() switch
            {
                "rounded" => 14,
                "pill" => badgeHeight / 2,
                "telemetry" => 6,
                _ => 0
            };
            var badge = new Border
            {
                Width = badgeWidth,
                Height = badgeHeight,
                CornerRadius = new CornerRadius(radius),
                Background = new SolidColorBrush(ParseColor(style.BadgeColor, Colors.Red)),
                Effect = CreateShadow(style)
            };
            var badgeLeft = (1080 - badgeWidth) / 2;
            Canvas.SetLeft(badge, badgeLeft);
            Canvas.SetTop(badge, top - paddingY);
            canvas.Children.Add(badge);

            if (isTelemetry)
            {
                var accentBar = new Border
                {
                    Width = 10,
                    Height = badgeHeight,
                    CornerRadius = new CornerRadius(4, 0, 0, 4),
                    Background = new SolidColorBrush(WpfColor.FromRgb(239, 68, 68))
                };
                Canvas.SetLeft(accentBar, badgeLeft);
                Canvas.SetTop(accentBar, top - paddingY);
                canvas.Children.Add(accentBar);
            }
        }

        var outlineBrush = new SolidColorBrush(ParseColor(style.OutlineColor, Colors.Black));
        var path = new HookPath
        {
            Data = text.Geometry,
            Fill = text.Fill,
            Stroke = outline > 0 ? outlineBrush : null,
            StrokeThickness = outline,
            StrokeLineJoin = PenLineJoin.Round,
            Effect = CreateShadow(style),
            SnapsToDevicePixels = true
        };
        Canvas.SetLeft(path, left);
        Canvas.SetTop(path, glyphTop);
        canvas.Children.Add(path);
    }

    private static DropShadowEffect? CreateShadow(ThumbnailHookStyle style) => !style.ShadowEnabled
        ? null
        : new DropShadowEffect
        {
            Color = ParseColor(style.ShadowColor, Colors.Black),
            BlurRadius = Math.Clamp(style.ShadowBlur, 0, 40),
            ShadowDepth = Math.Clamp(style.ShadowOffset, 0, 30),
            Direction = 315,
            Opacity = Math.Clamp(style.ShadowOpacity, 0, 1)
        };

    private static WpfColor ParseColor(string? value, WpfColor fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        try { return (WpfColor)WpfColorConverter.ConvertFromString(value)!; }
        catch (FormatException) { return fallback; }
        catch (InvalidCastException) { return fallback; }
    }

    public static double CalculateRelativeHeroTime(ClipCandidate clip, double heroSeconds)
    {
        if (clip.KeptSegments.Count > 0)
        {
            var accum = 0d;
            foreach (var seg in clip.KeptSegments)
            {
                if (heroSeconds >= seg.StartSeconds && heroSeconds <= seg.EndSeconds)
                    return accum + (heroSeconds - seg.StartSeconds);
                accum += seg.DurationSeconds;
            }
            return Math.Min(Math.Max(0, accum * 0.5), Math.Max(0, heroSeconds));
        }

        var rel = heroSeconds - clip.Start;
        var total = Math.Max(0.5, clip.End - clip.Start);
        if (rel < 0 || rel >= total)
            rel = total * 0.5;
        return rel;
    }

    public static async Task GenerateStaticThumbnailAsync(
        string sourceVideo,
        double relativeHeroSeconds,
        string hookText,
        string outputJpgPath,
        string workDir,
        string? cropExpression,
        bool preserveFullFrame,
        ThumbnailHookStyle hookStyle,
        CancellationToken ct,
        IReadOnlyList<SmartCropSegment>? fullFrameSegments = null)
    {
        var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
        var hasHook = hookStyle.HookEnabled;
        var overlayPath = Path.Combine(workDir, "thumbnail_hook.png");
        if (hasHook) WriteHookOverlayPng(overlayPath, hookText, hookStyle);

        var useFullFrame = preserveFullFrame || IsHeroInFullFrameSegment(relativeHeroSeconds, fullFrameSegments);
        string baseFilter;
        if (useFullFrame)
        {
            baseFilter = "[0:v]format=yuv420p,split=2[widebg][widefg];[widebg]scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920,boxblur=22:10[bg];[widefg]scale=1080:1920:force_original_aspect_ratio=decrease[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,format=yuv420p[base]";
        }
        else
        {
            var x = ShiftCropExpressionTime(cropExpression, relativeHeroSeconds);
            baseFilter = $"[0:v]format=yuv420p,scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920:x='{x}':y=0[base]";
        }
        var filter = hasHook
            ? $"{baseFilter};[1:v]format=rgba[hook];[base][hook]overlay=0:0:format=auto[out]"
            : $"{baseFilter};[base]null[out]";

        var args = new List<string>
        {
            "-y",
            "-ss", relativeHeroSeconds.ToString("0.###", Inv),
            "-i", sourceVideo
        };
        if (hasHook) args.AddRange(["-i", overlayPath]);
        args.AddRange([
            "-filter_complex", filter,
            "-map", "[out]",
            "-frames:v", "1",
            "-q:v", "1",
            outputJpgPath
        ]);

        var res = await ProcessRunner.RunAsync(ffmpeg, args, workDir, null, ct);
        if (res.ExitCode != 0 || !File.Exists(outputJpgPath))
            throw new InvalidOperationException("Gagal membuat cover thumbnail statis. " + res.Tail());
    }

    public static async Task<string> RenderOpeningMotionCompositeAsync(
        string sourceVideo,
        double relativeHeroSeconds,
        string hookText,
        string outputOpeningMp4,
        string workDir,
        string? cropExpression,
        bool preserveFullFrame,
        ThumbnailHookStyle hookStyle,
        double openingDurationSeconds,
        CancellationToken ct,
        IReadOnlyList<SmartCropSegment>? fullFrameSegments = null,
        RenderPerformanceOptions? performance = null,
        string? coldOpenVoAudioPath = null,
        TtsOptions? ttsOptions = null,
        string? coldOpenAssPath = null)
    {
        var perf = performance ?? new RenderPerformanceOptions();
        var renderThreads = perf.ResolveThreads();
        var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
        var overlayPath = Path.Combine(workDir, "thumbnail_hook.png");
        WriteHookOverlayPng(overlayPath, hookText, hookStyle);

        var duration = openingDurationSeconds > 0 ? openingDurationSeconds : 3.0;
        var hasColdOpenVo = !string.IsNullOrWhiteSpace(coldOpenVoAudioPath) && File.Exists(coldOpenVoAudioPath);
        if (hasColdOpenVo)
        {
            var voProbe = await MediaProbe.ProbeAsync(coldOpenVoAudioPath!, ct);
            if (voProbe.DurationSeconds is > 0.2)
            {
                // Sesuaikan durasi cold-open dengan durasi VO + padding 0.35s agar kalimat selesai utuh sebelum transisi.
                duration = Math.Clamp(Math.Max(duration, voProbe.DurationSeconds.Value + 0.35), 1.5, 6.0);
            }
        }

        var useFullFrame = preserveFullFrame || IsHeroInFullFrameSegment(relativeHeroSeconds, fullFrameSegments);
        string vFilter;
        if (useFullFrame)
        {
            vFilter = "[0:v]setpts=PTS-STARTPTS,format=yuv420p,split=2[widebg][widefg];[widebg]scale=360:640:force_original_aspect_ratio=increase:flags=bilinear,crop=360:640,boxblur=8:2,scale=1080:1920:flags=bilinear[bg];[widefg]scale=1080:1920:force_original_aspect_ratio=decrease[fg];[bg][fg]overlay=(W-w)/2:(H-h)/2,scale=1080:1920,format=yuv420p[base_raw]";
        }
        else
        {
            var x = ShiftCropExpressionTime(cropExpression, relativeHeroSeconds);
            vFilter = $"[0:v]setpts=PTS-STARTPTS,format=yuv420p,scale=1080:1920:force_original_aspect_ratio=increase,crop=1080:1920:x='{x}':y=0,scale=1080:1920,format=yuv420p[base_raw]";
        }

        // Subtle CapCut-style camera push-in on the background during the opening hook.
        var durStr = duration.ToString("0.###", Inv);
        var bgPush = $"[base_raw]scale=w='trunc(iw*(1+0.05*min(t/{durStr},1))/2)*2':h='trunc(ih*(1+0.05*min(t/{durStr},1))/2)*2':eval=frame,crop=1080:1920,format=yuv420p[base]";
        var hasAudio = (await MediaProbe.ProbeAsync(sourceVideo, ct)).HasAudio;
        var hasAss = !string.IsNullOrWhiteSpace(coldOpenAssPath) && File.Exists(coldOpenAssPath);
        var filter = BuildOpeningAnimationFilter(vFilter, bgPush, hookStyle.OpeningAnimationPreset, hasAss ? coldOpenAssPath : null);

        var baseArgs = new List<string>
        {
            "-y",
            "-hwaccel", "auto",
            "-threads", renderThreads.ToString(CultureInfo.InvariantCulture),
            "-ss", relativeHeroSeconds.ToString("0.###", Inv),
            "-t", duration.ToString("0.###", Inv),
            "-i", sourceVideo,
            "-loop", "1", "-framerate", "30", "-i", overlayPath
        };

        var nextInputIndex = 2;
        var voInputIndex = -1;
        if (hasColdOpenVo)
        {
            baseArgs.AddRange(["-i", coldOpenVoAudioPath!]);
            voInputIndex = nextInputIndex++;
        }

        var nullAudioIndex = -1;
        if (!hasAudio)
        {
            baseArgs.AddRange(["-f", "lavfi", "-t", duration.ToString("0.###", Inv), "-i", "anullsrc=channel_layout=stereo:sample_rate=48000"]);
            nullAudioIndex = nextInputIndex++;
        }

        var durStrAudio = duration.ToString("0.###", Inv);
        var fadeStart = Math.Max(0.2, duration - 0.25).ToString("0.###", Inv);

        if (hasColdOpenVo)
        {
            var voVol = Math.Clamp((ttsOptions?.VolumePercent ?? 100) / 100.0, 0.1, 3.0).ToString("0.###", Inv);
            var origVol = Math.Clamp((ttsOptions?.OriginalVolumePercent ?? 35) / 100.0, 0.0, 2.0).ToString("0.###", Inv);
            var srcStream = hasAudio ? "0:a" : $"{nullAudioIndex}:a";
            filter += $";[{srcStream}]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,volume={origVol},apad,atrim=0:{durStrAudio}[a_orig]" +
                      $";[{voInputIndex}:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,volume={voVol},apad,atrim=0:{durStrAudio}[a_vo]" +
                      $";[a_orig][a_vo]amix=inputs=2:duration=first:dropout_transition=0:normalize=0,afade=t=out:st={fadeStart}:d=0.20[aout]";
        }
        else if (hasAudio)
        {
            filter += $";[0:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,afade=t=out:st={fadeStart}:d=0.25,apad,atrim=0:{durStrAudio}[aout]";
        }
        else
        {
            filter += $";[{nullAudioIndex}:a]aformat=sample_rates=48000:channel_layouts=stereo,atrim=0:{durStrAudio}[aout]";
        }

        baseArgs.AddRange([
            "-filter_complex_threads", renderThreads.ToString(CultureInfo.InvariantCulture),
            "-filter_complex", filter,
            "-map", "[vout]",
            "-map", "[aout]"
        ]);

        var tailArgs = new List<string>
        {
            "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "320k", "-ar", "48000", "-ac", "2",
            "-t", duration.ToString("0.###", Inv),
            outputOpeningMp4
        };

        var res = await FfmpegEncoderHelper.RunWithFallbackAsync(
            ffmpeg, baseArgs, tailArgs, outputOpeningMp4, workDir, perf, null, ct);
        if (res.ExitCode != 0 || !File.Exists(outputOpeningMp4))
            throw new InvalidOperationException("Gagal merender Opening Video Motion Composite. " + res.Tail());

        return outputOpeningMp4;
    }

    public static async Task PrependOpeningToVideoAsync(
        string openingMp4,
        string mainVideoMp4,
        string finalOutputMp4,
        string workDir,
        CancellationToken ct,
        RenderPerformanceOptions? performance = null,
        string? transitionPreset = null)
    {
        var perf = performance ?? new RenderPerformanceOptions();
        var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
        var renderThreads = perf.ResolveThreads();
        var openingProbe = await MediaProbe.ProbeAsync(openingMp4, ct);
        var mainProbe = await MediaProbe.ProbeAsync(mainVideoMp4, ct);

        var presetKey = (transitionPreset ?? "smoothleft").Trim().ToLowerInvariant();
        var isHardCut = presetKey is "none" or "cut" or "hardcut";
        var xfadeName = presetKey switch
        {
            "smoothright" or "slideright" or "whipright" => "smoothright",
            "fadewhite" or "flash" or "flashwhite" => "fadewhite",
            "zoomin" or "zoom" => "zoomin",
            _ => "smoothleft"
        };

        var baseArgs = new List<string>
        {
            "-y",
            "-threads", renderThreads.ToString(CultureInfo.InvariantCulture),
            "-i", openingMp4,
            "-i", mainVideoMp4
        };

        var openingDur = Math.Max(0.6, openingProbe.DurationSeconds ?? 3.0);
        var mainDur = Math.Max(0.5, mainProbe.DurationSeconds ?? 5.0);
        var transDur = Math.Min(0.25, Math.Min(openingDur * 0.25, mainDur * 0.25));
        var useXfade = !isHardCut && transDur >= 0.08 && openingDur > transDur + 0.15;
        var offset = Math.Max(0.05, openingDur - transDur - 0.05);
        var transDurStr = transDur.ToString("0.###", Inv);
        var offsetStr = offset.ToString("0.###", Inv);

        var targetFps = mainProbe.FrameRate is > 0 ? Math.Min(60.0, mainProbe.FrameRate.Value) : 30.0;
        var fpsStr = targetFps.ToString("0.###", Inv);
        var v0Norm = $"[0:v]scale=1080:1920:force_original_aspect_ratio=decrease,pad=1080:1920:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsStr},format=yuv420p,setpts=PTS-STARTPTS[v0]";
        var v1Norm = $"[1:v]scale=1080:1920:force_original_aspect_ratio=decrease,pad=1080:1920:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsStr},format=yuv420p,setpts=PTS-STARTPTS[v1]";

        string filterComplex;
        if (openingProbe.HasAudio && mainProbe.HasAudio)
        {
            if (useXfade)
            {
                filterComplex =
                    $"{v0Norm};{v1Norm};" +
                    $"[v0][v1]xfade=transition={xfadeName}:duration={transDurStr}:offset={offsetStr},format=yuv420p[vout];" +
                    "[0:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a0];" +
                    "[1:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a1];" +
                    $"[a0][a1]acrossfade=d={transDurStr}:c1=tri:c2=tri[aout]";
            }
            else
            {
                filterComplex =
                    $"{v0Norm};[0:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a0];" +
                    $"{v1Norm};[1:a]aresample=async=1:first_pts=0,aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a1];" +
                    "[v0][a0][v1][a1]concat=n=2:v=1:a=1[vout][aout]";
            }
        }
        else if (openingProbe.HasAudio)
        {
            var mainDurStr = mainDur.ToString("0.###", Inv);
            baseArgs.AddRange(["-f", "lavfi", "-t", mainDurStr, "-i", "anullsrc=channel_layout=stereo:sample_rate=48000"]);
            if (useXfade)
            {
                filterComplex =
                    $"{v0Norm};{v1Norm};" +
                    $"[v0][v1]xfade=transition={xfadeName}:duration={transDurStr}:offset={offsetStr},format=yuv420p[vout];" +
                    "[0:a]aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a0];" +
                    "[2:a]aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a1];" +
                    $"[a0][a1]acrossfade=d={transDurStr}:c1=tri:c2=tri[aout]";
            }
            else
            {
                filterComplex =
                    $"{v0Norm};[0:a]aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a0];" +
                    $"{v1Norm};[2:a]aformat=sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a1];" +
                    "[v0][a0][v1][a1]concat=n=2:v=1:a=1[vout][aout]";
            }
        }
        else
        {
            filterComplex = useXfade
                ? $"{v0Norm};{v1Norm};[v0][v1]xfade=transition={xfadeName}:duration={transDurStr}:offset={offsetStr},format=yuv420p[vout]"
                : $"{v0Norm};{v1Norm};[v0][v1]concat=n=2:v=1:a=0[vout]";
        }

        baseArgs.AddRange([
            "-filter_complex_threads", renderThreads.ToString(CultureInfo.InvariantCulture),
            "-filter_complex", filterComplex,
            "-map", "[vout]"
        ]);
        if (openingProbe.HasAudio || mainProbe.HasAudio) baseArgs.AddRange(["-map", "[aout]"]);

        var tailArgs = new List<string>
        {
            "-r", fpsStr,
            "-pix_fmt", "yuv420p",
            "-c:a", "aac", "-b:a", "320k", "-ar", "48000", "-ac", "2",
            "-movflags", "+faststart",
            finalOutputMp4
        };

        var res = await FfmpegEncoderHelper.RunWithFallbackAsync(
            ffmpeg, baseArgs, tailArgs, finalOutputMp4, workDir, perf, null, ct);
        if (res.ExitCode != 0 || !File.Exists(finalOutputMp4))
            throw new InvalidOperationException("Gagal menggabungkan Opening Motion dengan video utama. " + res.Tail(15));
    }

    private static bool IsHeroInFullFrameSegment(double relativeHeroSeconds, IReadOnlyList<SmartCropSegment>? segments) =>
        segments is not null && segments.Any(seg => relativeHeroSeconds >= seg.Start && relativeHeroSeconds <= seg.End);

    private static string ShiftCropExpressionTime(string? cropExpression, double relativeHeroSeconds)
    {
        if (string.IsNullOrWhiteSpace(cropExpression))
            return "(in_w-out_w)/2";
        if (relativeHeroSeconds <= 0.001)
            return cropExpression;
        var offset = relativeHeroSeconds.ToString("0.###", Inv);
        return Regex.Replace(cropExpression, @"t", $"(t+{offset})");
    }

    private static string BuildOpeningAnimationFilter(string vFilter, string bgPush, string? preset, string? assPath = null)
    {
        var key = (preset ?? "pop").Trim().ToLowerInvariant();
        var subSuffix = string.IsNullOrWhiteSpace(assPath)
            ? ",format=yuv420p[vout]"
            : $",ass='{EscapeFilterPath(assPath)}',format=yuv420p[vout]";

        return key switch
        {
            "static" =>
                $"{vFilter};{bgPush};[1:v]format=rgba[hook];" +
                $"[base][hook]overlay=(W-w)/2:(H-h)/2:shortest=1:format=auto{subSuffix}",
            "whip" =>
                $"{vFilter};{bgPush};[1:v]format=rgba,fade=t=in:st=0:d=0.14:alpha=1[hook];" +
                $"[base][hook]overlay='if(lt(t,0.22),-W+(W-w)/2+W*(1-(1-t/0.22)*(1-t/0.22)),(W-w)/2)':(H-h)/2:shortest=1:format=auto{subSuffix}",
            "wipe" =>
                $"{vFilter};{bgPush};[1:v]format=rgba,fade=t=in:st=0:d=0.18:alpha=1[hook];" +
                $"[base][hook]overlay=(W-w)/2:'if(lt(t,0.24),-30*(1-t/0.24),0)':shortest=1:format=auto{subSuffix}",
            "slam" or "zoom" =>
                $"{vFilter};{bgPush};[1:v]format=rgba,fade=t=in:st=0:d=0.12:alpha=1," +
                "scale=w='iw*(if(lt(t,0.28),1+0.45*(1-t/0.28)*(1-t/0.28),1))':h='ih*(if(lt(t,0.28),1+0.45*(1-t/0.28)*(1-t/0.28),1))':eval=frame,format=rgba[hook];" +
                $"[base][hook]overlay=(W-w)/2:(H-h)/2:shortest=1:format=auto{subSuffix}",
            "slide" =>
                $"{vFilter};{bgPush};[1:v]format=rgba,fade=t=in:st=0:d=0.22:alpha=1[hook];" +
                $"[base][hook]overlay=(W-w)/2:'if(lt(t,0.32),90*(1-t/0.32)*(1-t/0.32),0)':shortest=1:format=auto{subSuffix}",
            "fade" =>
                $"{vFilter};{bgPush};[1:v]format=rgba,fade=t=in:st=0:d=0.35:alpha=1[hook];" +
                $"[base][hook]overlay=(W-w)/2:(H-h)/2:shortest=1:format=auto{subSuffix}",
            _ => // "pop"
                $"{vFilter};{bgPush};[1:v]format=rgba,fade=t=in:st=0:d=0.14:alpha=1," +
                "scale=w='iw*(if(lt(t,0.22),0.55+0.53*(1-(1-t/0.22)*(1-t/0.22)),if(lt(t,0.36),1.08-0.08*((t-0.22)/0.14),1)))':" +
                "h='ih*(if(lt(t,0.22),0.55+0.53*(1-(1-t/0.22)*(1-t/0.22)),if(lt(t,0.36),1.08-0.08*((t-0.22)/0.14),1)))':eval=frame,format=rgba[hook];" +
                $"[base][hook]overlay=(W-w)/2:(H-h)/2:shortest=1:format=auto{subSuffix}"
        };
    }

    private static string EscapeFilterPath(string path) => path.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\'");
}
