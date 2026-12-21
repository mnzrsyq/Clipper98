using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Clipper98;

public sealed class ScanResult
{
    public string Title { get; set; } = string.Empty;
    public double Duration { get; set; }
    public string TranscriptSource { get; set; } = string.Empty;
    public List<TranscriptCue> Cues { get; set; } = [];
    public List<ClipCandidate> Clips { get; set; } = [];
}

public class TranscriptCue
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = string.Empty;
    public List<WordTiming> Words { get; set; } = [];
}

public sealed class SubtitleCue : TranscriptCue
{
    public new List<SubtitleWord> Words { get; set; } = [];
}

public class WordTiming
{
    public double Start { get; set; }
    public double End { get; set; }
    public string Text { get; set; } = string.Empty;
}

public sealed class SubtitleWord : WordTiming { }

public sealed class ClipCandidate : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public string Name { get; set; } = string.Empty;
    public double Start { get; set; }
    public double End { get; set; }
    public double? HeroFrameSeconds { get; set; }
    public double? SecondaryFrameSeconds { get; set; }
    public string ThumbnailHook { get; set; } = string.Empty;
    public string ThumbnailFontName { get; set; } = "Anton";
    public bool EnableOpeningMotion { get; set; }
    public bool EnableColdOpenVo { get; set; } = true;
    public double OpeningMotionDurationSeconds { get; set; } = 3.0;
    public string OpeningTransitionPreset { get; set; } = "smoothleft";
    public bool PreserveFullFrame { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public string Hook { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public string Hashtags { get; set; } = string.Empty;
    public string YouTubeTitle { get; set; } = string.Empty;
    public string YouTubeDescription { get; set; } = string.Empty;
    public string TargetMarket { get; set; } = string.Empty;
    public string MarketLanguage { get; set; } = string.Empty;
    public string PublishDay { get; set; } = string.Empty;
    public int PublishSlot { get; set; }
    public string SourceId { get; set; } = string.Empty;
    public string SourceUrl { get; set; } = string.Empty;
    public string SourceTitle { get; set; } = string.Empty;
    public double? SourceDurationSeconds { get; set; }
    public List<KeptSegment> KeptSegments { get; set; } = [];
    public ClipCompositeConfig? Composite { get; set; }
    public string FlowPrompt { get; set; } = string.Empty;
    public bool FlowUseHeroFrame { get; set; }

    public double DisplayDurationSeconds => KeptSegments.Count > 0
        ? KeptSegments.Sum(segment => Math.Max(0, segment.EndSeconds - segment.StartSeconds))
        : Math.Max(0, End - Start);

    public string TimeRange => KeptSegments.Count > 0
        ? $"{KeptSegments.Count} segments · {TimeSpan.FromSeconds(DisplayDurationSeconds):mm\\:ss}"
        : $"{FormatTime(Start)} - {FormatTime(End)}";

    public string DisplayTitle => string.IsNullOrWhiteSpace(YouTubeTitle)
        ? (string.IsNullOrWhiteSpace(Hook) ? Name : Hook)
        : YouTubeTitle;

    public string ScheduleBadge => string.IsNullOrWhiteSpace(PublishDay) || PublishSlot <= 0
        ? string.Empty
        : $"{PublishDay} · Slot {PublishSlot}";

    private static string FormatTime(double seconds)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public class KeptSegment
{
    [JsonPropertyName("start_seconds")]
    public double StartSeconds { get; set; }

    [JsonPropertyName("end_seconds")]
    public double EndSeconds { get; set; }

    [JsonPropertyName("keep_segments")]
    public List<KeptSegment> KeepSegments { get; set; } = [];

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("narration")]
    public string Narration { get; set; } = string.Empty;

    [JsonPropertyName("narration_offset_seconds")]
    public double NarrationOffsetSeconds { get; set; }

    [JsonIgnore]
    public double DurationSeconds => Math.Max(0, EndSeconds - StartSeconds);

    [JsonIgnore]
    public string TimeRange => $"{TimeSpan.FromSeconds(StartSeconds):mm\\:ss} - {TimeSpan.FromSeconds(EndSeconds):mm\\:ss}";
}

public sealed class CondensedSegment : KeptSegment { }

// ==========================================
// COMPOSITE INTRO MODELS (4-LAYER HOOK)
// ==========================================

public sealed class ClipCompositeConfig
{
    [JsonPropertyName("segments")]
    public List<CompositeSegment> Segments { get; set; } = [];
}

public sealed class CompositeJobManifest
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("canvas")]
    public CompositeCanvasConfig Canvas { get; set; } = new();

    [JsonPropertyName("voice_profile")]
    public CompositeVoiceProfile VoiceProfile { get; set; } = new();

    [JsonPropertyName("jobs")]
    public List<CompositeClipJob> Jobs { get; set; } = [];
}

