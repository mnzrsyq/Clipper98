namespace Clipper98;

using System.Text.Json.Serialization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Globalization;

public sealed class FlowThumbnailClipItem : INotifyPropertyChanged
{
    private string _status = "Pending";
    private string _prompt = string.Empty;
    private bool _useHeroFrame = true;

    public string Title { get; init; } = string.Empty;
    public string HeroImagePath { get; init; } = string.Empty;
    public string SecondaryImagePath { get; init; } = string.Empty;
    public bool HasHeroImage => !string.IsNullOrWhiteSpace(HeroImagePath) && System.IO.File.Exists(HeroImagePath);

    public string Prompt
    {
        get => _prompt;
        set { _prompt = value; OnPropertyChanged(); }
    }

    public bool UseHeroFrame
    {
        get => _useHeroFrame;
        set { _useHeroFrame = value; OnPropertyChanged(); }
    }

    public string Status
    {
        get => _status;
        set { _status = value; OnPropertyChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SubtitleCue
{
    public double Start { get; init; }
    public double End { get; init; }
    public string Text { get; init; } = string.Empty;
    public List<SubtitleWord> Words { get; init; } = [];
}

public sealed class SubtitleWord
{
    public double Start { get; init; }
    public double End { get; init; }
    public string Text { get; init; } = string.Empty;
}

public sealed class ClipCandidate
{
    public bool IsSelected { get; set; } = true;
    public string Name { get; set; } = string.Empty;
    public string SourceId { get; set; } = string.Empty;
    public string SourceUrl { get; init; } = string.Empty;
    public string SourceTitle { get; init; } = string.Empty;
    public double? SourceDurationSeconds { get; init; }
    public double Start { get; set; }
    public double End { get; set; }
    public double DisplayDurationSeconds => KeptSegments.Count > 0
        ? KeptSegments.Sum(segment => segment.DurationSeconds)
        : Math.Max(0, End - Start);
    public string Hook { get; set; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public string Caption { get; init; } = string.Empty;
    public string Hashtags { get; init; } = string.Empty;
    public string YouTubeTitle { get; set; } = string.Empty;
    public string YouTubeDescription { get; set; } = string.Empty;
    public string TargetMarket { get; set; } = string.Empty;
    public string MarketLanguage { get; set; } = string.Empty;
    public string PublishDay { get; set; } = string.Empty;
    public int PublishSlot { get; set; }
    public double? HeroFrameSeconds { get; set; }
    public double? SecondaryFrameSeconds { get; set; }
    public string ThumbnailHook { get; set; } = string.Empty;
    public string FlowPrompt { get; set; } = string.Empty;
    public bool EnableOpeningMotion { get; set; }
    public bool EnableColdOpenVo { get; set; } = true;
    public double OpeningMotionDurationSeconds { get; set; } = 2.0;
    public string OpeningTransitionPreset { get; set; } = "fade";
    public string ThumbnailFontName { get; set; } = "Anton";
    public bool PreserveFullFrame { get; set; }
    public bool FlowUseHeroFrame { get; set; } = true;
    public List<CondensedSegment> KeptSegments { get; set; } = [];
    public CompositeClipBlock? Composite { get; set; }
    public string DisplayTitle => !string.IsNullOrWhiteSpace(YouTubeTitle) ? YouTubeTitle : (!string.IsNullOrWhiteSpace(Hook) ? Hook : Name);
    public string TimeRange => KeptSegments.Count > 0
        ? $"{KeptSegments.Count} segments · {TimeSpan.FromSeconds(DisplayDurationSeconds):mm\\:ss}"
        : $"{TimeSpan.FromSeconds(Start):hh\\:mm\\:ss} - {TimeSpan.FromSeconds(End):hh\\:mm\\:ss}";
}

public sealed class CondensedSegment
{
    [JsonPropertyName("start_seconds")] public double StartSeconds { get; set; }
    [JsonPropertyName("end_seconds")] public double EndSeconds { get; set; }
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
    [JsonPropertyName("narration")] public string Narration { get; set; } = string.Empty;
    [JsonPropertyName("narration_offset_seconds")] public double NarrationOffsetSeconds { get; set; }
    [JsonIgnore] public double DurationSeconds => EndSeconds - StartSeconds;
    [JsonIgnore] public string TimeRange => $"{TimeSpan.FromSeconds(StartSeconds):hh\\:mm\\:ss} - {TimeSpan.FromSeconds(EndSeconds):hh\\:mm\\:ss}";
}

public sealed class ClipperJobManifest
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("mode")] public string Mode { get; set; } = "short_clips";
    [JsonPropertyName("source")] public ClipperJobSource Source { get; set; } = new();
    [JsonPropertyName("sources")] public List<ClipperJobSource> Sources { get; set; } = [];
    [JsonPropertyName("composite_defaults")] public CompositeDefaultsConfig? CompositeDefaults { get; set; }
    [JsonPropertyName("requested_candidate_count")] public int RequestedCandidateCount { get; set; } = 5;
    [JsonPropertyName("requested_slot_count")] public int? RequestedSlotCount { get; set; }
    [JsonPropertyName("target_market")] public string TargetMarket { get; set; } = string.Empty;
    [JsonPropertyName("target_duration_seconds")] public int TargetDurationSeconds { get; set; }
    [JsonPropertyName("condensed_summary")] public string CondensedSummary { get; set; } = string.Empty;
    [JsonPropertyName("youtube_title")] public string YouTubeTitle { get; set; } = string.Empty;
    [JsonPropertyName("youtube_description")] public string YouTubeDescription { get; set; } = string.Empty;
    [JsonPropertyName("hero_frame_seconds")] public double? HeroFrameSeconds { get; set; }
    [JsonPropertyName("secondary_frame_seconds")] public double? SecondaryFrameSeconds { get; set; }
    [JsonPropertyName("thumbnail_hook")] public string? ThumbnailHook { get; set; }
    [JsonPropertyName("flow_prompt")] public string? FlowPrompt { get; set; }
    [JsonPropertyName("thumbnail_font")] public string? ThumbnailFont { get; set; }
    [JsonPropertyName("enable_opening_motion")] public bool? EnableOpeningMotion { get; set; }
    [JsonPropertyName("enable_cold_open_vo")] public bool? EnableColdOpenVo { get; set; }
    [JsonPropertyName("opening_motion_duration_seconds")] public double? OpeningMotionDurationSeconds { get; set; }
    [JsonPropertyName("opening_transition_preset")] public string? OpeningTransitionPreset { get; set; }
    [JsonPropertyName("preserve_full_frame")] public bool? PreserveFullFrame { get; set; }
    [JsonPropertyName("keep_segments")] public List<CondensedSegment> KeepSegments { get; set; } = [];
    [JsonPropertyName("constraints")] public ClipperJobConstraints Constraints { get; set; } = new();
    [JsonPropertyName("clips_data")] public List<ClipperJobClip> ClipsData { get; set; } = [];
}

public sealed class ClipperJobSource
{
    [JsonPropertyName("source_id")] public string SourceId { get; set; } = string.Empty;
    [JsonPropertyName("platform")] public string Platform { get; set; } = "youtube";
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("video_id")] public string VideoId { get; set; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; set; } = "Video YouTube";
    [JsonPropertyName("duration_seconds")] public double? DurationSeconds { get; set; }
    [JsonPropertyName("language")] public string Language { get; set; } = string.Empty;
    [JsonPropertyName("target_market")] public string TargetMarket { get; set; } = string.Empty;
}

public sealed class ClipperJobConstraints
{
    [JsonPropertyName("min_duration_seconds")] public int MinDurationSeconds { get; set; }
    [JsonPropertyName("max_duration_seconds")] public int MaxDurationSeconds { get; set; }
    [JsonPropertyName("max_height")] public int MaxHeight { get; set; } = 1080;
}

public sealed class ClipperJobClip
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("source_id")] public string SourceId { get; set; } = string.Empty;
    [JsonPropertyName("start_seconds")] public double StartSeconds { get; set; }
    [JsonPropertyName("end_seconds")] public double EndSeconds { get; set; }
    [JsonPropertyName("keep_segments")] public List<CondensedSegment> KeepSegments { get; set; } = [];
    [JsonPropertyName("hero_frame_seconds")] public double? HeroFrameSeconds { get; set; }
    [JsonPropertyName("secondary_frame_seconds")] public double? SecondaryFrameSeconds { get; set; }
    [JsonPropertyName("thumbnail_hook")] public string? ThumbnailHook { get; set; }
    [JsonPropertyName("flow_prompt")] public string? FlowPrompt { get; set; }
    [JsonPropertyName("thumbnail_font")] public string? ThumbnailFont { get; set; }
    [JsonPropertyName("enable_opening_motion")] public bool? EnableOpeningMotion { get; set; }
    [JsonPropertyName("enable_cold_open_vo")] public bool? EnableColdOpenVo { get; set; }
    [JsonPropertyName("opening_motion_duration_seconds")] public double? OpeningMotionDurationSeconds { get; set; }
    [JsonPropertyName("opening_transition_preset")] public string? OpeningTransitionPreset { get; set; }
    [JsonPropertyName("preserve_full_frame")] public bool? PreserveFullFrame { get; set; }
    [JsonPropertyName("flow_use_hero_frame")] public bool? FlowUseHeroFrame { get; set; }
    [JsonPropertyName("selected")] public bool Selected { get; set; } = true;
    [JsonPropertyName("hook")] public string Hook { get; set; } = string.Empty;
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
    [JsonPropertyName("caption")] public string Caption { get; set; } = string.Empty;
    [JsonPropertyName("hashtags")] public List<string> Hashtags { get; set; } = [];
    [JsonPropertyName("youtube_title")] public string YouTubeTitle { get; set; } = string.Empty;
    [JsonPropertyName("youtube_description")] public string YouTubeDescription { get; set; } = string.Empty;
    [JsonPropertyName("day")] public string Day { get; set; } = string.Empty;
    [JsonPropertyName("slot")] public int Slot { get; set; }
    [JsonPropertyName("target_market")] public string TargetMarket { get; set; } = string.Empty;
    [JsonPropertyName("composite")] public CompositeClipBlock? Composite { get; set; }
}

