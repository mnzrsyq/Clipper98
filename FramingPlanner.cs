using System.Globalization;
using System.Text.Json.Serialization;

namespace Clipper98;

/// <summary>Tingkat framing. Makin besar angkanya makin ketat crop-nya; Full = seluruh frame sumber terlihat.</summary>
public enum FramingTier
{
    Full = 0,
    Mid = 1,   // crop 4:5
    Tight = 2  // crop 9:16
}

/// <summary>Batas crop paling ketat yang boleh dipakai Smart Crop (pilihan "Max crop" di UI).</summary>
public enum FramingCap
{
    FullOnly = 0, // 16:9 -> tidak ada crop
    UpTo4x5 = 1,  // 4:5 atau full frame
    UpTo9x16 = 2  // 9:16, 4:5, atau full frame
}

public enum FramingSensitivity
{
    Strict,     // objek lebih dulu: crop ketat hanya untuk talking head yang jelas
    Balanced,
    Aggressive  // lebih sering crop
}

/// <summary>Kotak deteksi ternormalisasi terhadap frame sumber (0..1), titik asal kiri-atas.</summary>
public sealed record FramingBox(double X, double Y, double W, double H, double Score = 1.0)
{
    [JsonIgnore] public double Right => X + W;
    [JsonIgnore] public double CenterX => X + W / 2.0;
    [JsonIgnore] public double Area => W * H;
}

public sealed class FrameDetections
{
    public List<FramingBox> Faces { get; set; } = [];
    public List<FramingBox> Persons { get; set; } = [];
    public List<FramingBox> Vehicles { get; set; } = [];
}

/// <summary>Hasil mentah analisa video (di-cache). Rencana framing dihitung dari sini dan murah dihitung ulang.</summary>
public sealed class FramingScan
{
    public bool IsAvailable { get; set; }
    public bool ObjectsAnalyzed { get; set; }
    public double SourceAspect { get; set; } = 16d / 9d;
    public double SampleInterval { get; set; } = 0.25;
    public List<FrameDetections> Frames { get; set; } = [];
    public List<string> Notes { get; set; } = [];

    public static FramingScan Unavailable() => new() { IsAvailable = false };
}

public sealed record FramingSegment(double Start, double End, FramingTier Tier);

public sealed record FramingPlan(
    bool IsAvailable,
    bool HasDetectedFace,
    string? CropExpression,
    IReadOnlyList<FramingSegment> Segments,
    string Summary)
{
    public const double EndOfClip = 1_000_000;

    public static FramingPlan AlwaysFull(string summary) =>
        new(true, false, null, [new FramingSegment(0, EndOfClip, FramingTier.Full)], summary);

    public bool UsesTier(FramingTier tier) => Segments.Any(segment => segment.Tier == tier);

    public FramingTier TierAt(double seconds)
    {
        foreach (var segment in Segments)
            if (seconds >= segment.Start && seconds < segment.End) return segment.Tier;
        return Segments.Count > 0 ? Segments[^1].Tier : FramingTier.Full;
    }

    /// <summary>Segmen tempat thumbnail 9:16 sebaiknya menampilkan seluruh frame (semua selain crop 9:16 ketat).</summary>
    public IReadOnlyList<SmartCropSegment> FullFrameSegmentsForThumbnail() =>
        Segments.Where(segment => segment.Tier != FramingTier.Tight)
            .Select(segment => new SmartCropSegment(segment.Start, segment.End)).ToList();
}

/// <summary>Segmen full-frame yang dipakai ThumbnailComposer.</summary>
public sealed record SmartCropSegment(double Start, double End);

public static class FramingPlanner
{
    private const double TightRatio = 9d / 16d;
    private const double MidRatio = 4d / 5d;
    private const double MaxExpressionChars = 14_000;
    private const double MaxSegmentChars = 6_000;

    private sealed record Thresholds(double TightFaceHeight, double MidFaceHeight, double CloseUpFaceHeight, double VehicleMinArea);

    public static FramingCap ParseCap(string? contentAreaRatio) => (contentAreaRatio ?? "9:16").Trim() switch
    {
        "4:5" => FramingCap.UpTo4x5,
        "16:9" => FramingCap.FullOnly,
        _ => FramingCap.UpTo9x16
    };