public sealed class CompositeCanvasConfig
{
    [JsonPropertyName("width")]
    public int Width { get; set; } = 1080;

    [JsonPropertyName("height")]
    public int Height { get; set; } = 1920;

    [JsonPropertyName("fps")]
    public double Fps { get; set; } = 30;
}

public sealed class CompositeVoiceProfile
{
    [JsonPropertyName("provider")]
    public string Provider { get; set; } = string.Empty;

    [JsonPropertyName("voice")]
    public string Voice { get; set; } = string.Empty;

    [JsonPropertyName("rate_percent")]
    public int? RatePercent { get; set; }

    [JsonPropertyName("volume_percent")]
    public int? VolumePercent { get; set; }

    // Alias skema Gemini/SKILL: "engine": "edge-tts", "voice_id": "en-US-GuyNeural", "rate": "+10%".
    [JsonPropertyName("engine")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Engine
    {
        get => null;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            Provider = value.Contains("edge", StringComparison.OrdinalIgnoreCase) ? "edge"
                : value.Contains("fish", StringComparison.OrdinalIgnoreCase) ? "fish"
                : value.Trim();
        }
    }

    [JsonPropertyName("voice_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VoiceId
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) Voice = value.Trim(); }
    }

    [JsonPropertyName("rate")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Rate
    {
        get => null;
        set
        {
            if (value is not { } element) return;
            double number;
            if (element.ValueKind == JsonValueKind.Number) number = element.GetDouble();
            else if (element.ValueKind == JsonValueKind.String
                && double.TryParse(element.GetString()?.Replace("%", string.Empty).Trim(),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                number = parsed;
            else return;
            RatePercent = (int)Math.Clamp(Math.Round(number), -50, 100);
        }
    }

    [JsonPropertyName("original_volume_percent")]
    public int? OriginalVolumePercent { get; set; }

    [JsonPropertyName("pitch_cents")]
    public int? PitchCents { get; set; }
}

public sealed class CompositeClipJob
{
    [JsonPropertyName("clip_id")]
    public string ClipId { get; set; } = string.Empty;

    [JsonPropertyName("primary_source_id")]
    public string PrimarySourceId { get; set; } = string.Empty;

    [JsonPropertyName("segments")]
    public List<CompositeSegment> Segments { get; set; } = [];
}

public sealed class CompositeSegment
{
    [JsonPropertyName("layout_mode")]
    public string LayoutMode { get; set; } = "center_hero";

    [JsonPropertyName("duration_seconds")]
    public double DurationSeconds { get; set; } = 2.5;

    [JsonPropertyName("voice_over")]
    public string VoiceOver { get; set; } = string.Empty;

    // Skema Gemini/SKILL memakai "vo_text" dan "pattern". Tanpa alias ini VO kosong dan layout selalu center_hero.
    [JsonPropertyName("vo_text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VoText
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) VoiceOver = value; }
    }

    [JsonPropertyName("pattern")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Pattern
    {
        get => null;
        set { if (!string.IsNullOrWhiteSpace(value)) LayoutMode = value.Trim(); }
    }

    [JsonPropertyName("on_screen_text")]
    public string OnScreenText { get; set; } = string.Empty;

    [JsonPropertyName("anchor")]
    public CompositeSourceRef Anchor { get; set; } = new();

    [JsonPropertyName("overlay")]
    public CompositeSourceRef? Overlay { get; set; }
}

public sealed class CompositeSourceRef
{
    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = "source_01";

    [JsonPropertyName("start_seconds")]
    public double StartSeconds { get; set; }

    [JsonPropertyName("end_seconds")]
    public double EndSeconds { get; set; }

    [JsonPropertyName("keep_segments")]
    public List<KeptSegment> KeepSegments { get; set; } = [];
}

// ==========================================
// MANIFEST & JOB MODELS
// ==========================================

public sealed class ManifestConstraints
{
    [JsonPropertyName("max_height")]
    public int MaxHeight { get; set; } = 1080;
}

public sealed class ClipperJobManifest
{
    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "short_clips";

    [JsonPropertyName("target_duration_seconds")]
    public int TargetDurationSeconds { get; set; }

    [JsonPropertyName("target_market")]
    public string TargetMarket { get; set; } = string.Empty;

    [JsonPropertyName("requested_candidate_count")]
    public int RequestedCandidateCount { get; set; } = 1;

    [JsonPropertyName("requested_slot_count")]
    public int? RequestedSlotCount { get; set; }

    [JsonPropertyName("condensed_summary")]
    public string CondensedSummary { get; set; } = string.Empty;

    [JsonPropertyName("youtube_title")]
    public string YouTubeTitle { get; set; } = string.Empty;

    [JsonPropertyName("youtube_description")]
    public string YouTubeDescription { get; set; } = string.Empty;

    [JsonPropertyName("hero_frame_seconds")]
    public double? HeroFrameSeconds { get; set; }

    [JsonPropertyName("secondary_frame_seconds")]
    public double? SecondaryFrameSeconds { get; set; }

    [JsonPropertyName("thumbnail_hook")]
    public string ThumbnailHook { get; set; } = string.Empty;

    [JsonPropertyName("thumbnail_font")]
    public string ThumbnailFont { get; set; } = "Anton";

    [JsonPropertyName("enable_opening_motion")]
    public bool? EnableOpeningMotion { get; set; }

    [JsonPropertyName("enable_cold_open_vo")]
    public bool? EnableColdOpenVo { get; set; } = true;

    [JsonPropertyName("opening_motion_duration_seconds")]
    public double? OpeningMotionDurationSeconds { get; set; } = 3.0;

    [JsonPropertyName("opening_transition_preset")]
    public string OpeningTransitionPreset { get; set; } = "smoothleft";

    [JsonPropertyName("constraints")]
    public ManifestConstraints Constraints { get; set; } = new();

    [JsonPropertyName("source")]
    public ClipperJobSource Source { get; set; } = new();

    [JsonPropertyName("sources")]
    public List<ClipperJobSource> Sources { get; set; } = [];

    [JsonPropertyName("clips_data")]
    public List<ClipperJobClip> ClipsData { get; set; } = [];

    [JsonPropertyName("keep_segments")]
    public List<KeptSegment> KeepSegments { get; set; } = [];

    [JsonPropertyName("composite_defaults")]
    public CompositeJobManifest? CompositeDefaults { get; set; }
}

public sealed class ClipperJobSource
{
    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = "source_01";

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "youtube";

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("language")]
    public string Language { get; set; } = string.Empty;

    [JsonPropertyName("target_market")]
    public string TargetMarket { get; set; } = string.Empty;

    [JsonPropertyName("duration_seconds")]
    public double? DurationSeconds { get; set; }
}

public sealed class ClipperJobClip
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("source_id")]
    public string SourceId { get; set; } = string.Empty;

    [JsonPropertyName("source_url")]
    public string SourceUrl { get; set; } = string.Empty;

    [JsonPropertyName("source_title")]
    public string SourceTitle { get; set; } = string.Empty;

    [JsonPropertyName("source_duration_seconds")]
    public double? SourceDurationSeconds { get; set; }

    [JsonPropertyName("flow_prompt")]
    public string FlowPrompt { get; set; } = string.Empty;

    [JsonPropertyName("flow_use_hero_frame")]
    public bool FlowUseHeroFrame { get; set; }

    [JsonPropertyName("start_seconds")]
    public double StartSeconds { get; set; }

    [JsonPropertyName("end_seconds")]
    public double EndSeconds { get; set; }

    [JsonPropertyName("keep_segments")]
    public List<KeptSegment> KeepSegments { get; set; } = [];

    [JsonPropertyName("hero_frame_seconds")]
    public double? HeroFrameSeconds { get; set; }

    [JsonPropertyName("secondary_frame_seconds")]
    public double? SecondaryFrameSeconds { get; set; }

    [JsonPropertyName("thumbnail_hook")]
    public string ThumbnailHook { get; set; } = string.Empty;

    [JsonPropertyName("thumbnail_font")]
    public string ThumbnailFont { get; set; } = "Anton";

    [JsonPropertyName("enable_opening_motion")]
    public bool? EnableOpeningMotion { get; set; }

    [JsonPropertyName("enable_cold_open_vo")]
    public bool? EnableColdOpenVo { get; set; } = true;

    [JsonPropertyName("opening_motion_duration_seconds")]
    public double? OpeningMotionDurationSeconds { get; set; } = 3.0;

    [JsonPropertyName("opening_transition_preset")]
    public string OpeningTransitionPreset { get; set; } = "smoothleft";

    [JsonPropertyName("preserve_full_frame")]
    public bool? PreserveFullFrame { get; set; }

    [JsonPropertyName("selected")]
    public bool Selected { get; set; } = true;

    [JsonPropertyName("hook")]
    public string Hook { get; set; } = string.Empty;

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = string.Empty;

    [JsonPropertyName("caption")]
    public string Caption { get; set; } = string.Empty;

    [JsonPropertyName("hashtags")]
    public List<string> Hashtags { get; set; } = [];

    [JsonPropertyName("youtube_title")]
    public string YouTubeTitle { get; set; } = string.Empty;

    [JsonPropertyName("youtube_description")]
    public string YouTubeDescription { get; set; } = string.Empty;

    [JsonPropertyName("target_market")]
    public string TargetMarket { get; set; } = string.Empty;

    [JsonPropertyName("market_language")]
    public string MarketLanguage { get; set; } = string.Empty;

    [JsonPropertyName("day")]
    public string Day { get; set; } = string.Empty;

    [JsonPropertyName("slot")]
    public int Slot { get; set; }

    [JsonPropertyName("composite")]
    public ClipCompositeConfig? Composite { get; set; }
}

