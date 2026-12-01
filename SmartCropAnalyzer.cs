using System.Globalization;
using OpenCvSharp;

namespace Clipper98;

/// <summary>Melacak wajah utama pada sampel 2 fps dan mengkurasi segmen full-frame vs crop yang halus.</summary>
public sealed record SmartCropSegment(double Start, double End);
public sealed record SmartCropAnalysis(
    bool IsAvailable,
    bool HasDetectedFace,
    string? CropExpression,
    IReadOnlyList<SmartCropSegment> FullFrameSegments);

public sealed class SmartCropAnalyzer
{
    private const double SampleFps = 2.0;
    private const double SampleInterval = 1.0 / SampleFps;
    private const int MinimumNoFaceSamples = 4; // 2.0 detik tanpa wajah -> full-frame

    public async Task<SmartCropAnalysis> AnalyzeAsync(
        string videoFile, string workDir, CancellationToken ct, int cropHeight = 1920)
    {
        try
        {
            Cv2.SetNumThreads(Math.Max(1, Environment.ProcessorCount));
            var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
            var model = Path.Combine(AppContext.BaseDirectory, "tools", "models", "haarcascade_frontalface_default.xml");
            if (!File.Exists(model)) return Unavailable();

            var sampleDir = Path.Combine(workDir, "face-samples");
            Directory.CreateDirectory(sampleDir);
            var template = Path.Combine(sampleDir, "frame-%04d.jpg");
            var extract = await ProcessRunner.RunAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-threads", Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture), "-y", "-i", videoFile, "-vf", $"fps={SampleFps.ToString("0.#", CultureInfo.InvariantCulture)},scale=640:-2", "-q:v", "4", template],
                workDir, null, ct);
            if (extract.ExitCode != 0) return Unavailable();

            var files = Directory.EnumerateFiles(sampleDir, "frame-*.jpg").OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0) return Unavailable();

            using var detector = new CascadeClassifier(model);
            if (detector.Empty()) return Unavailable();

            var detectedCenters = new double?[files.Count];
            double? previousCenter = null;
            double sourceWidth = 0;
            double sourceHeight = 0;

            for (var index = 0; index < files.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                using var image = Cv2.ImRead(files[index], ImreadModes.Grayscale);
                if (image.Empty()) continue;
                Cv2.EqualizeHist(image, image);
                sourceWidth = image.Width;
                sourceHeight = image.Height;

                var rawFaces = detector.DetectMultiScale(image, 1.08, 6, HaarDetectionTypes.ScaleImage, new OpenCvSharp.Size(42, 42));
                // Abaikan deteksi di area paling bawah frame (sering false positive tangan/meja)
                // dan wajah yang terlalu kecil (< 6.5% lebar frame, lebih cocok full-frame/wide shot).
                var faces = rawFaces
                    .Where(face =>
                    {
                        var centerY = (face.Y + face.Height / 2.0) / image.Height;
                        return centerY <= 0.85 && face.Width >= image.Width * 0.065;
                    })
                    .ToArray();
                if (faces.Length == 0) continue;

                Rect selected;
                if (previousCenter is null)
                {
                    selected = faces.OrderByDescending(face => face.Width * face.Height).First();
                }
                else
                {
                    var best = faces.OrderByDescending(face =>
                    {
                        var center = (face.X + face.Width / 2.0) / image.Width;
                        var area = face.Width * face.Height;
                        return area / (1.0 + Math.Abs(center - previousCenter.Value) * 6.0);
                    }).First();

                    var bestCenter = (best.X + best.Width / 2.0) / image.Width;
                    if (Math.Abs(bestCenter - previousCenter.Value) > 0.35 && best.Width < image.Width * 0.14)
                        continue;

                    selected = best;
                }

                var faceCenter = Math.Clamp((selected.X + selected.Width / 2.0) / image.Width, 0.0, 1.0);
                previousCenter = faceCenter;
                detectedCenters[index] = faceCenter;
            }

            // Buang outlier 1-frame yang melompat jauh dari tetangganya (anti-false-positive tangan/objek).
            RemoveSingleFrameOutliers(detectedCenters);

            var samples = new List<(double Time, double Center)>();
            for (var index = 0; index < detectedCenters.Length; index++)
            {
                if (detectedCenters[index] is { } center)
                    samples.Add((index * SampleInterval, center));
            }

            var fullFrameSegments = BuildNoFaceSegments(detectedCenters);
            if (samples.Count == 0)
                return new SmartCropAnalysis(true, false, null, fullFrameSegments);
            if (sourceHeight <= 0) return Unavailable();

            var scaledWidth = Math.Max(1080.0, sourceWidth / sourceHeight * cropHeight);
            var maxX = Math.Max(0.0, scaledWidth - 1080.0);
            if (maxX <= 1)
                return new SmartCropAnalysis(true, true, null, fullFrameSegments);

            var points = InterpolateMissing(samples, files.Count);
            SmoothCropTrack(points);

