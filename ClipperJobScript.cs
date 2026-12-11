using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clipper98;

/// <summary>Reads and updates the data-only Python manifest without executing the imported file.</summary>
public static class ClipperJobScript
{
    private static readonly Regex Assignment = new(@"\ACLIPPER_JOB\s*=\s*", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static (ClipperJobManifest Manifest, List<ClipCandidate> Clips, string? Warning) Load(string path)
    {
        var source = File.ReadAllText(path).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        var assignment = Assignment.Match(source);
        if (!assignment.Success)
            throw new InvalidOperationException("This file does not use the CLIPPER_JOB format. Use the current Clipper skill to create a manifest for Clipper98.");

        var literal = ExtractManifestObject(source[assignment.Length..]);
        try
        {
            using var document = JsonDocument.Parse(NormalizePythonData(literal));
            var manifest = ParseManifest(document.RootElement);
            var clips = ValidateAndMap(manifest);
            var warning = !manifest.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase)
                && manifest.ClipsData.Count < manifest.RequestedCandidateCount
                ? $"Gemini mengirim {manifest.ClipsData.Count} dari {manifest.RequestedCandidateCount} kandidat yang diminta. Impor kandidat yang tersedia saja?"
                : null;
            return (manifest, clips, warning);
        }
        catch (JsonException ex)
        {
            if (TryRecoverCompleteShortClips(literal, out var recoveredManifest, out var recoveredClips))
            {
                var warning = $"Gemini memotong file sebelum selesai. {recoveredClips.Count} kandidat lengkap berhasil dipulihkan; kandidat yang terpotong dilewati. Impor hanya kandidat lengkap ini?";
                return (recoveredManifest, recoveredClips, warning);
            }

            if (ex.Message.Contains("closing quote", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("end of data", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("incomplete", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("File Gemini terpotong sebelum manifest selesai. Minta Gemini membuat ulang manifest yang lebih singkat; Clipper tidak bisa menebak teks yang hilang.", ex);
            throw new InvalidOperationException($"Clipper could not parse the CLIPPER_JOB data ({ex.Message}). Use one data-only manifest assignment; Clipper never executes imported files.", ex);
        }
    }

    private static string ExtractManifestObject(string source)
    {
        var start = 0;
        while (start < source.Length && char.IsWhiteSpace(source[start])) start++;
        if (start >= source.Length || source[start] != '{')
            throw new InvalidOperationException("CLIPPER_JOB must contain one object literal after the assignment.");

        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = start; i < source.Length; i++)
        {
            var ch = source[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
                continue;
            }

            if (ch == '"') { inString = true; continue; }
            if (ch == '{') depth++;
            else if (ch == '}' && --depth == 0) return source[start..(i + 1)];
        }
        return source[start..].TrimEnd();
    }

    public static void Save(string path, ClipperJobManifest manifest, IReadOnlyCollection<ClipCandidate> clips)
    {
        if (manifest.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase))
        {
            var first = clips.FirstOrDefault();
            manifest.KeepSegments = first?.KeptSegments ?? [];
            manifest.ClipsData = [];
            manifest.YouTubeTitle = first?.YouTubeTitle ?? string.Empty;
            manifest.YouTubeDescription = first?.YouTubeDescription ?? string.Empty;
            manifest.HeroFrameSeconds = first?.HeroFrameSeconds;
            manifest.SecondaryFrameSeconds = first?.SecondaryFrameSeconds;
            manifest.ThumbnailHook = first?.ThumbnailHook ?? string.Empty;
            manifest.ThumbnailFont = first?.ThumbnailFontName ?? "Anton";
            manifest.EnableColdOpenVo = first?.EnableColdOpenVo ?? true;
            manifest.OpeningMotionDurationSeconds = first?.OpeningMotionDurationSeconds ?? 3.0;
            manifest.OpeningTransitionPreset = first?.OpeningTransitionPreset ?? "smoothleft";
        }
        else
        {
            manifest.ClipsData = clips.Select(clip => new ClipperJobClip
            {
                Id = clip.Name,
                SourceId = clip.SourceId,
                StartSeconds = clip.Start,
                EndSeconds = clip.End,
                KeepSegments = clip.KeptSegments,
                HeroFrameSeconds = clip.HeroFrameSeconds,
                SecondaryFrameSeconds = clip.SecondaryFrameSeconds,
                ThumbnailHook = clip.ThumbnailHook,
                ThumbnailFont = clip.ThumbnailFontName,
                EnableOpeningMotion = clip.EnableOpeningMotion,
                EnableColdOpenVo = clip.EnableColdOpenVo,
                OpeningMotionDurationSeconds = clip.OpeningMotionDurationSeconds,
                OpeningTransitionPreset = clip.OpeningTransitionPreset,
                PreserveFullFrame = clip.PreserveFullFrame,
                FlowPrompt = clip.FlowPrompt,
                FlowUseHeroFrame = clip.FlowUseHeroFrame,
                Selected = clip.IsSelected,
                Hook = clip.Hook,
                Reason = clip.Reason,
                Caption = clip.Caption,
                Hashtags = clip.Hashtags.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                YouTubeTitle = clip.YouTubeTitle,
                YouTubeDescription = clip.YouTubeDescription,
                Day = clip.PublishDay,
                Slot = clip.PublishSlot,
                TargetMarket = clip.TargetMarket,
                Composite = clip.Composite
            }).ToList();
        }

        var json = JsonSerializer.Serialize(manifest, JsonOptions);
        var python = ConvertJsonLiterals(json);
        var tempPath = path + ".tmp";
        File.WriteAllText(tempPath, "CLIPPER_JOB = " + python + Environment.NewLine, new System.Text.UTF8Encoding(false));
        File.Move(tempPath, path, true);
    }

    /// <summary>Merges an incoming batch manifest into the active manifest/clips (up to 50 clips) with auto-namespacing.</summary>
    public static void Merge(
        ClipperJobManifest targetManifest,
        List<ClipCandidate> targetClips,
        ClipperJobManifest incomingManifest,
        List<ClipCandidate> incomingClips,
        int batchIndex)
    {
        const int maxBatchClips = 50;
        var sourceIdMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var src in incomingManifest.Sources)
        {
            var existing = targetManifest.Sources.FirstOrDefault(s =>
                string.Equals(s.Url?.Trim(), src.Url?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                sourceIdMap[src.SourceId] = existing.SourceId;
            }
            else
            {
                var newId = targetManifest.Sources.Any(s => string.Equals(s.SourceId, src.SourceId, StringComparison.OrdinalIgnoreCase))
                    ? $"b{batchIndex}_{src.SourceId}"
                    : src.SourceId;
                sourceIdMap[src.SourceId] = newId;
                targetManifest.Sources.Add(new ClipperJobSource
                {
                    SourceId = newId,
                    Platform = src.Platform,
                    Url = src.Url
                });
            }
        }

        string MapSourceId(string? sid) =>
            !string.IsNullOrWhiteSpace(sid) && sourceIdMap.TryGetValue(sid, out var mapped) ? mapped : (sid ?? string.Empty);

        foreach (var clip in incomingClips)
        {
            if (targetClips.Count >= maxBatchClips) break;

            clip.SourceId = MapSourceId(clip.SourceId);
            if (clip.Composite?.Segments is { Count: > 0 } segs)
            {
                foreach (var seg in segs)
                {
                    seg.Anchor.SourceId = MapSourceId(seg.Anchor.SourceId);
                    if (seg.Overlay is not null)
                        seg.Overlay.SourceId = MapSourceId(seg.Overlay.SourceId);
                }
            }

            if (targetClips.Any(c => string.Equals(c.Name, clip.Name, StringComparison.OrdinalIgnoreCase)))
                clip.Name = $"{clip.Name}_b{batchIndex}";

            targetClips.Add(clip);
        }

        targetManifest.CompositeDefaults ??= incomingManifest.CompositeDefaults;
    }

    private static ClipperJobManifest ParseManifest(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("CLIPPER_JOB must be an object.");
        var manifest = JsonSerializer.Deserialize<ClipperJobManifest>(root.GetRawText())
            ?? throw new JsonException("The manifest is empty.");
        if (manifest.SchemaVersion != 1) throw new InvalidOperationException($"Manifest version {manifest.SchemaVersion} is not supported.");
        if (manifest.RequestedSlotCount is < 1 or > 100)
            throw new InvalidOperationException("requested_slot_count must be between 1 and 100 when provided.");
        if (!string.IsNullOrWhiteSpace(manifest.TargetMarket)
            && !IsSupportedMarket(manifest.TargetMarket))
            throw new InvalidOperationException("target_market must be US or ID when provided.");
        foreach (var source in manifest.Sources)
            if (!string.IsNullOrWhiteSpace(source.TargetMarket) && !IsSupportedMarket(source.TargetMarket))
                throw new InvalidOperationException("source.target_market must be US or ID when provided.");
        if (manifest.Mode is null || manifest.KeepSegments is null || manifest.ClipsData is null || manifest.Sources is null)
            throw new InvalidOperationException("The manifest mode or segment list is invalid.");
        if (manifest.Sources.Count > 0)
        {
            foreach (var src in manifest.Sources)
            {
                if (!string.Equals(src.Platform, "youtube", StringComparison.OrdinalIgnoreCase) || !IsYouTubeUrl(src.Url))
                    throw new InvalidOperationException($"The YouTube URL in source '{src.SourceId}' is invalid.");
            }
            if (string.IsNullOrWhiteSpace(manifest.Source.Url) || !IsYouTubeUrl(manifest.Source.Url))
                manifest.Source = manifest.Sources[0];
        }
        else
        {
            if (!string.Equals(manifest.Source.Platform, "youtube", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The manifest source must be a YouTube video.");
            if (!IsYouTubeUrl(manifest.Source.Url))
                throw new InvalidOperationException("The YouTube URL in the manifest is invalid.");
        }
        var sourcesById = manifest.Sources
            .Where(source => !string.IsNullOrWhiteSpace(source.SourceId))
            .ToDictionary(source => source.SourceId, StringComparer.OrdinalIgnoreCase);
        if (manifest.Constraints.MaxHeight is < 1 or > 1080)
            throw new InvalidOperationException("Manifest resolution cannot exceed 1080p.");
        if (string.Equals(manifest.Mode, "condense", StringComparison.OrdinalIgnoreCase))
        {
            if (manifest.KeepSegments.Count is < 1 or > 100)
                throw new InvalidOperationException("A condensed video must contain 1 to 100 retained segments.");
            if (manifest.TargetDurationSeconds < 0)
                throw new InvalidOperationException("The output duration target is invalid.");
        }
        else
        {
            if (!manifest.Mode.Equals("short_clips", StringComparison.OrdinalIgnoreCase) &&
                !manifest.Mode.Equals("multi_source_daily", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The manifest mode must be short_clips, multi_source_daily, or condense.");
            if (manifest.RequestedCandidateCount is < 1 or > 100)
                throw new InvalidOperationException("The manifest must request between 1 and 100 candidates.");
            if (manifest.ClipsData.Count is < 1 or > 100)
                throw new InvalidOperationException("The manifest must contain 1 to 100 candidates.");
            foreach (var item in manifest.ClipsData)
            {
                var hasDay = !string.IsNullOrWhiteSpace(item.Day);
                var hasSlot = item.Slot > 0;
                if (hasDay != hasSlot)
                    throw new InvalidOperationException($"Candidate {item.Id} must include both day and slot, or leave both out for the standard clip-only workflow.");
                if (hasDay && !TryNormalizePublishDay(item.Day, out _))
                    throw new InvalidOperationException($"Candidate {item.Id} has an invalid day. Use Senin, Selasa, Rabu, Kamis, Jumat, Sabtu, or Minggu.");
                if (hasSlot && (item.Slot > 100 || (manifest.RequestedSlotCount.HasValue && item.Slot > manifest.RequestedSlotCount.Value)))
                    throw new InvalidOperationException($"Candidate {item.Id} uses a slot outside requested_slot_count.");
                if (item.Composite?.Segments is { Count: > 0 } compositeSegments)
                {
                    foreach (var segment in compositeSegments)
                    {
                        ValidateCompositeSource(segment.Anchor.SourceId, item.Id, sourcesById, manifest.Sources.Count > 0);
                        if (segment.Overlay is not null)
                            ValidateCompositeSource(segment.Overlay.SourceId, item.Id, sourcesById, manifest.Sources.Count > 0);
                    }
                }
            }
        }
        return manifest;
    }

    private static void ValidateCompositeSource(
        string sourceId, string clipId, IReadOnlyDictionary<string, ClipperJobSource> sourcesById, bool hasSources)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            throw new InvalidOperationException($"Composite segment in candidate {clipId} must include source_id.");
        if (hasSources && !sourcesById.ContainsKey(sourceId))
            throw new InvalidOperationException($"Composite segment in candidate {clipId} references unknown source_id '{sourceId}'.");
    }

    private static List<ClipCandidate> ValidateAndMap(ClipperJobManifest manifest)
    {
        if (string.Equals(manifest.Mode, "condense", StringComparison.OrdinalIgnoreCase))
        {
            var orderedSegments = manifest.KeepSegments.OrderBy(segment => segment.StartSeconds).ToList();
            var previousEnd = 0d;
            foreach (var segment in orderedSegments)
            {
                if (!double.IsFinite(segment.StartSeconds) || !double.IsFinite(segment.EndSeconds)
                    || segment.StartSeconds < 0 || segment.EndSeconds <= segment.StartSeconds
                    || segment.StartSeconds < previousEnd
                    || string.IsNullOrWhiteSpace(segment.Reason)
                    || (segment.Narration?.Length ?? 0) > 1600
                    || !double.IsFinite(segment.NarrationOffsetSeconds)
                    || segment.NarrationOffsetSeconds < 0
                    || segment.NarrationOffsetSeconds > segment.EndSeconds - segment.StartSeconds
                    || (manifest.Source.DurationSeconds is > 0 and var sourceDuration && segment.EndSeconds > sourceDuration))
                    throw new InvalidOperationException("Condensed video segments need a reason, must be ordered and non-overlapping, and must fall within the source video duration.");
                previousEnd = segment.EndSeconds;
            }

            var keptDuration = orderedSegments.Sum(segment => segment.DurationSeconds);
            if (manifest.YouTubeTitle?.Length > 100)
                throw new InvalidOperationException("YouTube titles in the manifest cannot exceed 100 characters.");
            if (manifest.YouTubeDescription?.Length > 5000)
                throw new InvalidOperationException("YouTube descriptions in the manifest cannot exceed 5,000 characters.");
            var lead = orderedSegments[0].StartSeconds;
            var tail = orderedSegments[^1].EndSeconds;
            return
            [
                new ClipCandidate
                {
                    Name = "video_ringkas",
                    Start = lead,
                    End = tail,
                    HeroFrameSeconds = manifest.HeroFrameSeconds ?? lead,
                    SecondaryFrameSeconds = manifest.SecondaryFrameSeconds,
                    ThumbnailHook = !string.IsNullOrWhiteSpace(manifest.ThumbnailHook)
                        ? manifest.ThumbnailHook
                        : (string.IsNullOrWhiteSpace(manifest.CondensedSummary) ? "RINGKASAN VIDEO" : manifest.CondensedSummary),
                    ThumbnailFontName = !string.IsNullOrWhiteSpace(manifest.ThumbnailFont) ? manifest.ThumbnailFont : "Anton",
                    EnableOpeningMotion = manifest.EnableOpeningMotion ?? true,
                    EnableColdOpenVo = manifest.EnableColdOpenVo ?? true,
                    OpeningMotionDurationSeconds = manifest.OpeningMotionDurationSeconds ?? 3.0,
                    OpeningTransitionPreset = !string.IsNullOrWhiteSpace(manifest.OpeningTransitionPreset) ? manifest.OpeningTransitionPreset : "smoothleft",
                    PreserveFullFrame = false,
                    Hook = string.IsNullOrWhiteSpace(manifest.CondensedSummary) ? "Condensed video" : manifest.CondensedSummary,
                    Reason = $"{orderedSegments.Count} segments retained · output about {TimeSpan.FromSeconds(keptDuration):hh\\:mm\\:ss}",
                    KeptSegments = orderedSegments,
                    YouTubeTitle = manifest.YouTubeTitle ?? string.Empty,
                    YouTubeDescription = manifest.YouTubeDescription ?? string.Empty,
                    TargetMarket = NormalizeMarket(manifest.TargetMarket),
                    MarketLanguage = manifest.Source.Language
                }
            ];
        }

        var clips = new List<ClipCandidate>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourcesById = manifest.Sources
            .Where(source => !string.IsNullOrWhiteSpace(source.SourceId))
            .ToDictionary(source => source.SourceId, StringComparer.OrdinalIgnoreCase);
        var isMultiSource = manifest.Mode.Equals("multi_source_daily", StringComparison.OrdinalIgnoreCase);
        foreach (var item in manifest.ClipsData)
        {
            if (!Regex.IsMatch(item.Id, @"^(?:clip|custom)_\d{2}$", RegexOptions.IgnoreCase) || !ids.Add(item.Id))
                throw new InvalidOperationException("Candidate IDs must be unique and follow the clip_01 or custom_01 format.");
            var source = manifest.Source;
            if (isMultiSource || !string.IsNullOrWhiteSpace(item.SourceId))
            {
                if (string.IsNullOrWhiteSpace(item.SourceId) || !sourcesById.TryGetValue(item.SourceId, out source!))
                    throw new InvalidOperationException($"Candidate {item.Id} references an unknown source_id.");
            }
            var keptSegments = item.KeepSegments.OrderBy(segment => segment.StartSeconds).ToList();
            var previousSegmentEnd = -1d;
            foreach (var segment in keptSegments)
            {
                if (!double.IsFinite(segment.StartSeconds) || !double.IsFinite(segment.EndSeconds)
                    || segment.StartSeconds < 0 || segment.EndSeconds <= segment.StartSeconds
                    || segment.StartSeconds < previousSegmentEnd
                    || (source.DurationSeconds is > 0 and var sourceDuration && segment.EndSeconds > sourceDuration)
                    || (segment.Narration?.Length ?? 0) > 1600
                    || !double.IsFinite(segment.NarrationOffsetSeconds)
                    || segment.NarrationOffsetSeconds < 0
                    || segment.NarrationOffsetSeconds > segment.DurationSeconds)
                    throw new InvalidOperationException($"Candidate {item.Id} has invalid, overlapping, or out-of-source keep_segments.");
                previousSegmentEnd = segment.EndSeconds;
            }
            if (!double.IsFinite(item.StartSeconds) || !double.IsFinite(item.EndSeconds)
                || item.StartSeconds < 0 || item.EndSeconds <= item.StartSeconds
                || (source.DurationSeconds is > 0 and var duration && item.EndSeconds > duration))
                throw new InvalidOperationException($"Candidate {item.Id} has invalid timestamps or falls outside the video duration.");

            clips.Add(new ClipCandidate
            {
                Name = item.Id,
                SourceId = item.SourceId,
                SourceUrl = source.Url,
                SourceTitle = source.Title,
                SourceDurationSeconds = source.DurationSeconds,
                Start = item.StartSeconds,
                End = item.EndSeconds,
                KeptSegments = keptSegments,
                HeroFrameSeconds = item.HeroFrameSeconds ?? (item.StartSeconds + (item.EndSeconds - item.StartSeconds) / 2.0),
                SecondaryFrameSeconds = item.SecondaryFrameSeconds,
                ThumbnailHook = !string.IsNullOrWhiteSpace(item.ThumbnailHook) ? item.ThumbnailHook : item.Hook,
                ThumbnailFontName = !string.IsNullOrWhiteSpace(item.ThumbnailFont) ? item.ThumbnailFont : "Anton",
                EnableOpeningMotion = item.EnableOpeningMotion ?? true,
                EnableColdOpenVo = item.EnableColdOpenVo ?? true,
                OpeningMotionDurationSeconds = item.OpeningMotionDurationSeconds ?? 3.0,
                OpeningTransitionPreset = !string.IsNullOrWhiteSpace(item.OpeningTransitionPreset) ? item.OpeningTransitionPreset : "smoothleft",
                PreserveFullFrame = item.PreserveFullFrame ?? false,
                FlowPrompt = item.FlowPrompt ?? string.Empty,
                FlowUseHeroFrame = item.FlowUseHeroFrame,
                IsSelected = item.Selected,
                Hook = item.Hook,
                Reason = item.Reason,
                Caption = item.Caption,
                Hashtags = string.Join(" ", item.Hashtags),
                YouTubeTitle = item.YouTubeTitle,
                YouTubeDescription = item.YouTubeDescription,
                PublishDay = item.Day?.Trim() ?? string.Empty,
                PublishSlot = item.Slot,
                TargetMarket = NormalizeMarket(!string.IsNullOrWhiteSpace(item.TargetMarket) ? item.TargetMarket
                    : !string.IsNullOrWhiteSpace(manifest.TargetMarket) ? manifest.TargetMarket : source.TargetMarket),
                MarketLanguage = !string.IsNullOrWhiteSpace(source.Language) ? source.Language : manifest.Source.Language,
                Composite = item.Composite
            });
        }

        for (var i = 0; i < clips.Count; i++)
            for (var j = i + 1; j < clips.Count; j++)
            {
                if (!string.Equals(clips[i].SourceUrl, clips[j].SourceUrl, StringComparison.OrdinalIgnoreCase)) continue;
                var firstIntervals = clips[i].KeptSegments.Count > 0
                    ? clips[i].KeptSegments.Select(segment => (segment.StartSeconds, segment.EndSeconds))
                    : [(clips[i].Start, clips[i].End)];
                var secondIntervals = clips[j].KeptSegments.Count > 0
                    ? clips[j].KeptSegments.Select(segment => (segment.StartSeconds, segment.EndSeconds))
                    : [(clips[j].Start, clips[j].End)];
                if (firstIntervals.Any(a => secondIntervals.Any(b => a.Item1 < b.Item2 && b.Item1 < a.Item2)))
                    throw new InvalidOperationException($"Candidates {clips[i].Name} and {clips[j].Name} overlap.");
            }

        return clips;
    }

    private static bool TryNormalizePublishDay(string? value, out string normalized)
    {
        normalized = value?.Trim().ToLowerInvariant() switch
        {
            "senin" => "Senin", "selasa" => "Selasa", "rabu" => "Rabu", "kamis" => "Kamis",
            "jumat" or "jum'at" => "Jumat", "sabtu" => "Sabtu", "minggu" => "Minggu",
            _ => string.Empty
        };
        return normalized.Length > 0;
    }

    private static bool IsSupportedMarket(string? value) =>
        string.Equals(value?.Trim(), "US", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value?.Trim(), "ID", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeMarket(string? value) =>
        IsSupportedMarket(value) ? value!.Trim().ToUpperInvariant() : string.Empty;

    internal static string NormalizePythonData(string source)
    {
        var result = new System.Text.StringBuilder(source.Length + 16);
        for (var i = 0; i < source.Length;)
        {
            var ch = source[i];
            if ((ch is 'r' or 'R') && i + 1 < source.Length && source[i + 1] is '\'' or '"' && (i == 0 || !char.IsLetterOrDigit(source[i - 1]) && source[i - 1] != '_'))
            {
                i++;
                AppendPythonString(source, ref i, result, raw: true);
                continue;
            }
            if (ch is '\'' or '"')
            {
                AppendPythonString(source, ref i, result, raw: false);
                continue;
            }

            if (ch == '#')
            {
                while (i < source.Length && source[i] is not '\r' and not '\n') i++;
                continue;
            }

            if (ch == ',')
            {
                var next = i + 1;
                while (next < source.Length)
                {
                    if (char.IsWhiteSpace(source[next])) { next++; continue; }
                    if (source[next] == '#')
                    {
                        while (next < source.Length && source[next] is not '\r' and not '\n') next++;
                        continue;
                    }
                    break;
                }
                if (next < source.Length && source[next] is '}' or ']')
                {
                    i++;
                    continue;
                }
            }

            var replaced = false;
            foreach (var (from, to) in new (string From, string To)[]
            {
                ("True", "true"), ("False", "false"), ("None", "null")
            })
            {
                if (i + from.Length > source.Length || !source.AsSpan(i, from.Length).SequenceEqual(from)) continue;
                var beforeOk = i == 0 || !char.IsLetterOrDigit(source[i - 1]) && source[i - 1] != '_';
                var afterIndex = i + from.Length;
                var afterOk = afterIndex == source.Length || !char.IsLetterOrDigit(source[afterIndex]) && source[afterIndex] != '_';
                if (!beforeOk || !afterOk) continue;
                result.Append(to);
                i = afterIndex;
                replaced = true;
                break;
            }

            if (replaced) continue;
            result.Append(ch);
            i++;
        }

        return result.ToString();
    }

    private static bool TryRecoverCompleteShortClips(string literal, out ClipperJobManifest manifest, out List<ClipCandidate> clips)
    {
        manifest = new ClipperJobManifest();
        clips = [];
        var property = Regex.Match(literal, "[\"']clips_data[\"']\\s*:\\s*\\[", RegexOptions.IgnoreCase);
        if (!property.Success) return false;

        var arrayStart = property.Index + property.Length - 1;
        var completeItems = ExtractCompleteArrayObjects(literal, arrayStart + 1);
        if (completeItems.Count == 0) return false;

        var prefix = literal[..property.Index].TrimEnd().TrimEnd(',');
        string jsonPrefix;
        try
        {
            jsonPrefix = NormalizePythonData(prefix).TrimEnd();
        }
        catch (JsonException)
        {
            return false;
        }
        if (!jsonPrefix.EndsWith('}')) return false;

        var recoveredJson = jsonPrefix + ",\"clips_data\":[" + string.Join(',', completeItems) + "]}";
        try
        {
            using var document = JsonDocument.Parse(recoveredJson);
            manifest = ParseManifest(document.RootElement);
            clips = ValidateAndMap(manifest);
            return manifest.Mode.Equals("short_clips", StringComparison.OrdinalIgnoreCase) && clips.Count > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
        {
            manifest = new ClipperJobManifest();
            clips = [];
            return false;
        }
    }

    private static List<string> ExtractCompleteArrayObjects(string source, int index)
    {
        var items = new List<string>();
        while (index < source.Length)
        {
            while (index < source.Length)
            {
                if (char.IsWhiteSpace(source[index]) || source[index] == ',') { index++; continue; }
                if (source[index] == '#')
                {
                    while (index < source.Length && source[index] is not '\r' and not '\n') index++;
                    continue;
                }
                break;
            }

            if (index >= source.Length || source[index] == ']') break;
            if (source[index] != '{') break;

            var start = index;
            var objectDepth = 0;
            var quote = ' ';
            var tripleQuoted = false;
            var escaped = false;
            var complete = false;
            for (; index < source.Length; index++)
            {
                var ch = source[index];
                if (quote != ' ')
                {
                    if (escaped) { escaped = false; continue; }
                    if (ch == '\\') { escaped = true; continue; }
                    if (ch != quote) continue;
                    if (tripleQuoted && index + 2 < source.Length && source[index + 1] == quote && source[index + 2] == quote)
                    {
                        index += 2;
                        quote = ' ';
                        tripleQuoted = false;
                    }
                    else if (!tripleQuoted)
                    {
                        quote = ' ';
                    }
                    continue;
                }

                if (ch == '#')
                {
                    while (index < source.Length && source[index] is not '\r' and not '\n') index++;
                    continue;
                }
                if (ch is '\'' or '"')
                {
                    quote = ch;
                    tripleQuoted = index + 2 < source.Length && source[index + 1] == ch && source[index + 2] == ch;
                    if (tripleQuoted) index += 2;
                    continue;
                }
                if (ch == '{') objectDepth++;
                else if (ch == '}' && --objectDepth == 0)
                {
                    var rawItem = source[start..(index + 1)];
                    try
                    {
                        var jsonItem = NormalizePythonData(rawItem);
                        using var parsedItem = JsonDocument.Parse(jsonItem);
                        if (parsedItem.RootElement.ValueKind != JsonValueKind.Object) break;
                        items.Add(jsonItem);
                        index++;
                        complete = true;
                    }
                    catch (JsonException)
                    {
                        return items;
                    }
                    break;
                }
            }

            if (!complete) break;
        }
        return items;
    }

    private static void AppendPythonString(string source, ref int index, System.Text.StringBuilder result, bool raw = false)
    {
        var delimiter = source[index++];
        var tripleQuoted = index + 1 < source.Length && source[index] == delimiter && source[index + 1] == delimiter;
        if (tripleQuoted) index += 2;
        result.Append('"');

        while (index < source.Length)
        {
            var ch = source[index++];
            if (ch == delimiter)
            {
                if (!tripleQuoted || index + 1 < source.Length && source[index] == delimiter && source[index + 1] == delimiter)
                {
                    if (tripleQuoted) index += 2;
                    result.Append('"');
                    return;
                }
            }

            if (ch == '\\') {
                if (index >= source.Length) throw new JsonException("A string ends with an incomplete escape.");
                if (raw) { result.Append("\\\\"); if (source[index] == delimiter) { result.Append(delimiter == '"' ? "\\\"" : "'"); index++; } continue; }
                var escaped = source[index++];
                if (escaped is '\r' or '\n')
                {
                    if (escaped == '\r' && index < source.Length && source[index] == '\n') index++;
                    continue;
                }

                switch (escaped)
                {
                    case '\\': result.Append("\\\\"); break;
                    case '"': result.Append("\\\""); break;
                    case '\'': result.Append('\''); break;
                    case '/': result.Append('/'); break;
                    case 'n': result.Append("\\n"); break;
                    case 'r': result.Append("\\r"); break;
                    case 't': result.Append("\\t"); break;
                    case 'b': result.Append("\\b"); break;
                    case 'f': result.Append("\\f"); break;
                    case 'u':
                        if (index + 4 > source.Length || !ushort.TryParse(source.AsSpan(index, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out _))
                            throw new JsonException("A string contains an invalid Unicode escape.");
                        result.Append("\\u").Append(source.AsSpan(index, 4));
                        index += 4;
                        break;
                    case 'x':
                        if (index + 2 > source.Length || !byte.TryParse(source.AsSpan(index, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var hex))
                            throw new JsonException("A string contains an invalid hexadecimal escape.");
                        result.Append((char)hex);
                        index += 2;
                        break;
                    default:
                        result.Append("\\\\").Append(escaped);
                        break;
                }
                continue;
            }

            if (ch == '"') result.Append("\\\"");
            else if (ch is '\r' or '\n') result.Append("\\n");
            else if (ch == '\t') result.Append("\\t");
            else result.Append(ch);
        }

        throw new JsonException("A string is missing its closing quote.");
    }

    private static string ConvertJsonLiterals(string source) => ConvertTokens(source, jsonToPython: true);

    private static string ConvertTokens(string source, bool jsonToPython)
    {
        var result = new System.Text.StringBuilder(source.Length + 16);
        var inString = false;
        var escaped = false;
        for (var i = 0; i < source.Length;)
        {
            var ch = source[i];
            if (inString)
            {
                result.Append(ch);
                i++;
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '"')
            {
                inString = true;
                result.Append(ch);
                i++;
                continue;
            }

            var tokens = jsonToPython
                ? new (string From, string To)[] { ("true", "True"), ("false", "False"), ("null", "None") }
                : new (string From, string To)[] { ("True", "true"), ("False", "false"), ("None", "null") };
            var replaced = false;
            foreach (var (from, to) in tokens)
            {
                if (i + from.Length > source.Length || !source.AsSpan(i, from.Length).SequenceEqual(from)) continue;
                var beforeOk = i == 0 || !char.IsLetterOrDigit(source[i - 1]) && source[i - 1] != '_';
                var afterIndex = i + from.Length;
                var afterOk = afterIndex == source.Length || !char.IsLetterOrDigit(source[afterIndex]) && source[afterIndex] != '_';
                if (!beforeOk || !afterOk) continue;
                result.Append(to);
                i = afterIndex;
                replaced = true;
                break;
            }
            if (!replaced)
            {
                result.Append(ch);
                i++;
            }
        }
        return result.ToString();
    }

    private static bool IsYouTubeUrl(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "www.youtube-nocookie.com";
}