// ==========================================
// STYLING, TTS & RENDER REQUEST MODELS
// ==========================================

public sealed record NarrationTrack(string FilePath, double StartSeconds);

public sealed class CaptionStyle
{
    public string FontName { get; set; } = "Segoe UI";
    public string FontFilePath { get; set; } = string.Empty;
    public bool FontBold { get; set; } = true;
    public bool FontItalic { get; set; }
    public int FontWeight { get; set; } = 700; // OpenType weight: 400=Regular, 700=Bold
    public int FontSize { get; set; } = 100;
    public double LetterSpacing { get; set; }
    public int LineSpacing { get; set; } = 10;
    public string TextColor { get; set; } = "White";
    public string HighlightColor { get; set; } = "Yellow";
    public string HighlightMode { get; set; } = "color";
    public int Outline { get; set; } = 5;
    public bool HighlightEnabled { get; set; } = true;
    public bool GlowEnabled { get; set; }
    public bool ShadowEnabled { get; set; } = true;
    public bool WordByWord { get; set; }
    public int PositionY { get; set; } = 1420;
    public int MaxLines { get; set; } = 2;
    public string TextCase { get; set; } = "sentence";
    public string AnimationPreset { get; set; } = "highlight";
    // Tampilan lanjutan untuk preset baru. Nilai default = perilaku lama.
    public string OutlineColor { get; set; } = string.Empty;   // kosong = hitam
    public string ShadowColor { get; set; } = string.Empty;    // kosong = hitam setengah transparan
    public int ShadowDepth { get; set; }                       // 0 = 3 (nilai lama)
    public double SoftBlur { get; set; } = -1;                 // -1 = lama (blur3 bila shadow/glow aktif), 0 = tajam
    public bool NeonGlow { get; set; }
}