public sealed class RenderJobRequest
{
    [JsonPropertyName("url")] public string Url { get; set; } = string.Empty;
    [JsonPropertyName("title")] public string Title { get; set; } = string.Empty;
    [JsonPropertyName("youtube_title")] public string YouTubeTitle { get; set; } = string.Empty;
    [JsonPropertyName("youtube_description")] public string YouTubeDescription { get; set; } = string.Empty;
    [JsonPropertyName("day")] public string Day { get; set; } = string.Empty;
    [JsonPropertyName("slot")] public int Slot { get; set; }
    [JsonPropertyName("target_market")] public string TargetMarket { get; set; } = string.Empty;
    [JsonPropertyName("clip")] public ClipperJobClip Clip { get; set; } = new();
    [JsonPropertyName("segments")] public List<CondensedSegment> Segments { get; set; } = [];
    [JsonPropertyName("hero_frame_seconds")] public double? HeroFrameSeconds { get; set; }
    [JsonPropertyName("secondary_frame_seconds")] public double? SecondaryFrameSeconds { get; set; }
    [JsonPropertyName("thumbnail_hook")] public string? ThumbnailHook { get; set; }
    [JsonPropertyName("flow_prompt")] public string? FlowPrompt { get; set; }
    [JsonPropertyName("thumbnail_font")] public string? ThumbnailFont { get; set; }
    [JsonPropertyName("enable_opening_motion")] public bool EnableOpeningMotion { get; set; } = true;
    [JsonPropertyName("enable_cold_open_vo")] public bool EnableColdOpenVo { get; set; } = true;
    [JsonPropertyName("opening_motion_duration_seconds")] public double OpeningMotionDurationSeconds { get; set; } = 3.0;
    [JsonPropertyName("opening_transition_preset")] public string OpeningTransitionPreset { get; set; } = "smoothleft";
    [JsonPropertyName("use_narration")] public bool UseNarration { get; set; }
    [JsonPropertyName("use_google_flow_intro")] public bool UseGoogleFlowIntro { get; set; }
    [JsonPropertyName("google_flow_asset_path")] public string? GoogleFlowAssetPath { get; set; }
    [JsonPropertyName("tts_options")] public TtsOptions TtsOptions { get; set; } = new();
    [JsonPropertyName("use_subtitles")] public bool UseSubtitles { get; set; } = true;
    [JsonPropertyName("preserve_source_aspect_ratio")] public bool PreserveSourceAspectRatio { get; set; }
    [JsonPropertyName("use_four_by_five_content_frame")] public bool UseFourByFiveContentFrame { get; set; }
    [JsonPropertyName("sequence_ratio")] public string SequenceRatio { get; set; } = "9:16";
    [JsonPropertyName("content_area_ratio")] public string ContentAreaRatio { get; set; } = "9:16";
    [JsonPropertyName("caption_style")] public CaptionStyle CaptionStyle { get; set; } = new();
    [JsonPropertyName("thumbnail_hook_style")] public ThumbnailHookStyle ThumbnailHookStyle { get; set; } = new();
    [JsonPropertyName("output_folder")] public string OutputFolder { get; set; } = string.Empty;
    [JsonPropertyName("language")] public string Language { get; set; } = "id";
    [JsonPropertyName("subtitle_source")] public string SubtitleSource { get; set; } = "auto";
    [JsonPropertyName("frame_png_path")] public string FramePngPath { get; set; } = string.Empty;
    [JsonPropertyName("preserve_full_frame")] public bool PreserveFullFrame { get; set; }
    [JsonPropertyName("performance")] public RenderPerformanceOptions Performance { get; set; } = new();
    [JsonPropertyName("progress_file")] public string ProgressFile { get; set; } = string.Empty;
}