            return new SmartCropAnalysis(true, true, BuildCropExpression(points), fullFrameSegments);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return Unavailable();
        }
    }

    private static SmartCropAnalysis Unavailable() => new(false, false, null, []);

    private static void RemoveSingleFrameOutliers(double?[] centers)
    {
        for (var i = 1; i < centers.Length - 1; i++)
        {
            if (centers[i] is not { } curr) continue;
            if (centers[i - 1] is { } prev && centers[i + 1] is { } next)
            {
                var neighborAvg = (prev + next) * 0.5;
                if (Math.Abs(curr - neighborAvg) > 0.25 && Math.Abs(prev - next) < 0.15)
                    centers[i] = null;
            }
        }
    }

    private static void SmoothCropTrack(List<double> points)
    {
        for (var i = 1; i < points.Count; i++)
        {
            var delta = points[i] - points[i - 1];
            var absDelta = Math.Abs(delta);
            if (absDelta < 0.025)
            {
                points[i] = points[i - 1];
                continue;
            }

            // Batasi kecepatan pan agar terasa seperti gimbal, tidak patah-patah.
            var responsiveness = absDelta >= 0.20 ? 0.65 : absDelta >= 0.08 ? 0.45 : 0.25;
            var step = Math.Clamp(delta * responsiveness, -0.15, 0.15);
            points[i] = Math.Clamp(points[i - 1] + step, 0.0, 1.0);
        }
    }

    private static IReadOnlyList<SmartCropSegment> BuildNoFaceSegments(IReadOnlyList<double?> detectedCenters)
    {
        var totalDuration = detectedCenters.Count * SampleInterval;
        if (detectedCenters.Count > 0 && detectedCenters.All(center => center is null))
            return [new SmartCropSegment(0, totalDuration)];

        var segments = new List<SmartCropSegment>();
        for (var index = 0; index < detectedCenters.Count;)
        {
            if (detectedCenters[index] is not null) { index++; continue; }
            var start = index;
            while (index < detectedCenters.Count && detectedCenters[index] is null) index++;
            if (index - start >= MinimumNoFaceSamples)
                segments.Add(new SmartCropSegment(start * SampleInterval, index * SampleInterval));
        }

        // Jembatani jeda singkat (<= 1.5s) di antara segmen full-frame agar tidak bolak-balik crop.
        for (var index = 1; index < segments.Count;)
        {
            if (segments[index].Start - segments[index - 1].End <= 1.5)
            {
                segments[index - 1] = segments[index - 1] with { End = segments[index].End };
                segments.RemoveAt(index);
            }
            else index++;
        }
        return segments;
    }

    private static List<double> InterpolateMissing(IReadOnlyList<(double Time, double Center)> samples, int count)
    {
        var points = new List<double>(count);
        for (var frame = 0; frame < count; frame++)
        {
            var time = frame * SampleInterval;
            var beforeIndex = -1;
            var afterIndex = -1;
            for (var i = 0; i < samples.Count; i++)
            {
                if (samples[i].Time <= time) beforeIndex = i;
                if (samples[i].Time >= time) { afterIndex = i; break; }
            }
            if (beforeIndex < 0) points.Add(afterIndex < 0 ? 0.5 : samples[afterIndex].Center);
            else if (afterIndex < 0 || samples[afterIndex].Time == samples[beforeIndex].Time) points.Add(samples[beforeIndex].Center);
            else
            {
                var before = samples[beforeIndex];
                var after = samples[afterIndex];
                var ratio = (time - before.Time) / (after.Time - before.Time);
                points.Add(before.Center + (after.Center - before.Center) * ratio);
            }
        }
        return points;
    }

    private static string BuildCropExpression(IReadOnlyList<double> centers)
    {
        static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
        static string X(double center) => $"max(0,min(in_w-out_w,({F(center)}*in_w-out_w/2)))";

        if (centers.Count == 1) return X(centers[0]);

        string Segment(int index)
        {
            var t0 = index * SampleInterval;
            var slope = (centers[index + 1] - centers[index]) / SampleInterval;
            var interpolate = $"({F(centers[index])}+({F(slope)})*(t-{F(t0)}))";
            return $"max(0,min(in_w-out_w,({interpolate}*in_w-out_w/2)))";
        }

        string BuildBalanced(int firstSegment, int lastSegment)
        {
            if (firstSegment == lastSegment) return Segment(firstSegment);

            var split = (firstSegment + lastSegment + 1) / 2;
            var splitTime = split * SampleInterval;
            return $"if(lt(t,{F(splitTime)}),{BuildBalanced(firstSegment, split - 1)},{BuildBalanced(split, lastSegment)})";
        }

        var lastSampleTime = (centers.Count - 1) * SampleInterval;
        return $"if(gte(t,{F(lastSampleTime)}),{X(centers[^1])},{BuildBalanced(0, centers.Count - 2)})";
    }
}