public sealed class SubtitleStylePreset
{
    public string Name { get; set; } = string.Empty;
    public CaptionStyle Style { get; set; } = new();
}

public sealed class ThumbnailHookStyle
{
    public string FontName { get; set; } = "Anton";
    public string FontFilePath { get; set; } = string.Empty;
    public bool HookEnabled { get; set; } = true;
    public int FontSize { get; set; } = 128;
    public string FirstLineColor { get; set; } = "#FFFFFF";
    public string SecondLineColor { get; set; } = "#FFF000";
    public string OutlineColor { get; set; } = "#000000";
    public int OutlineSize { get; set; } = 10;
    public bool ShadowEnabled { get; set; } = true;
    public string ShadowColor { get; set; } = "#000000";
    public int ShadowBlur { get; set; } = 7;
    public int ShadowOffset { get; set; } = 5;
    public double ShadowOpacity { get; set; } = 0.8;
    public bool BadgeEnabled { get; set; } = true;
    public string BadgeColor { get; set; } = "#D9232E";
    public string BadgeShape { get; set; } = "rounded";
    public int LineSpacing { get; set; } = 8;
    public int PositionY { get; set; } = 565;
    public string OpeningAnimationPreset { get; set; } = "pop";
    public string OpeningTransitionPreset { get; set; } = "smoothleft";
}