    public static FramingSensitivity ParseSensitivity(string? value) => (value ?? "balanced").Trim().ToLowerInvariant() switch
    {
        "strict" => FramingSensitivity.Strict,
        "aggressive" => FramingSensitivity.Aggressive,
        _ => FramingSensitivity.Balanced
    };

    private static Thresholds ThresholdsFor(FramingSensitivity sensitivity) => sensitivity switch
    {
        // Tinggi wajah dihitung terhadap tinggi frame sumber. Talking head biasanya 15-30%, wide shot 4-7%.
        FramingSensitivity.Strict => new Thresholds(0.20, 0.13, 0.30, 0.04),
        FramingSensitivity.Aggressive => new Thresholds(0.10, 0.065, 0.17, 0.10),
        _ => new Thresholds(0.15, 0.10, 0.24, 0.06)
    };

    public static FramingPlan Plan(FramingScan scan, FramingCap cap, FramingSensitivity sensitivity)
    {
        if (cap == FramingCap.FullOnly)
            return FramingPlan.AlwaysFull("Max crop is 16:9, so the whole frame is kept.");
        if (!scan.IsAvailable || scan.Frames.Count == 0)
            return FramingPlan.AlwaysFull("Face analysis is unavailable, so the whole frame is kept.");

        var interval = scan.SampleInterval > 0 ? scan.SampleInterval : 0.25;
        var aspect = scan.SourceAspect > 0.1 ? scan.SourceAspect : 16d / 9d;
        var tightWindow = TightRatio / aspect;
        var midWindow = MidRatio / aspect;
        var tightAllowed = cap == FramingCap.UpTo9x16 && tightWindow < 0.98;
        var midAllowed = midWindow < 0.98;
        if (!tightAllowed && !midAllowed)
            return FramingPlan.AlwaysFull("The source is already as narrow as the crop, so the whole frame is kept.");

        var thresholds = ThresholdsFor(sensitivity);
        var strictness = scan.ObjectsAnalyzed ? 1.0 : 1.25; // tanpa deteksi objek, lebih hati-hati
        var count = scan.Frames.Count;
        var raw = new FramingTier[count];
        var centers = new double?[count];
        var anyFace = false;
        for (var i = 0; i < count; i++)
        {
            var decision = Decide(scan.Frames[i], tightAllowed, midAllowed, tightWindow, midWindow, thresholds, strictness);
            raw[i] = decision.Tier;
            centers[i] = decision.Center;
            if (scan.Frames[i].Faces.Count > 0) anyFace = true;
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var scale = 1 << attempt; // longgarkan penahan dan toleransi bila ekspresi ffmpeg terlalu panjang
            var tiers = (FramingTier[])raw.Clone();
            EnforceMinimumRuns(tiers, (int)Math.Ceiling(2.0 * scale / interval), (int)Math.Ceiling(1.0 * scale / interval));
            var segments = BuildSegments(tiers, interval);

            string? expression = null;
            if (tiers.Any(tier => tier != FramingTier.Full))
            {
                var track = BuildCenterTrack(tiers, centers);
                var knots = Simplify(track, interval, 0.01 * scale);
                expression = BuildCropExpression(knots);
            }

            var segmentChars = segments.Count * 60;
            if ((expression?.Length ?? 0) <= MaxExpressionChars && segmentChars <= MaxSegmentChars || attempt == 4)
                return new FramingPlan(true, anyFace, expression, segments, Summarize(tiers, interval, scan.ObjectsAnalyzed));
        }

        return FramingPlan.AlwaysFull("Framing plan too complex; the whole frame is kept.");
    }

