using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clipper98;

/// <summary>Reads data-only COMPOSITE_JOB Python manifests without executing the imported file.</summary>
public static class CompositeJobScript
{
    private static readonly Regex Assignment = new(@"\ACOMPOSITE_JOB\s*=\s*", RegexOptions.Compiled);

    public static CompositeJobManifest Load(string path)
    {
        var source = File.ReadAllText(path).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        var assignment = Assignment.Match(source);
        if (!assignment.Success)
            throw new InvalidOperationException("This file does not use the COMPOSITE_JOB format.");

        var literal = source[assignment.Length..].Trim();
        literal = Regex.Replace(literal, @"\s*```(?:python)?\s*\z", string.Empty, RegexOptions.IgnoreCase).TrimEnd();

        try
        {
            using var document = JsonDocument.Parse(ClipperJobScript.NormalizePythonData(literal));
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonException("COMPOSITE_JOB must be an object.");

            var manifest = JsonSerializer.Deserialize<CompositeJobManifest>(document.RootElement.GetRawText())
                ?? throw new JsonException("COMPOSITE_JOB is empty.");

            if (manifest.SchemaVersion != 1)
                throw new InvalidOperationException($"COMPOSITE_JOB schema_version {manifest.SchemaVersion} is not supported.");

            if (manifest.Jobs.Count == 0)
                throw new InvalidOperationException("COMPOSITE_JOB must contain at least one job.");

            foreach (var job in manifest.Jobs)
            {
                if (string.IsNullOrWhiteSpace(job.ClipId))
                    throw new InvalidOperationException("Each job in COMPOSITE_JOB must have a clip_id.");
                if (job.Segments.Count == 0)
                    throw new InvalidOperationException($"Job '{job.ClipId}' in COMPOSITE_JOB must contain at least one segment.");
            }

            return manifest;
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"Clipper could not parse the COMPOSITE_JOB data ({ex.Message}). Use one data-only manifest assignment.", ex);
        }
    }
}