public sealed class TtsOptions
{
    public string Provider { get; set; } = "fish";
    public string Voice { get; set; } = "budi";
    public int RatePercent { get; set; }
    public int VolumePercent { get; set; } = 100;
    public int OriginalVolumePercent { get; set; } = 100;
    public int PitchCents { get; set; }
}

public sealed class RenderPerformanceOptions
{
    public string EncoderMode { get; set; } = "auto";
    public string CpuPreset { get; set; } = "veryfast";
    public int MaxParallelClips { get; set; } = 1;
    public int MaxThreads { get; set; }
    [JsonIgnore] public int ParallelClips { get => MaxParallelClips; set => MaxParallelClips = value; }
    [JsonIgnore] public int ThreadsPerRender { get => MaxThreads; set => MaxThreads = value; }
    public string ProcessPriority { get; set; } = "BelowNormal";

    public int ResolveThreads()
    {
        if (MaxThreads > 0) return MaxThreads;
        return Math.Max(2, Environment.ProcessorCount - 1);
    }

    public int ResolveParallelClips(int totalClips)
    {
        if (totalClips <= 1) return 1;
        if (MaxParallelClips > 0) return Math.Min(totalClips, MaxParallelClips);
        var cores = Environment.ProcessorCount;
        var auto = cores >= 12 ? 3 : cores >= 8 ? 2 : 1;
        return Math.Min(totalClips, auto);
    }

    public ProcessPriorityClass ResolveProcessPriority() => ProcessPriority switch
    {
        "Idle" => ProcessPriorityClass.Idle,
        "Normal" => ProcessPriorityClass.Normal,
        _ => ProcessPriorityClass.BelowNormal
    };
}

