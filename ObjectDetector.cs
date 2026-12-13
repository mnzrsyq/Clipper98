using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace Clipper98;

public sealed record ObjectDetections(IReadOnlyList<FramingBox> Persons, IReadOnlyList<FramingBox> Vehicles)
{
    public static readonly ObjectDetections Empty = new([], []);
}

/// <summary>
/// Deteksi orang dan kendaraan dengan RF-DETR Large (ONNX, Apache 2.0) lewat ONNX Runtime + DirectML.
/// Model diunduh dari Setup (bukan ikut installer). Tanpa GPU DirectML detektor tidak dipakai dan Smart Crop
/// jatuh ke analisa wajah saja dengan aturan lebih hati-hati.
/// </summary>
public sealed class ObjectDetector : IDisposable
{
    public const string ModelFileName = "rfdetr_large.onnx";
    public const string ModelUrl = "https://huggingface.co/onnx-community/rfdetr_large-ONNX/resolve/main/onnx/model.onnx";
    private const long MinimumModelBytes = 100_000_000;

    private const double PersonThreshold = 0.50;
    private const double VehicleThreshold = 0.45;
    private static readonly float[] Mean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] Std = [0.229f, 0.224f, 0.225f];

    // id kategori COCO: 1 person, 3 car, 4 motorcycle, 6 bus, 8 truck
    private static readonly int[] Coco80Ids =
    [
        1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 27, 28, 31, 32, 33, 34,
        35, 36, 37, 38, 39, 40, 41, 42, 43, 44, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63,
        64, 65, 67, 70, 72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 84, 85, 86, 87, 88, 89, 90
    ];

    private readonly InferenceSession _session;
    private readonly SessionOptions _options;
    private readonly string _inputName;
    private readonly int _size;
    private bool _imageNetNormalization = true;

    public static string ModelPath => Path.Combine(AppContext.BaseDirectory, "tools", "models", ModelFileName);

    public static bool IsModelAvailable
    {
        get
        {
            try { return File.Exists(ModelPath) && new FileInfo(ModelPath).Length >= MinimumModelBytes; }
            catch (IOException) { return false; }
        }
    }

    private ObjectDetector(InferenceSession session, SessionOptions options)
    {
        _session = session;
        _options = options;
        var input = session.InputMetadata.First();
        _inputName = input.Key;
        var dimensions = input.Value.Dimensions;
        _size = dimensions.Length == 4 && dimensions[2] > 0 ? dimensions[2] : 560;
    }

    /// <summary>Kunci lintas proses supaya beberapa render paralel tidak memuat model ke GPU bersamaan.</summary>
    public static async Task<IDisposable> AcquireGpuLockAsync(CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Clipper98");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "object-detector.lock");
        var deadline = DateTime.UtcNow.AddMinutes(30);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                    FileOptions.DeleteOnClose);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(500, ct);
            }
        }
    }

    /// <summary>Membuat detektor di GPU (DirectML). Mengembalikan null bila model/GPU tidak tersedia, alasannya ada di <paramref name="note"/>.</summary>
    public static ObjectDetector? TryCreate(out string? note)
    {
        note = null;
        if (!IsModelAvailable)
        {
            note = "Object model not downloaded (Setup > Download missing components); using faces only.";
            return null;
        }

        SessionOptions? options = null;
        try
        {
            options = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                EnableMemoryPattern = false,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL
            };
            options.AppendExecutionProvider_DML(0);
            var session = new InferenceSession(ModelPath, options);
            return new ObjectDetector(session, options);
        }
        catch (Exception ex)
        {
            options?.Dispose();
            note = "Object detection needs a DirectML GPU and could not start (" + ex.Message + "); using faces only.";
            return null;
        }
    }

    /// <summary>
    /// Berbagai ekspor RF-DETR berbeda soal normalisasi di dalam graph. Coba kedua cara pada beberapa frame
    /// dan pakai yang memberi keyakinan deteksi lebih tinggi. Bila tidak ada objek, tetap pakai ImageNet.
    /// </summary>
    public void Calibrate(IReadOnlyList<Mat> frames)
    {
        double imageNet = 0, unit = 0;
        foreach (var frame in frames)
        {
            _imageNetNormalization = true;
            imageNet += TopConfidence(frame);
            _imageNetNormalization = false;
            unit += TopConfidence(frame);
        }
        _imageNetNormalization = !(unit > imageNet * 1.15 && unit > 0.5);
    }

    private double TopConfidence(Mat frame)
    {
        var (persons, vehicles) = DetectInternal(frame, 0.05, 0.05);
        return Math.Max(persons.Count > 0 ? persons.Max(box => box.Score) : 0, vehicles.Count > 0 ? vehicles.Max(box => box.Score) : 0);
    }

    public ObjectDetections Detect(Mat bgrFrame)
    {
        var (persons, vehicles) = DetectInternal(bgrFrame, PersonThreshold, VehicleThreshold);
        return persons.Count == 0 && vehicles.Count == 0 ? ObjectDetections.Empty : new ObjectDetections(persons, vehicles);
    }

    private (List<FramingBox> Persons, List<FramingBox> Vehicles) DetectInternal(Mat bgrFrame, double personThreshold, double vehicleThreshold)
    {
        var persons = new List<FramingBox>();
        var vehicles = new List<FramingBox>();
        var size = _size;
        var plane = size * size;

        using var resized = new Mat();
        Cv2.Resize(bgrFrame, resized, new OpenCvSharp.Size(size, size), 0, 0, InterpolationFlags.Linear);
        var bytes = new byte[plane * 3];
        Marshal.Copy(resized.Data, bytes, 0, bytes.Length);

        var data = new float[3 * plane];
        for (var p = 0; p < plane; p++)
        {
            var blue = bytes[3 * p] / 255f;
            var green = bytes[3 * p + 1] / 255f;
            var red = bytes[3 * p + 2] / 255f;
            if (_imageNetNormalization)
            {
                data[p] = (red - Mean[0]) / Std[0];
                data[plane + p] = (green - Mean[1]) / Std[1];
                data[2 * plane + p] = (blue - Mean[2]) / Std[2];
            }
            else
            {
                data[p] = red;
                data[plane + p] = green;
                data[2 * plane + p] = blue;
            }
        }

        var tensor = new DenseTensor<float>(data, new[] { 1, 3, size, size });
        using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) });

        float[]? boxes = null;
        float[]? logits = null;
        var classCount = 0;
        var queryCount = 0;
        foreach (var result in results)
        {
            var output = result.AsTensor<float>();
            var dimensions = output.Dimensions.ToArray();
            if (dimensions.Length != 3) continue;
            if (dimensions[2] == 4 && boxes is null)
            {
                boxes = output.ToArray();
                queryCount = dimensions[1];
            }
            else
            {
                logits = output.ToArray();
                classCount = dimensions[2];
            }
        }
        if (boxes is null || logits is null || classCount < 80 || queryCount <= 0) return (persons, vehicles);

        var first = classCount >= 91 ? 1 : 0;
        for (var q = 0; q < queryCount; q++)
        {
            var best = float.NegativeInfinity;
            var bestIndex = -1;
            for (var c = first; c < classCount; c++)
            {
                var logit = logits[q * classCount + c];
                if (logit > best) { best = logit; bestIndex = c; }
            }
            if (bestIndex < 0) continue;

            var score = 1.0 / (1.0 + Math.Exp(-best));
            var categoryId = classCount >= 91 ? bestIndex
                : classCount == 90 ? bestIndex + 1
                : classCount == 80 ? Coco80Ids[bestIndex]
                : -1;
            var isPerson = categoryId == 1;
            var isVehicle = categoryId is 3 or 4 or 6 or 8;
            if (!isPerson && !isVehicle) continue;
            if (score < (isPerson ? personThreshold : vehicleThreshold)) continue;

            double cx = boxes[q * 4], cy = boxes[q * 4 + 1], w = boxes[q * 4 + 2], h = boxes[q * 4 + 3];
            var x = Math.Clamp(cx - w / 2, 0, 1);
            var y = Math.Clamp(cy - h / 2, 0, 1);
            var right = Math.Clamp(cx + w / 2, 0, 1);
            var bottom = Math.Clamp(cy + h / 2, 0, 1);
            if (right - x <= 0.01 || bottom - y <= 0.01) continue;
            var box = new FramingBox(x, y, right - x, bottom - y, score);
            (isPerson ? persons : vehicles).Add(box);
        }
        return (persons, vehicles);
    }

    public void Dispose()
    {
        _session.Dispose();
        _options.Dispose();
    }
}