public sealed class RenderPerformanceOptions
{
    [JsonPropertyName("encoder_mode")] public string EncoderMode { get; set; } = "auto";
    [JsonPropertyName("parallel_clips")] public int ParallelClips { get; set; } = 0; // 0 = Auto
    [JsonPropertyName("threads_per_render")] public int ThreadsPerRender { get; set; } = 0; // 0 = All CPU cores
    [JsonPropertyName("process_priority")] public string ProcessPriority { get; set; } = "above_normal";
    [JsonPropertyName("cpu_preset")] public string CpuPreset { get; set; } = "ultrafast";

    public int ResolveThreads()
    {
        var cores = Math.Max(1, Environment.ProcessorCount);
        if (ThreadsPerRender < 0)
            return Math.Max(1, (int)Math.Round(cores * Math.Abs(ThreadsPerRender) / 100.0));
        return ThreadsPerRender > 0 ? Math.Clamp(ThreadsPerRender, 1, cores) : cores;
    }

    public int ResolveParallelClips(int totalClips)
    {
        if (totalClips <= 1) return 1;
        var limit = ParallelClips > 0
            ? Math.Clamp(ParallelClips, 1, 4)
            : Math.Clamp(Environment.ProcessorCount / 4, 1, 3);
        return Math.Min(totalClips, limit);
    }