public sealed class RenderJobRequest
{
    public string Url { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string YouTubeTitle { get; set; } = string.Empty;
    public string YouTubeDescription { get; set; } = string.Empty;
    public string TargetMarket { get; set; } = string.Empty;
    public string Day { get; set; } = string.Empty;
    public int Slot { get; set; }
    public ClipperJobClip Clip { get; set; } = new();
    public List<KeptSegment> Segments { get; set; } = [];
    public double? HeroFrameSeconds { get; set; }
    public string ThumbnailHook { get; set; } = string.Empty;
    public string ThumbnailFont { get; set; } = "Anton";
    public bool EnableOpeningMotion { get; set; }
    public bool EnableColdOpenVo { get; set; } = true;
    public double OpeningMotionDurationSeconds { get; set; } = 3.0;
    public string OpeningTransitionPreset { get; set; } = "smoothleft";
    public bool UseSubtitles { get; set; } = true;
    public bool UseNarration { get; set; }
    public TtsOptions TtsOptions { get; set; } = new();
    public bool PreserveSourceAspectRatio { get; set; }
    public string SequenceRatio { get; set; } = "9:16";
    public string ContentAreaRatio { get; set; } = "9:16";
    public string SmartCropSensitivity { get; set; } = "balanced";
    public CaptionStyle CaptionStyle { get; set; } = new();
    public ThumbnailHookStyle ThumbnailHookStyle { get; set; } = new();
    public string OutputFolder { get; set; } = string.Empty;
    public string Language { get; set; } = "id";
    public string SubtitleSource { get; set; } = "whisper";
    public string FramePngPath { get; set; } = string.Empty;
    public RenderPerformanceOptions RenderPerformance { get; set; } = new();
    public bool PreserveFullFrame { get; set; }
    public RenderPerformanceOptions Performance { get; set; } = new();
    public string ProgressFile { get; set; } = string.Empty;
}

// ==========================================
// SETTINGS & YOUTUBE UPLOAD QUEUE MODELS
// ==========================================

public sealed class AppSettings
{
    public string OutputFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clipper98");
    public bool NightMode { get; set; } = true;
    public string TtsProvider { get; set; } = "fish";
    public string TtsVoice { get; set; } = "budi";
    public string FishApiKey { get; set; } = string.Empty;
    public bool UseNarration { get; set; }
    public int TtsRatePercent { get; set; }
    public int TtsVolumePercent { get; set; } = 100;
    public int OriginalVolumePercent { get; set; } = 100;
    public int TtsPitchCents { get; set; }
    public bool UseShortClipSubtitles { get; set; } = true;
    public bool UseCondensedSubtitles { get; set; } = true;
    public bool SmartCropEnabled { get; set; } = true;
    public string SubtitleLanguage { get; set; } = "id";
    public string SelectedSubtitlePreset { get; set; } = "builtin:0";
    public CaptionStyle? SavedCaptionStyle { get; set; }
    public List<SubtitleStylePreset> SubtitlePresets { get; set; } = [];
    public ThumbnailHookStyle ThumbnailHookStyle { get; set; } = new();
    public string ThumbnailFontName { get; set; } = "Anton";
    public bool EnableOpeningMotion { get; set; }
    public bool EnableColdOpenVo { get; set; } = true;
    public string FramePngPath { get; set; } = string.Empty;
    public RenderPerformanceOptions RenderPerformance { get; set; } = new();
    public string SequenceRatio { get; set; } = "9:16";
    public string ContentAreaRatio { get; set; } = "9:16";
    // Pengaturan framing mode Condense disimpan terpisah dari Short Clips.
    public string CondensedSequenceRatio { get; set; } = "source";
    public string CondensedContentAreaRatio { get; set; } = "4:5";
    public string SmartCropSensitivity { get; set; } = "balanced";
    public RenderPerformanceOptions Performance { get; set; } = new();
    public string YouTubeClientSecretsJson { get; set; } = string.Empty;
    public string YouTubeBrowserPath { get; set; } = string.Empty;
    public string LastYouTubeChannelTitle { get; set; } = string.Empty;
    public DateTimeOffset? LastUploadedPublishAt { get; set; }
    public string LastUploadedVideoId { get; set; } = string.Empty;
    public List<string> CustomWeekdaySlots { get; set; } = [];
    public List<string> CustomWeekendSlots { get; set; } = [];
    public List<string> CustomUsPublishSlots { get; set; } = ["02:00", "07:00", "21:00"];
    public List<string> CustomIdPublishSlots { get; set; } = ["11:30", "16:30", "19:00"];
    public int AdditionalSlotIntervalHours { get; set; } = 3;
    public List<YouTubeUploadItem> YouTubeUploadQueue { get; set; } = [];
    public List<YouTubeAccount> YouTubeAccounts { get; set; } = [];
    public string? ActiveYouTubeAccountId { get; set; } = string.Empty;
}