    private static (FramingTier Tier, double? Center) Decide(
        FrameDetections frame, bool tightAllowed, bool midAllowed, double tightWindow, double midWindow,
        Thresholds th, double strictness)
    {
        if (frame.Faces.Count == 0) return (FramingTier.Full, null);

        var faces = frame.Faces.OrderByDescending(face => face.H).ToList();
        var main = faces[0];
        var group = faces.Where(face => face.H >= Math.Max(0.035, main.H * 0.6)).ToList();
        var left = group.Min(face => face.X);
        var right = group.Max(face => face.Right);

        // Orang lain yang sejajar dan sebanding ukurannya (wajahnya mungkin membelakangi kamera) ikut dihitung.
        var groupCenter = (left + right) / 2.0;
        var expectedPersonHeight = main.H * 6.0;
        foreach (var person in frame.Persons)
        {
            if (person.X <= groupCenter && groupCenter <= person.Right) continue; // orang yang sama dengan wajah utama
            if (group.Any(face => face.CenterX >= person.X && face.CenterX <= person.Right)) continue;
            if (person.H < expectedPersonHeight * 0.5) continue;
            if (Math.Abs(person.CenterX - groupCenter) > 0.35) continue;
            left = Math.Min(left, person.X);
            right = Math.Max(right, person.Right);
        }

        var center = (left + right) / 2.0;
        var hasBigVehicle = frame.Vehicles.Any(vehicle => vehicle.Area >= th.VehicleMinArea);
        if (hasBigVehicle && main.H < th.CloseUpFaceHeight) return (FramingTier.Full, center);

        var needed = (right - left) + 2 * 0.9 * main.W;
        if (tightAllowed && needed <= tightWindow && main.H >= th.TightFaceHeight * strictness)
            return (FramingTier.Tight, center);
        if (midAllowed && needed <= midWindow && main.H >= th.MidFaceHeight * strictness)
            return (FramingTier.Mid, center);
        return (FramingTier.Full, center);
    }

    /// <summary>Gabungkan potongan pendek ke tetangganya supaya tidak bolak-balik. Crop butuh minimal ~2 detik, full frame ~1 detik.</summary>
    internal static void EnforceMinimumRuns(FramingTier[] tiers, int cropMin, int fullMin)
    {
        while (true)
        {
            var runs = Runs(tiers);
            if (runs.Count <= 1) return;

            var pick = -1;
            var worst = 1.0;
            for (var r = 0; r < runs.Count; r++)
            {
                var minimum = runs[r].Tier == FramingTier.Full ? fullMin : cropMin;
                var ratio = runs[r].Length / (double)minimum;
                if (ratio < worst) { worst = ratio; pick = r; }
            }
            if (pick < 0) return;

            var run = runs[pick];
            FramingTier replacement;
            if (pick == 0) replacement = runs[1].Tier;
            else if (pick == runs.Count - 1) replacement = runs[pick - 1].Tier;
            else replacement = (FramingTier)Math.Min((int)runs[pick - 1].Tier, (int)runs[pick + 1].Tier);
            for (var i = run.Start; i < run.Start + run.Length; i++) tiers[i] = replacement;
        }
    }

    private sealed record Run(int Start, int Length, FramingTier Tier);

    private static List<Run> Runs(FramingTier[] tiers)
    {
        var runs = new List<Run>();
        var start = 0;
        for (var i = 1; i <= tiers.Length; i++)
        {
            if (i < tiers.Length && tiers[i] == tiers[start]) continue;
            runs.Add(new Run(start, i - start, tiers[start]));
            start = i;
        }
        return runs;
    }

    private static List<FramingSegment> BuildSegments(FramingTier[] tiers, double interval)
    {
        var runs = Runs(tiers);
        var segments = new List<FramingSegment>(runs.Count);
        for (var r = 0; r < runs.Count; r++)
        {
            var start = r == 0 ? 0 : runs[r].Start * interval;
            var end = r == runs.Count - 1 ? FramingPlan.EndOfClip : (runs[r].Start + runs[r].Length) * interval;
            segments.Add(new FramingSegment(start, end, runs[r].Tier));
        }
        return segments;
    }

    private static string Summarize(FramingTier[] tiers, double interval, bool objectsAnalyzed)
    {
        var runs = Runs(tiers);
        double Share(FramingTier tier) => tiers.Length == 0 ? 0 : tiers.Count(item => item == tier) * 100.0 / tiers.Length;
        var parts = new List<string>();
        if (Share(FramingTier.Tight) > 0) parts.Add($"9:16 crop {Share(FramingTier.Tight):0}%");
        if (Share(FramingTier.Mid) > 0) parts.Add($"4:5 crop {Share(FramingTier.Mid):0}%");
        if (Share(FramingTier.Full) > 0) parts.Add($"full frame {Share(FramingTier.Full):0}%");
        var source = objectsAnalyzed ? "faces + objects" : "faces only";
        return $"Smart Crop ({source}): {string.Join(", ", parts)}; {Math.Max(0, runs.Count - 1)} switches.";
    }