    public System.Diagnostics.ProcessPriorityClass ResolveProcessPriority() =>
        (ProcessPriority ?? "above_normal").Trim().ToLowerInvariant() switch
        {
            "high" => System.Diagnostics.ProcessPriorityClass.High,
            "normal" => System.Diagnostics.ProcessPriorityClass.Normal,
            _ => System.Diagnostics.ProcessPriorityClass.AboveNormal
        };
}

public sealed class TtsOptions
{
    [JsonPropertyName("provider")] public string Provider { get; set; } = "fish";
    [JsonPropertyName("voice")] public string Voice { get; set; } = "budi";
    [JsonPropertyName("rate_percent")] public int RatePercent { get; set; }
    [JsonPropertyName("volume_percent")] public int VolumePercent { get; set; } = 100;
    [JsonPropertyName("original_volume_percent")] public int OriginalVolumePercent { get; set; } = 55;
    [JsonPropertyName("pitch_cents")] public int PitchCents { get; set; }
}

public sealed record NarrationTrack(string FilePath, double StartSeconds);

public sealed class CaptionStyle
{
    public string FontName { get; set; } = "Segoe UI";
    public string FontFilePath { get; set; } = string.Empty;
    public bool FontBold { get; set; } = true;
    public bool FontItalic { get; set; }
    public int FontSize { get; set; } = 100;
    public double LetterSpacing { get; set; }
    public int LineSpacing { get; set; } = 10;
    public string TextColor { get; set; } = "White";
    public string HighlightColor { get; set; } = "Yellow";
    public string HighlightMode { get; set; } = "color";
    public int Outline { get; set; } = 5;
    public bool GlowEnabled { get; set; }
    public bool ShadowEnabled { get; set; }
    public bool HighlightEnabled { get; set; } = true;
    public bool WordByWord { get; set; }
    public int PositionY { get; set; } = 1420;
    public int MaxLines { get; set; } = 2;
    public string TextCase { get; set; } = "sentence";
    public string AnimationPreset { get; set; } = "karaoke";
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
    public int OutlineSize { get; set; } = 12;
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

public sealed class AppSettings
{
    public string OutputFolder { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clipper98");
    public string SubtitleSource { get; set; } = "auto";
    public bool UseShortClipSubtitles { get; set; } = true;
    public List<SubtitleStylePreset> SubtitlePresets { get; set; } = [];
    public string FramePngPath { get; set; } = string.Empty;
    public bool UseNarration { get; set; }
    public string TtsProvider { get; set; } = "fish";
    public string TtsVoice { get; set; } = "budi";
    public string FishApiKey { get; set; } = string.Empty;
    public int TtsRatePercent { get; set; }
    public int TtsVolumePercent { get; set; } = 100;
    public int OriginalVolumePercent { get; set; } = 55;
    public int TtsPitchCents { get; set; }
    public bool NightMode { get; set; }
    public string SequenceRatio { get; set; } = "9:16";
    public string ContentAreaRatio { get; set; } = "9:16";
    public string RenderPerformance { get; set; } = "gpu_auto";
    public bool EnableOpeningMotion { get; set; }
    public bool EnableColdOpenVo { get; set; } = true;
    public double OpeningMotionDurationSeconds { get; set; } = 2.0;
    public string OpeningTransitionPreset { get; set; } = "fade";
    public string SubtitleLanguage { get; set; } = "id";
    public string SelectedSubtitlePreset { get; set; } = "builtin:0";
    public CaptionStyle? SavedCaptionStyle { get; set; }
    public bool UseCondensedSubtitles { get; set; }
    public bool SmartCropEnabled { get; set; } = true;
    public bool UseGoogleFlowIntro { get; set; }
    public string GoogleFlowAssetPath { get; set; } = string.Empty;
    public bool AutoWatchDownloads { get; set; } = true;
    public string ThumbnailFontName { get; set; } = "Anton";
    public ThumbnailHookStyle? ThumbnailHookStyle { get; set; }
    public string YouTubeClientSecretsJson { get; set; } = string.Empty;
    public string LastYouTubeChannelTitle { get; set; } = string.Empty;
    public List<YouTubeUploadItem> YouTubeUploadQueue { get; set; } = [];
    public DateTimeOffset? LastUploadedPublishAt { get; set; }
    public string LastUploadedVideoId { get; set; } = string.Empty;
    public List<string> CustomWeekdaySlots { get; set; } = [];
    public List<string> CustomWeekendSlots { get; set; } = [];
    public List<string> CustomUsPublishSlots { get; set; } = [];
    public List<string> CustomIdPublishSlots { get; set; } = [];
    public int AdditionalSlotIntervalHours { get; set; } = 3;
    public RenderPerformanceOptions Performance { get; set; } = new();
}

public sealed class YouTubeUploadItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _title = string.Empty;
    private string _description = string.Empty;
    private DateTimeOffset? _publishAt;
    private string _uploadStatus = "Queued";

