using System.Globalization;

namespace Clipper98;

/// <summary>Menyusun bagian filtergraph ffmpeg untuk framing: latar blur + lapisan full / 4:5 / 9:16 yang dinyalakan per waktu.</summary>
public static class FramingGraph
{
    public static (int Width, int Height) CanvasSize(bool landscape) => landscape ? (1920, 1080) : (1080, 1920);

    private static (int Width, int Height) BoxFor(FramingTier tier, bool landscape) => (tier, landscape) switch
    {
        (FramingTier.Tight, true) => (608, 1080),
        (FramingTier.Tight, false) => (1080, 1920),
        (FramingTier.Mid, true) => (864, 1080),
        _ => (1080, 1350)
    };

    /// <summary>Membaca label [rate30] dan menghasilkan label [base] berukuran kanvas.</summary>
    public static List<string> Build(FramingPlan plan, bool landscape)
    {
        var (width, height) = CanvasSize(landscape);
        var x = string.IsNullOrWhiteSpace(plan.CropExpression) ? "(in_w-out_w)/2" : plan.CropExpression;
        var tiers = new[] { FramingTier.Full, FramingTier.Mid, FramingTier.Tight }.Where(plan.UsesTier).ToList();
        if (tiers.Count == 0) tiers.Add(FramingTier.Full);

        var graph = new List<string>();
        if (tiers is [FramingTier.Tight] && !landscape)
        {
            // Crop 9:16 sepanjang video mengisi seluruh kanvas vertikal; latar blur tidak diperlukan.
            graph.Add($"[rate30]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}:x='{x}':y='(ih-oh)/2'[base]");
            return graph;
        }

        var branches = new List<string> { "bgsrc" };
        branches.AddRange(tiers.Select(tier => "in_" + tier.ToString().ToLowerInvariant()));
        graph.Add("[rate30]split=" + branches.Count + string.Concat(branches.Select(name => $"[{name}]")));
        graph.Add($"[bgsrc]scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},boxblur=40:5,eq=brightness=-0.35,format=yuv420p[blurredbg]");

        foreach (var tier in tiers)
        {
            var name = tier.ToString().ToLowerInvariant();
            if (tier == FramingTier.Full)
            {
                graph.Add($"[in_{name}]scale={width}:{height}:force_original_aspect_ratio=decrease[layer_{name}]");
                continue;
            }
            var (boxWidth, boxHeight) = BoxFor(tier, landscape);
            graph.Add($"[in_{name}]scale={boxWidth}:{boxHeight}:force_original_aspect_ratio=increase,crop={boxWidth}:{boxHeight}:x='{x}':y='(ih-oh)/2'[layer_{name}]");
        }

        var current = "blurredbg";
        for (var i = 0; i < tiers.Count; i++)
        {
            var name = tiers[i].ToString().ToLowerInvariant();
            var next = i == tiers.Count - 1 ? "base" : $"stack{i}";
            var enable = tiers.Count == 1 ? string.Empty : $":enable='{EnableExpression(plan, tiers[i])}'";
            graph.Add($"[{current}][layer_{name}]overlay=(W-w)/2:(H-h)/2{enable}[{next}]");
            current = next;
        }
        return graph;
    }

    private static string EnableExpression(FramingPlan plan, FramingTier tier) =>
        string.Join("+", plan.Segments.Where(segment => segment.Tier == tier && segment.End > segment.Start)
            .Select(segment => $"gte(t,{F(segment.Start)})*lt(t,{F(segment.End)})"));

    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
