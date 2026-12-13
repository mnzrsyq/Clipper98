using System.Globalization;
using OpenCvSharp;

namespace Clipper98;

/// <summary>
/// Memindai video pada 4 fps: wajah (YuNet, cadangan Haar) dan, bila modelnya ada, orang + kendaraan (RF-DETR).
/// Hasilnya mentah (<see cref="FramingScan"/>) dan di-cache; keputusan crop dibuat oleh <see cref="FramingPlanner"/>.
/// </summary>
public sealed class SmartCropAnalyzer
{
    public const string YuNetModelFileName = "face_detection_yunet_2023mar.onnx";
    private const double SampleFps = 4.0;
    private const double SampleInterval = 1.0 / SampleFps;
    private const int ObjectStride = 2; // deteksi objek tiap 2 sampel (2 fps), hasilnya dipakai ulang di sampel berikutnya

    public async Task<FramingScan> ScanAsync(
        string videoFile, string workDir, CancellationToken ct, IProgress<JobProgress>? progress = null)
    {
        var notes = new List<string>();
        try
        {
            Cv2.SetNumThreads(Math.Max(1, Environment.ProcessorCount));
            var ffmpeg = ProcessRunner.RequireTool("ffmpeg");
            var models = Path.Combine(AppContext.BaseDirectory, "tools", "models");
            var yuNetModel = Path.Combine(models, YuNetModelFileName);
            var haarModel = Path.Combine(models, "haarcascade_frontalface_default.xml");
            var useYuNet = File.Exists(yuNetModel);
            if (!useYuNet && !File.Exists(haarModel)) return FramingScan.Unavailable();

            var sampleDir = Path.Combine(workDir, "face-samples");
            Directory.CreateDirectory(sampleDir);
            var template = Path.Combine(sampleDir, "frame-%04d.jpg");
            var extract = await ProcessRunner.RunAsync(
                ffmpeg,
                ["-hide_banner", "-loglevel", "error", "-threads", Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture), "-y", "-i", videoFile, "-vf", $"fps={SampleFps.ToString("0.#", CultureInfo.InvariantCulture)},scale=768:-2", "-q:v", "3", template],
                workDir, null, ct);
            if (extract.ExitCode != 0) return FramingScan.Unavailable();

            var files = Directory.EnumerateFiles(sampleDir, "frame-*.jpg").OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0) return FramingScan.Unavailable();

            using var haarDetector = !useYuNet ? new CascadeClassifier(haarModel) : null;
            if (haarDetector is not null && haarDetector.Empty()) return FramingScan.Unavailable();

            // Detektor objek dijalankan satu per satu lintas proses supaya VRAM tidak penuh saat render paralel.
            IDisposable? gpuLock = null;
            ObjectDetector? objects = null;
            if (ObjectDetector.IsModelAvailable)
            {
                progress?.Report(JobProgress.Stage("Loading the object detector..."));
                gpuLock = await ObjectDetector.AcquireGpuLockAsync(ct);
                objects = ObjectDetector.TryCreate(out var note);
                if (note is not null) notes.Add(note);
                if (objects is null) { gpuLock.Dispose(); gpuLock = null; }
            }
            else notes.Add("Object model not downloaded (Setup > Download missing components); using faces only.");

            FaceDetectorYN? yuNet = null;
            try
            {
                if (objects is not null) CalibrateObjects(objects, files);

                var frames = new List<FrameDetections>(files.Count);
                var lastObjects = ObjectDetections.Empty;
                double aspect = 16d / 9d;
                var reportEvery = Math.Max(1, files.Count / 4);

                for (var index = 0; index < files.Count; index++)
                {
                    ct.ThrowIfCancellationRequested();
                    var frame = new FrameDetections();
                    frames.Add(frame);
                    using var image = Cv2.ImRead(files[index], ImreadModes.Color);
                    if (image.Empty()) continue;
                    aspect = image.Width / (double)image.Height;

                    if (useYuNet)
                    {
                        yuNet ??= FaceDetectorYN.Create(yuNetModel, "", new OpenCvSharp.Size(image.Width, image.Height), 0.65f, 0.3f, 5000);
                        using var facesMat = new Mat();
                        yuNet.Detect(image, facesMat);
                        for (var r = 0; r < facesMat.Rows; r++)
                        {
                            var x = facesMat.At<float>(r, 0);
                            var y = facesMat.At<float>(r, 1);
                            var w = facesMat.At<float>(r, 2);
                            var h = facesMat.At<float>(r, 3);
                            var conf = facesMat.At<float>(r, 14);
                            var centerY = (y + h / 2.0) / image.Height;
                            if (centerY <= 0.88 && w >= image.Width * 0.045 && conf >= 0.65f)
                                frame.Faces.Add(Normalize(x, y, w, h, image.Width, image.Height, conf));
                        }
                    }
                    else if (haarDetector is not null)
                    {
                        using var gray = new Mat();
                        Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
                        Cv2.EqualizeHist(gray, gray);
                        var rawFaces = haarDetector.DetectMultiScale(gray, 1.08, 6, HaarDetectionTypes.ScaleImage, new OpenCvSharp.Size(42, 42));
                        foreach (var face in rawFaces)
                        {
                            var centerY = (face.Y + face.Height / 2.0) / gray.Height;
                            if (centerY <= 0.85 && face.Width >= gray.Width * 0.065)
                                frame.Faces.Add(Normalize(face.X, face.Y, face.Width, face.Height, gray.Width, gray.Height, 1.0));
                        }
                    }

                    if (objects is not null)
                    {
                        if (index % ObjectStride == 0) lastObjects = objects.Detect(image);
                        frame.Persons = lastObjects.Persons.ToList();
                        frame.Vehicles = lastObjects.Vehicles.ToList();
                    }

                    if (progress is not null && index > 0 && index % reportEvery == 0)
                        progress.Report(JobProgress.Stage($"Analyzing framing... {index * 100 / files.Count}%"));
                }

                return new FramingScan
                {
                    IsAvailable = true,
                    ObjectsAnalyzed = objects is not null,
                    SourceAspect = aspect,
                    SampleInterval = SampleInterval,
                    Frames = frames,
                    Notes = notes
                };
            }
            finally
            {
                yuNet?.Dispose();
                objects?.Dispose();
                gpuLock?.Dispose();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var failed = FramingScan.Unavailable();
            failed.Notes = [.. notes, "Framing analysis failed: " + ex.Message];
            return failed;
        }
    }

    private static FramingBox Normalize(double x, double y, double w, double h, double width, double height, double score) =>
        new(Math.Clamp(x / width, 0, 1), Math.Clamp(y / height, 0, 1), Math.Clamp(w / width, 0, 1), Math.Clamp(h / height, 0, 1), score);

    private static void CalibrateObjects(ObjectDetector objects, IReadOnlyList<string> files)
    {
        var picks = new List<Mat>();
        try
        {
            var count = Math.Min(5, files.Count);
            for (var i = 0; i < count; i++)
            {
                var image = Cv2.ImRead(files[(int)((i + 0.5) * files.Count / count)], ImreadModes.Color);
                if (image.Empty()) { image.Dispose(); continue; }
                picks.Add(image);
            }
            if (picks.Count > 0) objects.Calibrate(picks);
        }
        finally
        {
            foreach (var pick in picks) pick.Dispose();
        }
    }
}