    public string FilePath { get; set; } = string.Empty;
    public string ClipName { get; set; } = string.Empty;
    public string YouTubeVideoId { get; set; } = string.Empty;
    public string OriginalTitle { get; set; } = string.Empty;
    public string OriginalDescription { get; set; } = string.Empty;
    public bool HasEmbeddedMetadata { get; set; }
    public string PublishDay { get; set; } = string.Empty;
    public int PublishSlot { get; set; }
    public string TargetMarket { get; set; } = string.Empty;
    public string MarketLanguage { get; set; } = string.Empty;

    [JsonIgnore]
    public string CategoryDisplay => PublishSlot > 0 && !string.IsNullOrWhiteSpace(PublishDay)
        ? $"{PublishDay}_Slot_{PublishSlot}"
        : string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public string Title
    {
        get => _title;
        set => SetField(ref _title, value);
    }

    public string Description
    {
        get => _description;
        set => SetField(ref _description, value);
    }

    public DateTimeOffset? PublishAt
    {
        get => _publishAt;
        set
        {
            if (SetField(ref _publishAt, value))
                OnPropertyChanged(nameof(PublishAtDisplay));
        }
    }

    public string UploadStatus
    {
        get => _uploadStatus;
        set => SetField(ref _uploadStatus, value);
    }

    [JsonIgnore]
    public string FileName => Path.GetFileName(FilePath);

    [JsonIgnore]
    public int QueueNumber { get; set; }

    [JsonIgnore]
    public string PublishAtDisplay => PublishAt is { } publishAt
        ? $"{publishAt.ToOffset(TimeSpan.FromHours(7)).ToString("ddd, MMM d · HH:mm", CultureInfo.GetCultureInfo("id-ID"))} WIB"
        : "Not scheduled";

