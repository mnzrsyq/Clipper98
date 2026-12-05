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
    private const double SampleFps = 4.0;
    private const double SampleInterval = 1.0 / SampleFps;
    private const int MinimumNoFaceSamples = 8; // 2.0 detik tanpa wajah -> full-frame

    public async Task<SmartCropAnalysis> AnalyzeAsync(
        string videoFile, string workDir, CancellationToken ct, int cropHeight = 1920)
    {
        try
        {
            Cv2.SetNumThreads(Math.Max(1, Environment.ProcessorCount));
            var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
            var yuNetModel = Path.Combine(AppContext.BaseDirectory, "tools", "models", "face_detection_yunet_2023mar.onnx");
            var haarModel = Path.Combine(AppContext.BaseDirectory, "tools", "models", "haarcascade_frontalface_default.xml");
            var useYuNet = File.Exists(yuNetModel);
            if (!useYuNet && !File.Exists(haarModel)) return Unavailable();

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

            FaceDetectorYN? yuNet = null;
            using var haarDetector = !useYuNet ? new CascadeClassifier(haarModel) : null;
            if (haarDetector is not null && haarDetector.Empty()) return Unavailable();

            var detectedCenters = new double?[files.Count];
            double? previousCenter = null;
            double sourceWidth = 0;
            double sourceHeight = 0;

            for (var index = 0; index < files.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                using var colorImage = Cv2.ImRead(files[index], ImreadModes.Color);
                if (colorImage.Empty()) continue;
                sourceWidth = colorImage.Width;
                sourceHeight = colorImage.Height;

                var candidateFaces = new List<(Rect Box, double CenterX, double Score)>();

                if (useYuNet)
                {
                    yuNet ??= FaceDetectorYN.Create(yuNetModel, "", new OpenCvSharp.Size(colorImage.Width, colorImage.Height), 0.65f, 0.3f, 5000);
                    using var facesMat = new Mat();
                    yuNet.Detect(colorImage, facesMat);
                    var faceCount = facesMat.Rows;
                    for (var r = 0; r < faceCount; r++)
                    {
                        var x = facesMat.At<float>(r, 0);
                        var y = facesMat.At<float>(r, 1);
                        var w = facesMat.At<float>(r, 2);
                        var h = facesMat.At<float>(r, 3);
                        var noseX = facesMat.At<float>(r, 8);
                        var conf = facesMat.At<float>(r, 14);
                        var box = new Rect((int)x, (int)y, (int)w, (int)h);
                        var centerY = (y + h / 2.0) / colorImage.Height;
                        if (centerY <= 0.88 && w >= colorImage.Width * 0.045 && conf >= 0.65f)
                        {
                            var cx = (noseX > 0 && noseX < colorImage.Width) ? noseX / colorImage.Width : (x + w / 2.0) / colorImage.Width;
                            candidateFaces.Add((box, Math.Clamp(cx, 0.0, 1.0), conf));
                        }
                    }
                }
                else if (haarDetector is not null)
                {
                    using var gray = new Mat();
                    Cv2.CvtColor(colorImage, gray, ColorConversionCodes.BGR2GRAY);
                    Cv2.EqualizeHist(gray, gray);
                    var rawFaces = haarDetector.DetectMultiScale(gray, 1.08, 6, HaarDetectionTypes.ScaleImage, new OpenCvSharp.Size(42, 42));
                    foreach (var face in rawFaces)
                    {
                        var centerY = (face.Y + face.Height / 2.0) / gray.Height;
                        if (centerY <= 0.85 && face.Width >= gray.Width * 0.065)
                        {
                            var cx = (face.X + face.Width / 2.0) / gray.Width;
                            candidateFaces.Add((face, Math.Clamp(cx, 0.0, 1.0), 1.0));
                        }
                    }
                }

                if (candidateFaces.Count == 0) continue;

                (Rect Box, double CenterX, double Score) selected;
                if (previousCenter is null)
                {
                    selected = candidateFaces.OrderByDescending(f => (f.Box.Width * f.Box.Height) * f.Score).First();
                }
                else
                {
                    var best = candidateFaces.OrderByDescending(f =>
                    {
                        var area = f.Box.Width * f.Box.Height;
                        return (area * f.Score) / (1.0 + Math.Abs(f.CenterX - previousCenter.Value) * 6.0);
                    }).First();

                    if (Math.Abs(best.CenterX - previousCenter.Value) > 0.35 && best.Box.Width < colorImage.Width * 0.14)
                        continue;

                    selected = best;
                }

                // Deadzone + EMA smoothing agar kamera tidak bergetar saat pembicara hanya bergerak sedikit
                var rawCenter = selected.CenterX;
                if (previousCenter is { } prev)
                {
                    if (Math.Abs(rawCenter - prev) < 0.025)
                        rawCenter = prev;
                    else
                        rawCenter = prev + (rawCenter - prev) * 0.45;
                }

                previousCenter = rawCenter;
                detectedCenters[index] = rawCenter;
            }
            yuNet?.Dispose();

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