    /// <summary>Posisi tengah crop per sampel. Di dalam satu rentang crop dihaluskan; saat crop baru mulai posisinya langsung tepat.</summary>
    private static double[] BuildCenterTrack(FramingTier[] tiers, double?[] centers)
    {
        var count = tiers.Length;
        var filled = new double[count];
        var known = Enumerable.Range(0, count).Where(i => centers[i].HasValue).ToList();
        if (known.Count == 0)
        {
            Array.Fill(filled, 0.5);
            return filled;
        }

        for (var i = 0; i < count; i++)
        {
            if (centers[i] is { } value) { filled[i] = value; continue; }
            var before = known.LastOrDefault(index => index < i, -1);
            var after = known.FirstOrDefault(index => index > i, -1);
            if (before < 0) filled[i] = centers[after]!.Value;
            else if (after < 0) filled[i] = centers[before]!.Value;
            else
            {
                var ratio = (i - before) / (double)(after - before);
                filled[i] = centers[before]!.Value + (centers[after]!.Value - centers[before]!.Value) * ratio;
            }
        }

        var smoothed = (double[])filled.Clone();
        for (var i = 1; i < count; i++)
        {
            if (tiers[i] == FramingTier.Full || tiers[i - 1] == FramingTier.Full) continue; // awal crop: tanpa penghalusan
            var delta = filled[i] - smoothed[i - 1];
            var absDelta = Math.Abs(delta);
            if (absDelta < 0.025) { smoothed[i] = smoothed[i - 1]; continue; }
            var responsiveness = absDelta >= 0.20 ? 0.65 : absDelta >= 0.08 ? 0.45 : 0.25;
            var step = Math.Clamp(delta * responsiveness, -0.15, 0.15);
            smoothed[i] = Math.Clamp(smoothed[i - 1] + step, 0.0, 1.0);
        }
        return smoothed;
    }

    /// <summary>Ramer-Douglas-Peucker supaya ekspresi ffmpeg tetap pendek untuk video panjang.</summary>
    internal static List<(double Time, double Center)> Simplify(double[] track, double interval, double tolerance)
    {
        var points = track.Select((center, index) => (Time: index * interval, Center: center)).ToList();
        if (points.Count <= 2) return points;

        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, points.Count - 1));
        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            var maxDistance = 0.0;
            var index = -1;
            for (var i = start + 1; i < end; i++)
            {
                var ratio = (points[i].Time - points[start].Time) / (points[end].Time - points[start].Time);
                var expected = points[start].Center + (points[end].Center - points[start].Center) * ratio;
                var distance = Math.Abs(points[i].Center - expected);
                if (distance > maxDistance) { maxDistance = distance; index = i; }
            }
            if (index >= 0 && maxDistance > tolerance)
            {
                keep[index] = true;
                stack.Push((start, index));
                stack.Push((index, end));
            }
        }
        return points.Where((_, index) => keep[index]).ToList();
    }

    private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string X(double center) => $"max(0,min(in_w-out_w,({F(center)}*in_w-out_w/2)))";

    internal static string BuildCropExpression(IReadOnlyList<(double Time, double Center)> knots)
    {
        if (knots.Count == 1) return X(knots[0].Center);

        string Segment(int index)
        {
            var (t0, c0) = knots[index];
            var (t1, c1) = knots[index + 1];
            var slope = (c1 - c0) / (t1 - t0);
            return $"max(0,min(in_w-out_w,(({F(c0)}+({F(slope)})*(t-{F(t0)}))*in_w-out_w/2)))";
        }

        string Balanced(int first, int last)
        {
            if (first == last) return Segment(first);
            var split = (first + last + 1) / 2;
            return $"if(lt(t,{F(knots[split].Time)}),{Balanced(first, split - 1)},{Balanced(split, last)})";
        }

        return $"if(gte(t,{F(knots[^1].Time)}),{X(knots[^1].Center)},{Balanced(0, knots.Count - 2)})";
    }
}