    [JsonIgnore]
    public string FileState => File.Exists(FilePath) ? "Found" : "Missing";

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class SubtitleStylePreset
{
    public string Name { get; set; } = string.Empty;
    public CaptionStyle Style { get; set; } = new();
    public ThumbnailHookStyle? ThumbnailHookStyle { get; set; }
}

public sealed class ScanResult
{
    public string Title { get; init; } = string.Empty;
    public double Duration { get; init; }
    public string TranscriptSource { get; init; } = string.Empty;
}

public enum ProgressKind { Stage, Download }

/// <summary>Laporan progres dari backend ke UI. Stage = pesan tahap (masuk log); Download = angka unduhan (hanya status bar).</summary>
public sealed record JobProgress(
    ProgressKind Kind,
    string Message,
    double? Percent = null,
    string? Speed = null,
    string? Eta = null,
    string? Size = null)
{
    public static JobProgress Stage(string message) => new(ProgressKind.Stage, message);
}

public sealed class CompositeDefaultsConfig
{
    [JsonPropertyName("canvas")] public CompositeCanvasConfig Canvas { get; set; } = new();
    [JsonPropertyName("voice_profile")] public CompositeVoiceProfile VoiceProfile { get; set; } = new();
}

public sealed class CompositeClipBlock
{
    [JsonPropertyName("segments")] public List<CompositeSegment> Segments { get; set; } = [];
}

public sealed class CompositeJobManifest
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("mode")] public string Mode { get; set; } = "composite_vo_timeline";
    [JsonPropertyName("canvas")] public CompositeCanvasConfig Canvas { get; set; } = new();
    [JsonPropertyName("voice_profile")] public CompositeVoiceProfile VoiceProfile { get; set; } = new();
    [JsonPropertyName("jobs")] public List<CompositeClipJob> Jobs { get; set; } = [];
}

public sealed class CompositeCanvasConfig
{
    [JsonPropertyName("width")] public int Width { get; set; } = 1080;
    [JsonPropertyName("height")] public int Height { get; set; } = 1920;
    [JsonPropertyName("fps")] public int Fps { get; set; } = 30;
    [JsonPropertyName("bg_blur_sigma")] public double BgBlurSigma { get; set; } = 30;
    [JsonPropertyName("bg_brightness")] public double BgBrightness { get; set; } = -0.18;
}

public sealed class CompositeVoiceProfile
{
    [JsonPropertyName("engine")] public string Engine { get; set; } = "edge-tts";
    [JsonPropertyName("voice_id")] public string VoiceId { get; set; } = "en-US-GuyNeural";
    [JsonPropertyName("rate")] public string Rate { get; set; } = "+5%";
}

public sealed class CompositeClipJob
{
    [JsonPropertyName("clip_id")] public string ClipId { get; set; } = string.Empty;
    [JsonPropertyName("primary_source_id")] public string PrimarySourceId { get; set; } = string.Empty;
    [JsonPropertyName("segments")] public List<CompositeSegment> Segments { get; set; } = [];
}

public sealed class CompositeSegment
{
    [JsonPropertyName("seg_id")] public int SegId { get; set; }
    [JsonPropertyName("role")] public string Role { get; set; } = "body";
    [JsonPropertyName("vo_text")] public string VoText { get; set; } = string.Empty;
    [JsonPropertyName("pattern")] public string Pattern { get; set; } = "center_hero";
    [JsonPropertyName("visual_cue")] public string? VisualCue { get; set; }
    [JsonPropertyName("anchor")] public CompositeClipRef Anchor { get; set; } = new();
    [JsonPropertyName("overlay")] public CompositeClipRef? Overlay { get; set; }
    [JsonPropertyName("badge_text")] public string? BadgeText { get; set; }
    [JsonPropertyName("transition_in")] public string TransitionIn { get; set; } = "hard_cut";
    [JsonPropertyName("sfx")] public string? Sfx { get; set; }
}

public sealed class CompositeClipRef
{
    [JsonPropertyName("source_id")] public string SourceId { get; set; } = string.Empty;
    [JsonPropertyName("start_seconds")] public double StartSeconds { get; set; }
    [JsonPropertyName("end_seconds")] public double EndSeconds { get; set; }
    [JsonPropertyName("scale")] public double Scale { get; set; } = 1.0;
    [JsonPropertyName("role")] public string? Role { get; set; }
}