    public class YouTubeAccount
    {
        public string Id { get; set; } = string.Empty;  // YouTube channel ID
        public string Title { get; set; } = string.Empty; // Channel title
    }

public sealed class YouTubeUploadItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _title = string.Empty;
    private string _description = string.Empty;
    private DateTimeOffset? _publishAt;
    private string _uploadStatus = "Queued";
    private string _youTubeVideoId = string.Empty;
    private int _queueNumber;

    public int QueueNumber
    {
        get => _queueNumber;
        set { if (_queueNumber != value) { _queueNumber = value; OnPropertyChanged(); } }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }

    public string FilePath { get; set; } = string.Empty;
    public string ClipName { get; set; } = string.Empty;
    public string FileName => string.IsNullOrWhiteSpace(FilePath) ? ClipName : Path.GetFileName(FilePath);

    public string Title
    {
        get => _title;
        set { if (_title != value) { _title = value; OnPropertyChanged(); } }
    }

    public string Description
    {
        get => _description;
        set { if (_description != value) { _description = value; OnPropertyChanged(); } }
    }

    public string OriginalTitle { get; set; } = string.Empty;
    public string OriginalDescription { get; set; } = string.Empty;
    public bool HasEmbeddedMetadata { get; set; }
    // Source video info for the used-moments log (see UsedMomentsLog). Empty for old or manually added items.
    public string SourceUrl { get; set; } = string.Empty;
    public string SourceTitle { get; set; } = string.Empty;
    public List<SourceRange> SourceRanges { get; set; } = [];
    public string PublishDay { get; set; } = string.Empty;
    public int PublishSlot { get; set; }
    public string TargetMarket { get; set; } = string.Empty;
    public string MarketLanguage { get; set; } = string.Empty;

    public DateTimeOffset? PublishAt
    {
        get => _publishAt;
        set
        {
            if (_publishAt != value)
            {
                _publishAt = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PublishAtDisplay));
            }
        }
    }

    public string PublishAtDisplay
    {
        get
        {
            if (PublishAt is not { } dt) return "Unscheduled";
            TimeZoneInfo zone;
            try { zone = TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
            catch { zone = TimeZoneInfo.Local; }
            var wib = TimeZoneInfo.ConvertTime(dt, zone);
            return $"{wib:yyyy-MM-dd HH:mm} WIB";
        }
    }

    public string CategoryDisplay => string.IsNullOrWhiteSpace(PublishDay) || PublishSlot <= 0
        ? (string.IsNullOrWhiteSpace(TargetMarket) ? "-" : TargetMarket)
        : $"{TargetMarket} · {PublishDay} #{PublishSlot}";

    public string UploadStatus
    {
        get => _uploadStatus;
        set { if (_uploadStatus != value) { _uploadStatus = value; OnPropertyChanged(); } }
    }

    public string YouTubeVideoId
    {
        get => _youTubeVideoId;
        set { if (_youTubeVideoId != value) { _youTubeVideoId = value; OnPropertyChanged(); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum ProgressKind
{
    Stage,
    Download
}

public sealed class JobProgress
{
    public JobProgress() { }

    public JobProgress(ProgressKind kind, string message, double? percent = null, string? size = null, string? speed = null, string? eta = null)
    {
        Kind = kind;
        Message = message;
        Percent = percent;
        Size = size;
        Speed = speed;
        Eta = eta;
    }

    public ProgressKind Kind { get; set; } = ProgressKind.Stage;
    public string Message { get; set; } = string.Empty;
    public double? Percent { get; set; }
    public string? Size { get; set; }
    public string? Speed { get; set; }
    public string? Eta { get; set; }

    public static JobProgress Stage(string message) => new()
    {
        Kind = ProgressKind.Stage,
        Message = message
    };

    public static JobProgress Download(string message, double? percent = null, string? size = null, string? speed = null, string? eta = null) => new()
    {
        Kind = ProgressKind.Download,
        Message = message,
        Percent = percent,
        Size = size,
        Speed = speed,
        Eta = eta
    };
}