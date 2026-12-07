using System.Diagnostics;
using System.Net.Http;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Google.Apis.Upload;
using Google.Apis.YouTube.v3;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfMessageBox = System.Windows.MessageBox;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;

namespace Clipper98;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly HttpClient PreviewHttpClient = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly ClipPipeline _pipeline = new();
    private CancellationTokenSource? _cts;
    private AppSettings _settings = SettingsStore.Load();
    private ScanResult? _scan;
    private ClipperJobManifest? _manifest;
    private string? _manifestPath;
    private readonly List<ClipCandidate> _clips = [];
    private readonly ObservableCollection<YouTubeUploadItem> _uploadItems = [];
    private readonly YouTubeUploadService _youtubeUploader = new();
    private YouTubeService? _youtubeService;
    private CancellationTokenSource? _youtubeCts;
    private YouTubeUploadItem? _selectedUploadItem;
    private CancellationTokenSource? _thumbnailCts;
    private bool _windowReady;
    private bool _updatingClipControls;
    private bool _settingManifestMode;
    private bool _loadingQueueMetadata;
    private bool _updatingSelection;
    private List<SchedulePreviewRow> _pendingSchedulePreview = [];

    private sealed class SchedulePreviewRow(YouTubeUploadItem source, string market, DateTimeOffset publishAt)
    {
        public string FileName => source.FileName;
        public string TargetMarket => market;
        public string CategoryDisplay => source.CategoryDisplay;
        public DateTimeOffset PublishAt { get; } = publishAt;
        public string PublishAtDisplay => $"{TimeZoneInfo.ConvertTime(PublishAt, GetWibTimeZone()):yyyy-MM-dd HH:mm} WIB";
    }

    public MainWindow()
    {
        _settings.YouTubeUploadQueue ??= [];
        ThemeManager.Apply(_settings.NightMode);
        InitializeComponent();
        foreach (var item in _settings.YouTubeUploadQueue)
        {
            item.PropertyChanged += UploadItem_PropertyChanged;
            _uploadItems.Add(item);
        }
        UploadScheduleGrid.ItemsSource = _uploadItems;
        RefreshQueueNumbers();
        PublishDatePicker.SelectedDate = GetWibNow().Date;
        StartDatePicker.SelectedDate = GetWibNow().Date;
        if (_uploadItems.Count > 0) UploadScheduleGrid.SelectedIndex = 0;
        UpdateUploadQueueSummary();
        UpdatePublishSlotsSummary();
        FontBox.ItemsSource = SubtitleFonts.LoadOptions();
        ThumbnailFontBox.ItemsSource = SubtitleFonts.LoadOptions();
        FontBox.SelectedItem = FontBox.Items.OfType<SubtitleFontOption>()
            .FirstOrDefault(option => option.FamilyName.Equals("Segoe UI", StringComparison.OrdinalIgnoreCase))
            ?? FontBox.Items.OfType<SubtitleFontOption>().FirstOrDefault();
        OutputBox.Text = _settings.OutputFolder;
        SetCombo(TtsProviderBox, _settings.TtsProvider);
        SetCombo(SequenceRatioBox, string.IsNullOrWhiteSpace(_settings.SequenceRatio) ? "9:16" : _settings.SequenceRatio);
        SetCombo(ContentAreaRatioBox, string.IsNullOrWhiteSpace(_settings.ContentAreaRatio) ? "9:16" : _settings.ContentAreaRatio);
        if (TtsProviderBox.SelectedItem is null) SetCombo(TtsProviderBox, "fish");
        FishApiKeyBox.Password = _settings.FishApiKey;
        UpdateFishKeyVisibility();
        CondensedNarrationCheckBox.IsChecked = _settings.UseNarration;
        TtsRateSlider.Value = Math.Clamp(_settings.TtsRatePercent, -30, 30);
        TtsVolumeSlider.Value = Math.Clamp(_settings.TtsVolumePercent, 0, 150);
        OriginalVolumeSlider.Value = Math.Clamp(_settings.OriginalVolumePercent, 0, 150);
        TtsPitchSlider.Value = Math.Clamp(_settings.TtsPitchCents, -300, 300);
        UpdateTtsVoiceChoices(_settings.TtsVoice);
        ShortClipSubtitleCheckBox.IsChecked = _settings.UseShortClipSubtitles;
        CondensedSubtitleCheckBox.IsChecked = _settings.UseCondensedSubtitles;
        SmartCropBox.IsChecked = _settings.SmartCropEnabled;
        SetCombo(LanguageBox, _settings.SubtitleLanguage);
        LoadSavedSubtitlePresets(_settings.SelectedSubtitlePreset);
        // Browser selection is now shown in a modal dialog when Connect YouTube is clicked.
        if (_settings.SavedCaptionStyle is not null)
        {
            _updatingClipControls = true;
            ApplyCaptionStyle(_settings.SavedCaptionStyle);
            _updatingClipControls = false;
        }
        SetCombo(OpeningIntroModeBox, "none");
        ThumbnailVoEnabledCheckBox.IsChecked = _settings.EnableColdOpenVo;
        FramePathText.Text = string.IsNullOrWhiteSpace(_settings.FramePngPath) ? "No frame selected" : _settings.FramePngPath;
        Closing += (_, _) =>
        {
            StopDownloadsWatcher();
            SaveEditorAndThumbnailPreferences();
        };
        Loaded += (_, _) =>
        {
            _windowReady = true;
            SaveTtsSettings();
            LoadFramePreview();
            UpdatePreview();
            ScheduleThumbnailPreview();
        };
        WriteLog("Clipper 98 is ready.");
    }

    private void CopyPromptButton_Click(object sender, RoutedEventArgs e)
    {
        var url = _manifest?.Source?.Url ?? string.Empty;
        if (!IsYouTubeUrl(url))
        {
            SetStatus("STATUS: Enter a YouTube URL first.", true);
            return;
        }

        var prompt = BuildSkillPrompt(url);
        System.Windows.Clipboard.SetText(prompt);
        SetStatus(IsCondensedMode
            ? "STATUS: Condense Video prompt copied. Open Gemini, start a new chat, select the /clipper-ringkas skill, and paste the prompt."
            : "STATUS: Short Clips prompt copied. Open Gemini, start a new chat, select the /clipper skill, and paste the prompt.");
        WriteLog(IsCondensedMode ? "Condense Video prompt copied for Gemini." : "Short Clips prompt copied for Gemini.");
    }

    private string BuildSkillPrompt(string url)
    {
        if (IsCondensedMode)
        {
            var seconds = int.TryParse(SelectedText(TargetDurationBox, "0"), out var value) ? value : 0;
            var narration = CondensedNarrationCheckBox.IsChecked == true ? "on" : "off";
            return seconds == 0
                ? $"{url}\ntarget_duration_seconds=0 narration={narration}\nRingkas video ini menjadi satu video utuh lebih pendek dengan membuang bagian yang tidak perlu tanpa mempercepat. Jaga alur visual dan audio. Buat narasi VO yang natural hanya jika diminta, sertakan judul dan deskripsi YouTube dengan minimal 5 hashtag relevan potensi viral, serta tentukan hero_frame_seconds dan thumbnail_hook (2-4 kata ALL CAPS)."
                : $"{url}\ntarget_duration_seconds={seconds} narration={narration}\nRingkas video ini menjadi satu video utuh sekitar {seconds / 60} menit tanpa mempercepat. Jika target merusak alur, pertahankan konteks dan sarankan durasi lebih panjang. Buat narasi VO yang natural hanya jika diminta, sertakan judul dan deskripsi YouTube dengan minimal 5 hashtag relevan potensi viral, serta tentukan hero_frame_seconds dan thumbnail_hook (2-4 kata ALL CAPS).";
        }

        return $"{url}\nrequested_candidate_count=5";
    }

    private bool IsCondensedMode => SelectedText(ProcessingModeBox, "short_clips") == "condense";

    private void ProcessingModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ShortClipOptionsPanel is null || CondensedOptionsPanel is null) return;
        if (!_settingManifestMode && _manifest is not null)
        {
            var loadedMode = _manifest.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase) ? "condense" : "short_clips";
            if (!string.Equals(SelectedText(ProcessingModeBox, "short_clips"), loadedMode, StringComparison.Ordinal))
            {
                SaveManifestEdits();
                _manifest = null;
                _manifestPath = null;
                _clips.Clear();
                ClipList.ItemsSource = null;
                UpdateSelectAllCheckBoxState();
                _scan = null;
                RenderButton.IsEnabled = false;
            }
        }
        var condensed = IsCondensedMode;
        ShortClipOptionsPanel.Visibility = Visibility.Collapsed;
        CondensedOptionsPanel.Visibility = condensed ? Visibility.Visible : Visibility.Collapsed;
        ClipListGroupBox.Header = condensed ? "CONDENSED VIDEO" : "CLIP CANDIDATES";
        UpdateModeDependentControls();
        UpdatePreview();
    }

    private void CondensedSubtitle_Changed(object sender, RoutedEventArgs e)
    {
        if (LanguageBox is null) return;
        _settings.UseCondensedSubtitles = CondensedSubtitleCheckBox.IsChecked == true;
        if (_windowReady) SettingsStore.Save(_settings);
        UpdateModeDependentControls();
        UpdatePreview();
    }

    private void SubtitleLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_windowReady || LanguageBox is null) return;
        _settings.SubtitleLanguage = SelectedText(LanguageBox, "id");
        SettingsStore.Save(_settings);
    }

    private void ThumbnailOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_windowReady) return;
        SaveEditorAndThumbnailPreferences();
    }

    private void SaveEditorAndThumbnailPreferences()
    {
        if (!_windowReady) return;
        _settings.SubtitleLanguage = SelectedText(LanguageBox, "id");
        _settings.SelectedSubtitlePreset = (PresetBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "builtin:0";
        _settings.SavedCaptionStyle = CopyStyle(ReadStyle());
        _settings.UseShortClipSubtitles = ShortClipSubtitleCheckBox?.IsChecked == true;
        _settings.UseCondensedSubtitles = CondensedSubtitleCheckBox?.IsChecked == true;
        _settings.SmartCropEnabled = SmartCropBox?.IsChecked == true;
        _settings.UseGoogleFlowIntro = false;
        _settings.EnableOpeningMotion = false;
        _settings.EnableColdOpenVo = ThumbnailVoEnabledCheckBox?.IsChecked == true;
        _settings.GoogleFlowAssetPath = string.Empty;
        SettingsStore.Save(_settings);
    }

    private void OpeningIntroMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_windowReady) return;
        var mode = SelectedText(OpeningIntroModeBox, "none");
        var isMotion = string.Equals(mode, "motion", StringComparison.OrdinalIgnoreCase);
        var isFlow = string.Equals(mode, "flow", StringComparison.OrdinalIgnoreCase);
        if (ClipList.SelectedItem is ClipCandidate clip)
            clip.EnableOpeningMotion = isMotion;
        _settings.UseGoogleFlowIntro = isFlow;
        _settings.EnableOpeningMotion = isMotion;
        SettingsStore.Save(_settings);
    }

    private void ShortClipSubtitle_Changed(object sender, RoutedEventArgs e)
    {
        if (LanguageBox is null) return;
        _settings.UseShortClipSubtitles = ShortClipSubtitleCheckBox.IsChecked == true;
        if (_windowReady) SettingsStore.Save(_settings);
        UpdateModeDependentControls();
        UpdatePreview();
    }

    private void CondensedAspect_Changed(object sender, SelectionChangedEventArgs e) => UpdateModeDependentControls();

    private void UpdateModeDependentControls()
    {
        if (SubtitleSettingsPanel is null) return;
        var condensed = IsCondensedMode;
        var useSubtitles = condensed
            ? CondensedSubtitleCheckBox.IsChecked == true
            : ShortClipSubtitleCheckBox.IsChecked == true;
        ShortClipSubtitleCheckBox.Visibility = condensed ? Visibility.Collapsed : Visibility.Visible;
        ShortClipSubtitleCheckBox.IsEnabled = _cts is null && !condensed;
        CondensedSubtitleCheckBox.Visibility = condensed ? Visibility.Visible : Visibility.Collapsed;
        CondensedSubtitleCheckBox.IsEnabled = _cts is null && condensed;
        SubtitleSettingsPanel.IsEnabled = _cts is null && useSubtitles;
        LanguageBox.IsEnabled = _cts is null && useSubtitles;
        var portraitOutput = condensed && SelectedText(CondensedAspectBox, "source") == "portrait";
        FramingHeaderText.Text = condensed ? "CONDENSED VIDEO FRAMING" : "SELECTED CLIP FRAMING";
        SmartCropBox.ToolTip = portraitOutput
            ? "On: the main 4:5 area follows the face. Off: the 4:5 area stays centered. Output remains 9:16 with a blurred background."
            : "On: the 9:16 crop follows the main face. Off: show the full video frame over a blurred background.";
        SmartCropHelpText.Text = portraitOutput
            ? "The video uses a centered 4:5 crop inside the 9:16 canvas, with a blurred background above and below. If no face is detected, the full image fills the 4:5 area."
            : "If Smart Crop cannot detect a face for at least two seconds, the preview temporarily shows the full video over a blurred background.";
        SmartCropBox.IsEnabled = _cts is null && (!condensed || portraitOutput);
        FrameUploadButton.IsEnabled = _cts is null && !condensed;
        FrameRemoveButton.IsEnabled = _cts is null && !condensed;
        CondensedNarrationCheckBox.IsEnabled = _cts is null && condensed;
        NarrationSettingsPanel.IsEnabled = _cts is null;
        NarrationSettingsExpander.IsEnabled = _cts is null;
    }

    private void FramingRatio_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_windowReady) return;
        _settings.SequenceRatio = SelectedText(SequenceRatioBox, "9:16");
        _settings.ContentAreaRatio = SelectedText(ContentAreaRatioBox, "9:16");
        SettingsStore.Save(_settings);
        UpdatePreview();
    }

    private void NarrationEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (CondensedNarrationCheckBox is null) return;
        _settings.UseNarration = CondensedNarrationCheckBox.IsChecked == true;
        if (_windowReady) SettingsStore.Save(_settings);
        UpdateModeDependentControls();
    }

    private void TtsProvider_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TtsVoiceBox is null) return;
        var previousVoice = _settings.TtsVoice;
        _settings.TtsProvider = SelectedText(TtsProviderBox, "fish");
        UpdateTtsVoiceChoices(previousVoice);
        UpdateFishKeyVisibility();
        if (_windowReady) SettingsStore.Save(_settings);
    }

    private void UpdateTtsVoiceChoices(string preferredVoice)
    {
        if (TtsVoiceBox is null) return;
        var provider = SelectedText(TtsProviderBox, _settings.TtsProvider);
        var voices = provider == "edge"
            ? new (string Label, string Id)[]
            {
                ("Gadis · Indonesia", "id-ID-GadisNeural"),
                ("Ardi · Indonesia", "id-ID-ArdiNeural"),
                ("EDGE-TTS-US-GUY · US English", "en-US-GuyNeural")
            }
            : provider == "fish"
            ? new (string Label, string Id)[]
            {
                ("Budi · Indonesia", "budi"),
                ("FISH-US-MALE · US English (Deep Male)", "FISH-US-MALE")
            }
            : new (string Label, string Id)[] { ("Budi · Indonesia", "budi") };

        TtsVoiceBox.Items.Clear();
        foreach (var voice in voices)
            TtsVoiceBox.Items.Add(new ComboBoxItem { Content = voice.Label, Tag = voice.Id });
        SetCombo(TtsVoiceBox, preferredVoice);
        if (TtsVoiceBox.SelectedItem is null && TtsVoiceBox.Items.Count > 0)
            TtsVoiceBox.SelectedIndex = 0;
        _settings.TtsVoice = SelectedText(TtsVoiceBox, voices[0].Id);
    }

    private void TtsControl_Changed(object sender, SelectionChangedEventArgs e) => SaveTtsSettings();
    private void TtsControl_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => SaveTtsSettings();

    private void FishApiKey_Changed(object sender, RoutedEventArgs e)
    {
        if (!_windowReady || FishApiKeyBox is null) return;
        _settings.FishApiKey = FishApiKeyBox.Password.Trim();
        SettingsStore.Save(_settings);
    }

    private void UpdateFishKeyVisibility()
    {
        var isFish = SelectedText(TtsProviderBox, "fish") == "fish";
        FishApiKeyLabel.Visibility = isFish ? Visibility.Visible : Visibility.Collapsed;
        FishApiKeyBox.Visibility = isFish ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SaveTtsSettings()
    {
        if (!_windowReady || TtsProviderBox is null || TtsVoiceBox is null
            || TtsRateSlider is null || TtsVolumeSlider is null || OriginalVolumeSlider is null || TtsPitchSlider is null
            || TtsRateLabel is null || TtsVolumeLabel is null || OriginalVolumeLabel is null || TtsPitchLabel is null) return;
        _settings.TtsProvider = SelectedText(TtsProviderBox, "fish");
        _settings.TtsVoice = SelectedText(TtsVoiceBox, "budi");
        _settings.TtsRatePercent = (int)TtsRateSlider.Value;
        _settings.TtsVolumePercent = (int)TtsVolumeSlider.Value;
        _settings.OriginalVolumePercent = (int)OriginalVolumeSlider.Value;
        _settings.TtsPitchCents = (int)TtsPitchSlider.Value;
        TtsRateLabel.Text = _settings.TtsRatePercent == 0 ? "Normal" : $"{_settings.TtsRatePercent:+#;-#;0}%";
        TtsVolumeLabel.Text = $"{_settings.TtsVolumePercent}%";
        OriginalVolumeLabel.Text = $"{_settings.OriginalVolumePercent}%";
        TtsPitchLabel.Text = _settings.TtsPitchCents == 0
            ? "Normal"
            : $"{_settings.TtsPitchCents / 100.0:+0.##;-0.##} semiton";
        if (_windowReady) SettingsStore.Save(_settings);
    }

    private void ImportScriptButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Select Clipper manifest(s) from Gemini (multi-select up to 50 clips)",
            Filter = "Clipper Python manifest (*.py)|*.py|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ToggleBusy(true);
            var loaded = ClipperJobScript.Load(dialog.FileNames[0]);
            for (var batchIdx = 1; batchIdx < dialog.FileNames.Length; batchIdx++)
            {
                var next = ClipperJobScript.Load(dialog.FileNames[batchIdx]);
                ClipperJobScript.Merge(loaded.Manifest, loaded.Clips, next.Manifest, next.Clips, batchIdx + 1);
            }
            if (loaded.Warning is not null
                && WpfMessageBox.Show(this, loaded.Warning, "Manifest terpotong", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var slotWarning = GetSlotCompatibilityWarning(loaded.Manifest, loaded.Clips);
            if (slotWarning is not null)
                WpfMessageBox.Show(this, slotWarning, "Publishing slots", MessageBoxButton.OK, MessageBoxImage.Warning);

            ClipList.ItemsSource = null;
            _clips.Clear();
            _scan = null;
            _manifest = null;
            _manifestPath = null;
            _settingManifestMode = true;
            _manifest = loaded.Manifest;
            _manifestPath = dialog.FileName;
            _clips.AddRange(loaded.Clips);
            var uiMode = loaded.Manifest.Mode.Equals("multi_source_daily", StringComparison.OrdinalIgnoreCase)
                ? "short_clips"
                : loaded.Manifest.Mode;
            ProcessingModeBox.SelectedItem = ProcessingModeBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), uiMode, StringComparison.OrdinalIgnoreCase));
            _settingManifestMode = false;
            if (loaded.Manifest.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase))
            {
                TargetDurationBox.SelectedItem = TargetDurationBox.Items.OfType<ComboBoxItem>()
                    .FirstOrDefault(item => item.Tag?.ToString() == loaded.Manifest.TargetDurationSeconds.ToString())
                    ?? TargetDurationBox.Items.OfType<ComboBoxItem>().FirstOrDefault();
            }
            _scan = new ScanResult
            {
                Title = string.IsNullOrWhiteSpace(loaded.Manifest.Source.Title) ? "YouTube video" : loaded.Manifest.Source.Title,
                Duration = loaded.Manifest.Source.DurationSeconds ?? 0,
                TranscriptSource = "Gemini"
            };
            ClipList.ItemsSource = _clips;
            UpdateSelectAllCheckBoxState();
            if (_clips.Count > 0) ClipList.SelectedIndex = 0;
            WorkProgress.IsIndeterminate = false;
            WorkProgress.Value = 100;
            SetStatus(loaded.Manifest.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase)
                ? $"STATUS: condensed video loaded; {_clips[0].KeptSegments.Count} segments will be joined."
                : $"STATUS: {_clips.Count} candidates loaded.");
            WriteLog($"Manifest loaded: {dialog.FileName}");
        }
        catch (Exception ex)
        {
            SetStatus("STATUS: The Gemini manifest could not be loaded.", true);
            WriteLog("ERROR: " + ex.Message);
            WpfMessageBox.Show(ex.Message, "Import Gemini manifest", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            ToggleBusy(false);
        }
    }

    private void ClipSelection_Click(object sender, RoutedEventArgs e)
    {
        SaveManifestEdits();
        UpdateSelectAllCheckBoxState();
    }

    private void SelectAllClips_Click(object sender, RoutedEventArgs e)
    {
        var isChecked = SelectAllClipsCheckBox.IsChecked == true;
        foreach (var clip in _clips)
        {
            clip.IsSelected = isChecked;
        }
        ClipList.Items.Refresh();
        SaveManifestEdits();
        UpdateSelectAllCheckBoxState();
    }

    private void UpdateSelectAllCheckBoxState()
    {
        if (SelectAllClipsCheckBox is null) return;
        if (_clips.Count == 0)
        {
            SelectAllClipsCheckBox.IsChecked = false;
            if (CandidatesCountText is not null) CandidatesCountText.Text = "0 clips";
            return;
        }
        var selectedCount = _clips.Count(c => c.IsSelected);
        SelectAllClipsCheckBox.IsChecked = selectedCount == _clips.Count ? true : (selectedCount == 0 ? false : null);
        if (CandidatesCountText is not null)
            CandidatesCountText.Text = $"{selectedCount}/{_clips.Count} selected";
    }

    private readonly ClipRenderCache _renderCache = new();

    private async void PrepareCacheButton_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is null || !_clips.Any(c => c.IsSelected))
        {
            SetStatus("STATUS: Select at least one candidate before preparing cache.", true);
            return;
        }

        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            ToggleBusy(true);
            ValidateCustomColors();
            CommitUploadMetadata();
            SaveManifestEdits();

            var selected = _clips.Where(c => c.IsSelected).ToList();
            var fallbackUrl = UrlBox.Text.Trim();
            var isCompositeMode = string.Equals(SelectedText(OpeningIntroModeBox, "none"), "composite", StringComparison.OrdinalIgnoreCase);
            var includeIntroSub = CompositeIntroSubtitleCheckBox?.IsChecked == true;
            CompositeJobManifest? activeCompositeManifest = null;
            Dictionary<string, string>? compositeSourcePaths = null;
            Dictionary<string, double>? compositeSourceOffsets = null;
            if (isCompositeMode)
            {
                var jobsWithComposite = selected
                    .Where(c => c.Composite?.Segments is { Count: > 0 })
                    .Select(c => new CompositeClipJob
                    {
                        ClipId = c.Name,
                        PrimarySourceId = c.SourceId,
                        Segments = c.Composite!.Segments
                    })
                    .ToList();
                if (jobsWithComposite.Count > 0)
                {
                    activeCompositeManifest = new CompositeJobManifest
                    {
                        Canvas = _manifest?.CompositeDefaults?.Canvas ?? new CompositeCanvasConfig(),
                        VoiceProfile = _manifest?.CompositeDefaults?.VoiceProfile ?? new CompositeVoiceProfile(),
                        Jobs = jobsWithComposite
                    };
                    (compositeSourcePaths, compositeSourceOffsets) = await PrepareCompositeSourcesAsync(
                        activeCompositeManifest, fallbackUrl, p => OnRenderProgress(p, 0, selected.Count), cts.Token);
                }
            }
            var isCondensed = _manifest?.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase) == true;
            var preserveSourceAspect = isCondensed && SelectedText(CondensedAspectBox, "source") == "source";
            var useFourByFiveFrame = isCondensed && !preserveSourceAspect;
            var hookStyle = ReadThumbnailHookStyle();

            WorkProgress.IsIndeterminate = false;
            WorkProgress.Value = 0;

            for (var i = 0; i < selected.Count; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var clip = selected[i];
                var clipUrl = string.IsNullOrWhiteSpace(clip.SourceUrl) ? fallbackUrl : clip.SourceUrl;
                var hookText = !string.IsNullOrWhiteSpace(clip.ThumbnailHook)
                    ? clip.ThumbnailHook
                    : (!string.IsNullOrWhiteSpace(clip.Hook) ? clip.Hook : "KLIP TERBAIK");

                SetStatus($"STATUS: Preparing & caching clip {i + 1}/{selected.Count}: {clip.Name}...");
                WorkProgress.IsIndeterminate = true;

                var progress = new Progress<JobProgress>(p => OnRenderProgress(p, i, selected.Count));
                var previewClip = new ClipCandidate
                {
                    Name = clip.Name,
                    Start = clip.Start,
                    End = clip.End,
                    HeroFrameSeconds = clip.HeroFrameSeconds,
                    SecondaryFrameSeconds = clip.SecondaryFrameSeconds,
                    ThumbnailHook = hookText,
                    ThumbnailFontName = hookStyle.FontName,
                    EnableOpeningMotion = clip.EnableOpeningMotion,
                    OpeningMotionDurationSeconds = clip.OpeningMotionDurationSeconds,
                    PreserveFullFrame = clip.PreserveFullFrame,
                    KeptSegments = clip.KeptSegments
                };

                var frameBytes = await _pipeline.ExtractRawHeroFrameAsync(
                    clipUrl, previewClip, progress, cts.Token);

                var stagedHeroPath = _renderCache.GetStagedHeroFramePath(clipUrl, clip.Name, clip.Start, clip.End);
                Directory.CreateDirectory(Path.GetDirectoryName(stagedHeroPath)!);
                await File.WriteAllBytesAsync(stagedHeroPath, frameBytes, cts.Token);

                WorkProgress.IsIndeterminate = false;
                WorkProgress.Value = (i + 1) * 100.0 / selected.Count;
                WriteLog($"Cached clip ({i + 1}/{selected.Count}): {clip.Name} -> {stagedHeroPath}");
            }

            SyncFlowManifestFromEditor();
            SetStatus($"STATUS: Cached {selected.Count} clip(s). Switch to Thumbnail Generator tab to render final MP4.");
            WriteLog($"Cache preparation complete for {selected.Count} clip(s). No final MP4 rendered yet.");
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SetStatus("STATUS: Cache preparation canceled.", true);
            WriteLog("Cache preparation canceled.");
        }
        catch (Exception ex)
        {
            SetStatus("STATUS: Cache preparation failed.", true);
            WriteLog("ERROR: " + ex.Message);
            WpfMessageBox.Show(ex.Message, "Prepare Cache", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _cts = null;
            WorkProgress.IsIndeterminate = false;
            ToggleBusy(false);
        }
    }

    private void DeletePresetButton_Click(object sender, RoutedEventArgs e) => DeleteSubtitlePresetButton_Click(sender, e);
    private void SavePresetButton_Click(object sender, RoutedEventArgs e) => SaveSubtitlePresetButton_Click(sender, e);
    private void RenderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            CancelButton_Click(sender, e);
            return;
        }
        FlowRenderVideoButton_Click(sender, e);
    }

    private async void FlowRenderVideoButton_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is null || !_clips.Any(c => c.IsSelected))
        {
            FlowStatusText.Text = "Tidak ada klip terpilih. Siapkan manifest/klip di Tab Editor terlebih dahulu.";
            SetStatus("STATUS: Select at least one clip before rendering final video.", true);
            return;
        }

        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            ToggleBusy(true);
            ValidateCustomColors();
            CommitUploadMetadata();
            SaveManifestEdits();

            var scan = _scan;
            var selected = _clips.Where(c => c.IsSelected).ToList();
            var url = _manifest?.Source?.Url ?? string.Empty;
            var language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "id";
            var isCondensed = _manifest?.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase) == true;
            var useSubtitles = isCondensed
                ? CondensedSubtitleCheckBox.IsChecked == true
                : ShortClipSubtitleCheckBox.IsChecked == true;
            var useNarration = isCondensed && CondensedNarrationCheckBox.IsChecked == true;
            if (useNarration && selected.Any(clip => clip.KeptSegments.Count == 0
                    || clip.KeptSegments.Any(segment => string.IsNullOrWhiteSpace(segment.Narration))))
                throw new InvalidOperationException("The manifest does not include narration for every segment. Copy the Gemini prompt again with narration enabled, then import the updated manifest.");
            var subtitleSource = "whisper";
            var preserveSourceAspect = isCondensed && SelectedText(CondensedAspectBox, "source") == "source";
            var useFourByFiveFrame = isCondensed && !preserveSourceAspect;
            var framePath = isCondensed ? string.Empty : _settings.FramePngPath;
            var ttsOptions = ReadTtsOptions();
            if (!string.IsNullOrWhiteSpace(framePath) && !File.Exists(framePath))
                throw new FileNotFoundException("The selected PNG frame could not be found. Select it again or clear it from the panel.", framePath);

            var outputFolder = OutputBox.Text;
            var style = ReadStyle();
            var useThumbnail = FlowUseThumbnailCheckBox?.IsChecked != false;
            var enableOpeningMotion = false;
            var enableThumbnailVo = ThumbnailVoEnabledCheckBox?.IsChecked == true;
            var thumbnailStyle = ReadThumbnailHookStyle();
            thumbnailStyle.HookEnabled = useThumbnail && thumbnailStyle.HookEnabled;

            var performance = _settings.Performance ?? new RenderPerformanceOptions();
            var maxParallel = performance.ResolveParallelClips(selected.Count);
            WorkProgress.IsIndeterminate = false;
            WorkProgress.Value = 0;
            var batchStarted = DateTime.Now;
            var completedCount = 0;

            SetStatus(maxParallel > 1
                ? $"STATUS: Rendering {selected.Count} final MP4 clips in parallel ({maxParallel} workers, Thumbnail/Hook: {(useThumbnail ? "ON" : "OFF")})..."
                : $"STATUS: Rendering final MP4 clip 1/{selected.Count}: {selected[0].Name} (Thumbnail/Hook: {(useThumbnail ? "ON" : "OFF")}).");
            FlowStatusText.Text = $"Merender {selected.Count} video final ke {outputFolder}...";
            WorkProgress.IsIndeterminate = true;

            var fallbackUrl = UrlBox.Text.Trim();
            var isCompositeMode = string.Equals(SelectedText(OpeningIntroModeBox, "none"), "composite", StringComparison.OrdinalIgnoreCase);
            var includeIntroSub = CompositeIntroSubtitleCheckBox?.IsChecked == true;
            CompositeJobManifest? activeCompositeManifest = null;
            Dictionary<string, string>? compositeSourcePaths = null;
            Dictionary<string, double>? compositeSourceOffsets = null;
            if (isCompositeMode)
            {
                var jobsWithComposite = selected
                    .Where(c => c.Composite?.Segments is { Count: > 0 })
                    .Select(c => new CompositeClipJob
                    {
                        ClipId = c.Name,
                        PrimarySourceId = c.SourceId,
                        Segments = c.Composite!.Segments
                    })
                    .ToList();
                if (jobsWithComposite.Count > 0)
                {
                    activeCompositeManifest = new CompositeJobManifest
                    {
                        Canvas = _manifest?.CompositeDefaults?.Canvas ?? new CompositeCanvasConfig(),
                        VoiceProfile = _manifest?.CompositeDefaults?.VoiceProfile ?? new CompositeVoiceProfile(),
                        Jobs = jobsWithComposite
                    };
                    (compositeSourcePaths, compositeSourceOffsets) = await PrepareCompositeSourcesAsync(
                        activeCompositeManifest, fallbackUrl, p => OnRenderProgress(p, 0, selected.Count), cts.Token);
                }
            }

            using var gate = new SemaphoreSlim(maxParallel, maxParallel);
            var tasks = selected.Select(async (clip, index) =>
            {
                await gate.WaitAsync(cts.Token);
                try
                {
                    var clipUrl = string.IsNullOrWhiteSpace(clip.SourceUrl) ? fallbackUrl : clip.SourceUrl;
                    var clipScan = string.IsNullOrWhiteSpace(clip.SourceTitle)
                        ? scan
                        : new ScanResult
                        {
                            Title = clip.SourceTitle,
                            Duration = clip.SourceDurationSeconds ?? 0,
                            TranscriptSource = scan.TranscriptSource
                        };

                    var renderClip = new ClipCandidate
                    {
                        Name = clip.Name,
                        Start = clip.Start,
                        End = clip.End,
                        HeroFrameSeconds = clip.HeroFrameSeconds,
                        SecondaryFrameSeconds = clip.SecondaryFrameSeconds,
                        ThumbnailHook = useThumbnail ? clip.ThumbnailHook : string.Empty,
                        ThumbnailFontName = clip.ThumbnailFontName,
                        EnableOpeningMotion = useThumbnail && (clip.EnableOpeningMotion || enableOpeningMotion),
                        EnableColdOpenVo = enableThumbnailVo,
                        OpeningMotionDurationSeconds = clip.OpeningMotionDurationSeconds,
                        OpeningTransitionPreset = clip.OpeningTransitionPreset,
                        PreserveFullFrame = clip.PreserveFullFrame,
                        IsSelected = clip.IsSelected,
                        Hook = clip.Hook,
                        Reason = clip.Reason,
                        Caption = clip.Caption,
                        Hashtags = clip.Hashtags,
                        YouTubeTitle = clip.YouTubeTitle,
                        YouTubeDescription = clip.YouTubeDescription,
                        TargetMarket = clip.TargetMarket,
                        MarketLanguage = clip.MarketLanguage,
                        PublishDay = clip.PublishDay,
                        PublishSlot = clip.PublishSlot,
                        SourceUrl = clip.SourceUrl,
                        SourceTitle = clip.SourceTitle,
                        SourceDurationSeconds = clip.SourceDurationSeconds,
                        KeptSegments = clip.KeptSegments
                    };

                    var progress = new Progress<JobProgress>(p => OnRenderProgress(p, index, selected.Count));
                    var compositeJob = activeCompositeManifest?.Jobs.FirstOrDefault(j => string.Equals(j.ClipId, clip.Name, StringComparison.OrdinalIgnoreCase));
                    if (compositeJob is not null)
                        renderClip.Hook = string.Empty; // Priority: use composite.segments VO instead of hook
                    var clipUseSubtitles = compositeJob is not null && includeIntroSub ? false : useSubtitles;
                    var file = await RenderViaCliAsync(clipUrl, clipScan, renderClip, style, thumbnailStyle, outputFolder, language, subtitleSource,
                        framePath, clipUseSubtitles, preserveSourceAspect, useFourByFiveFrame, useNarration, ttsOptions, performance, progress, cts.Token);
                    if (compositeJob is not null && activeCompositeManifest is not null && compositeSourcePaths is not null && compositeSourceOffsets is not null)
                    {
                        await ApplyCompositeIntroAsync(
                            file, compositeJob, activeCompositeManifest, compositeSourcePaths, compositeSourceOffsets,
                            ttsOptions, includeIntroSub && useSubtitles, language, style, performance, progress, cts.Token, renderClip.EnableColdOpenVo);
                    }
                    var done = Interlocked.Increment(ref completedCount);
                    await Dispatcher.InvokeAsync(() =>
                    {
                        WorkProgress.IsIndeterminate = false;
                        WorkProgress.Value = done * 100.0 / selected.Count;
                        AddRenderedClipToUploadQueue(file, clip);
                        _flowLastOutputPath = file;
                        FlowOpenOutputButton.IsEnabled = true;
                        WriteLog($"Completed ({done}/{selected.Count}): {file}");
                        if (done < selected.Count)
                        {
                            var eta = TimeSpan.FromSeconds((DateTime.Now - batchStarted).TotalSeconds / done * (selected.Count - done));
                            SetStatus($"STATUS: Completed {done}/{selected.Count} clips. Estimated batch time remaining: {eta:mm\\:ss}.");
                        }
                    });
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks);
            SyncFlowManifestFromEditor();
            SetStatus(isCondensed
                ? "STATUS: Condensed video created and added to the YouTube queue."
                : $"STATUS: Created {selected.Count} clips and added them to the YouTube queue.");
            FlowStatusText.Text = $"Selesai merender {selected.Count} video final ke {outputFolder}.";
            WpfMessageBox.Show(isCondensed
                ? $"Condensed video created.\n\n{OutputBox.Text}"
                : $"Created {selected.Count} clips.\n\n{OutputBox.Text}", "Clipper 98", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            SetStatus("STATUS: Rendering canceled.", true);
            FlowStatusText.Text = "Render video final dibatalkan.";
            WriteLog("Rendering canceled.");
        }
        catch (Exception ex)
        {
            SetStatus("STATUS: Rendering failed.", true);
            FlowStatusText.Text = $"ERROR render: {ex.Message}";
            WriteLog("ERROR: " + ex.Message);
            WpfMessageBox.Show(ex.Message, "Clipper 98", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _cts = null;
            WorkProgress.IsIndeterminate = false;
            ToggleBusy(false);
        }
    }

    private void OnRenderProgress(JobProgress p, int index, int total)
    {
        if (p.Kind == ProgressKind.Download)
        {
            var parts = new List<string>();
            if (p.Percent is { } percent) parts.Add($"{percent:0}%");
            if (!string.IsNullOrWhiteSpace(p.Size)) parts.Add(p.Size);
            if (!string.IsNullOrWhiteSpace(p.Speed)) parts.Add(p.Speed);
            if (!string.IsNullOrWhiteSpace(p.Eta)) parts.Add("remaining " + p.Eta);

            if (p.Percent is { } value)
            {
                WorkProgress.IsIndeterminate = false;
                WorkProgress.Value = Math.Clamp((index + value / 100.0) / total * 100.0, 0, 100);
            }
            else
            {
                WorkProgress.IsIndeterminate = true; // percentage unavailable; keep the estimate indeterminate
            }
            var transfer = _manifest?.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase) == true
                ? p.Message
                : $"Downloading clip {index + 1}/{total}";
            SetStatus($"STATUS: {transfer}: {(parts.Count > 0 ? string.Join(" · ", parts) : "in progress")}");
            return;
        }

        WriteLog(p.Message);
        SetStatus($"STATUS: {p.Message} ({index + 1}/{total})");
        WorkProgress.IsIndeterminate = true;
    }

    private async Task<string> RenderViaCliAsync(
        string url, ScanResult scan, ClipCandidate clip, CaptionStyle style, ThumbnailHookStyle thumbnailStyle, string outputFolder,
        string language, string subtitleSource, string framePath, bool useSubtitles, bool preserveSourceAspect,
        bool useFourByFiveFrame, bool useNarration, TtsOptions ttsOptions, RenderPerformanceOptions performance,
        IProgress<JobProgress> progress, CancellationToken ct)
    {
        var engine = Path.Combine(AppContext.BaseDirectory, "Clipper98.exe");
        if (!File.Exists(engine))
            throw new InvalidOperationException("Clipper98.exe was not found in the application folder.");

        var jobRoot = Path.Combine(Path.GetTempPath(), "Clipper98", "cli-jobs", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(jobRoot);
        using var activeLock = TempCacheService.AcquireActiveLock(jobRoot);
        var jobPath = Path.Combine(jobRoot, "render-job.json");
        var progressPath = Path.Combine(jobRoot, "progress.jsonl");
        var request = new RenderJobRequest
        {
            Url = url,
            Title = scan.Title,
            YouTubeTitle = clip.YouTubeTitle,
            YouTubeDescription = clip.YouTubeDescription,
            TargetMarket = clip.TargetMarket,
            Day = clip.PublishDay,
            Slot = clip.PublishSlot,
            Clip = new ClipperJobClip
            {
                Id = clip.Name,
                StartSeconds = clip.Start,
                EndSeconds = clip.End,
                HeroFrameSeconds = clip.HeroFrameSeconds,
                ThumbnailHook = clip.ThumbnailHook,
                ThumbnailFont = clip.ThumbnailFontName,
                OpeningMotionDurationSeconds = clip.OpeningMotionDurationSeconds,
                Selected = true,
                Hook = clip.Hook,
                Reason = clip.Reason,
                Caption = clip.Caption,
                Hashtags = clip.Hashtags.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            },
            Segments = clip.KeptSegments,
            HeroFrameSeconds = clip.HeroFrameSeconds,
            ThumbnailHook = clip.ThumbnailHook,
            ThumbnailFont = clip.ThumbnailFontName,
            EnableOpeningMotion = clip.EnableOpeningMotion,
            EnableColdOpenVo = clip.EnableColdOpenVo,
            OpeningMotionDurationSeconds = clip.OpeningMotionDurationSeconds,
            OpeningTransitionPreset = clip.OpeningTransitionPreset,
            UseSubtitles = useSubtitles,
            UseNarration = useNarration,
            UseGoogleFlowIntro = false,
            GoogleFlowAssetPath = null,
            TtsOptions = ttsOptions,
            PreserveSourceAspectRatio = preserveSourceAspect,
            UseFourByFiveContentFrame = useFourByFiveFrame,
            SequenceRatio = SelectedText(SequenceRatioBox, "9:16"),
            ContentAreaRatio = SelectedText(ContentAreaRatioBox, "9:16"),
            CaptionStyle = style,
            ThumbnailHookStyle = thumbnailStyle,
            OutputFolder = outputFolder,
            Language = language,
            SubtitleSource = subtitleSource,
            FramePngPath = framePath,
            PreserveFullFrame = clip.PreserveFullFrame,
            Performance = performance,
            ProgressFile = progressPath
        };
        long progressReadPosition = 0;
        string? outputPath = null;
        string? errorMessage = null;
        try
        {
            await File.WriteAllTextAsync(jobPath, System.Text.Json.JsonSerializer.Serialize(request), ct);
            var processTask = ProcessRunner.RunAsync(engine, ["--render-cli", jobPath], jobRoot, cancellationToken: ct, priority: performance.ResolveProcessPriority());
            while (!processTask.IsCompleted)
            {
                ReadProgressLines();
                await Task.Delay(250, ct);
            }
            var result = await processTask;
            ReadProgressLines();
            if (result.ExitCode != 0)
                throw new InvalidOperationException(errorMessage ?? result.Tail() ?? "Rendering failed.");
            if (string.IsNullOrWhiteSpace(outputPath) || !File.Exists(outputPath))
                throw new InvalidOperationException("Rendering finished, but the output file could not be found.");
            return outputPath;
        }
        finally
        {
            try { if (Directory.Exists(jobRoot)) Directory.Delete(jobRoot, true); } catch { }
        }

        void ReadProgressLines()
        {
            try
            {
                if (!File.Exists(progressPath)) return;

                using var stream = new FileStream(
                    progressPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (progressReadPosition > stream.Length)
                    progressReadPosition = 0;

                stream.Position = progressReadPosition;
                var remaining = stream.Length - progressReadPosition;
                if (remaining <= 0) return;
                if (remaining > int.MaxValue)
                    throw new InvalidDataException("File progress terlalu besar.");

                var bytes = new byte[(int)remaining];
                var bytesRead = 0;
                while (bytesRead < bytes.Length)
                {
                    var count = stream.Read(bytes, bytesRead, bytes.Length - bytesRead);
                    if (count == 0) break;
                    bytesRead += count;
                }

                if (bytesRead == 0) return;
                var newlineIndex = Array.LastIndexOf(bytes, (byte)'\n', bytesRead - 1, bytesRead);
                if (newlineIndex < 0) return;

                var text = System.Text.Encoding.UTF8.GetString(bytes, 0, newlineIndex);
                if (progressReadPosition == 0)
                    text = text.TrimStart('\uFEFF');
                progressReadPosition += newlineIndex + 1;

                foreach (var rawLine in text.Split('\n'))
                {
                    var line = rawLine.TrimEnd('\r');
                    try
                    {
                        var update = System.Text.Json.JsonSerializer.Deserialize<JobProgress>(
                            line, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                        if (update is null) continue;
                        if (update.Kind == ProgressKind.Stage && update.Message.StartsWith("OUTPUT:", StringComparison.Ordinal))
                        {
                            outputPath = update.Message[7..];
                            continue;
                        }
                        if (update.Kind == ProgressKind.Stage && update.Message.StartsWith("ERROR:", StringComparison.Ordinal))
                        {
                            errorMessage = update.Message[6..].Trim();
                            continue;
                        }
                        progress.Report(update);
                    }
                    catch (System.Text.Json.JsonException) { }
                }
            }
            catch (IOException) { return; }
        }
    }
    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is null) return;
        SetStatus("STATUS: Canceling...");
        _cts.Cancel();
    }

    private void ClipList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CommitUploadMetadata();
        if (ClipList.SelectedItem is not ClipCandidate clip)
        {
            SetUploadMetadataEditor(null);
            RenderButton.IsEnabled = false;
            UpdateModeDependentControls();
            UpdatePreview();
            ScheduleThumbnailPreview();
            return;
        }
        RenderButton.IsEnabled = _scan is not null;
        _updatingClipControls = true;
        SmartCropBox.IsChecked = !clip.PreserveFullFrame;
        PreviewScrubberSlider.Maximum = Math.Max(1, clip.DisplayDurationSeconds);
        PreviewScrubberSlider.Value = 0;
        _updatingClipControls = false;
        UpdateThumbnailStyleControlStates();
        UpdatePreview();
        var clipUrl = !string.IsNullOrWhiteSpace(clip.SourceUrl) ? clip.SourceUrl : _manifest?.Source?.Url ?? string.Empty;
        var videoId = YouTubeVideoId(clipUrl);
        if (videoId.Length > 0) _ = LoadYouTubeThumbnailAsync(videoId);
    }

    private string BuildCondensedDetail(ClipCandidate clip)
    {
        var keptSeconds = clip.KeptSegments.Sum(segment => segment.DurationSeconds);
        var target = _manifest?.TargetDurationSeconds > 0
            ? $"\nTarget: about {FormatDuration(_manifest.TargetDurationSeconds)} (estimated; preserve the complete sequence)"
            : string.Empty;
        var parts = clip.KeptSegments.Select((segment, index) =>
            $"{index + 1}. {segment.TimeRange}: {segment.Reason}");
        return $"{clip.KeptSegments.Count} segments retained · output about {FormatDuration(keptSeconds)}{target}\n\n{string.Join("\n", parts)}";
    }

    private static string FormatDuration(double seconds)
    {
        var duration = TimeSpan.FromSeconds(seconds);
        return $"{(int)duration.TotalMinutes:00}:{duration.Seconds:00}";
    }

    private void SmartCrop_Changed(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipCandidate clip)
        {
            clip.PreserveFullFrame = SmartCropBox.IsChecked != true;
            WriteLog(clip.PreserveFullFrame
                ? $"{clip.Name}: full frame retained so objects and slides remain visible."
                : $"{clip.Name}: smart crop follows the main face.");
            SaveManifestEdits();
            UpdatePreview();
            ScheduleThumbnailPreview();
        }
        SaveEditorAndThumbnailPreferences();
    }

    private void AddTimestampButton_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is null) { SetStatus("STATUS: Scan a video first.", true); return; }
        if (_clips.Count >= 100) { SetStatus("STATUS: The limit of 100 candidates has been reached.", true); return; }
        var start = 0d;
        foreach (var existing in _clips.OrderBy(clip => clip.Start))
            if (start < existing.End && start + 30 > existing.Start) start = existing.End;
        var remaining = _scan.Duration > 0 ? _scan.Duration - start : 30;
        var duration = Math.Min(30, remaining);
        if (duration <= 0)
        { SetStatus("STATUS: No unused range is available for another timestamp.", true); return; }
        var index = _clips.Count + 1;
        var clip = new ClipCandidate { Name = $"custom_{index:00}", Start = start, End = start + duration, Hook = "Custom timestamp", Reason = "Time range set manually." };
        _clips.Add(clip); ClipList.Items.Refresh(); ClipList.SelectedItem = clip;
        SaveManifestEdits();
    }

    private void SetUploadMetadataEditor(ClipCandidate? clip) { }
    private void CommitUploadMetadata() { }

    private void BrowseButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select the output folder",
            SelectedPath = Directory.Exists(OutputBox.Text) ? OutputBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        OutputBox.Text = dialog.SelectedPath;
        _settings.OutputFolder = dialog.SelectedPath;
        SettingsStore.Save(_settings);
        SetStatus("STATUS: Output folder saved.");
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(OutputBox.Text);
        Process.Start(new ProcessStartInfo { FileName = OutputBox.Text, UseShellExecute = true });
    }

    private enum WorkspaceTab { Editor, Thumbnail, Publisher }

    private void WorkspaceMode_Click(object sender, RoutedEventArgs e)
    {
        var tab = ReferenceEquals(sender, YouTubeModeButton)
            ? WorkspaceTab.Publisher
            : ReferenceEquals(sender, ThumbnailModeButton)
                ? WorkspaceTab.Thumbnail
                : WorkspaceTab.Editor;
        SetWorkspaceMode(tab);
    }

    private void SetWorkspaceMode(WorkspaceTab tab)
    {
        var isEditor = tab == WorkspaceTab.Editor;
        var isThumbnail = tab == WorkspaceTab.Thumbnail;
        var isPublisher = tab == WorkspaceTab.Publisher;

        EditorModeButton.IsChecked = isEditor;
        ThumbnailModeButton.IsChecked = isThumbnail;
        YouTubeModeButton.IsChecked = isPublisher;

        EditorSourcePanel.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        EditorOptionsPanel.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        ClipListGroupBox.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        EditorPreviewGroup.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;
        EditorStyleGroup.Visibility = isEditor ? Visibility.Visible : Visibility.Collapsed;

        ThumbnailWorkspacePanel.Visibility = isThumbnail ? Visibility.Visible : Visibility.Collapsed;
        YouTubeWorkspacePanel.Visibility = isPublisher ? Visibility.Visible : Visibility.Collapsed;

        EditorFooter.Visibility = isPublisher ? Visibility.Collapsed : Visibility.Visible;
        UploadFooter.Visibility = isPublisher ? Visibility.Visible : Visibility.Collapsed;

        if (isThumbnail)
        {
            ThumbnailClipList.ItemsSource = null;
            ThumbnailClipList.ItemsSource = _clips;
            if (ThumbnailClipList.SelectedIndex < 0 && _clips.Count > 0)
                ThumbnailClipList.SelectedIndex = 0;
            StartDownloadsWatcher();

        }
        else
        {
            StopDownloadsWatcher();
            if (isPublisher)
            {
                UploadScheduleGrid.Items.Refresh();
                UpdateUploadQueueSummary();
                SetStatus(_uploadItems.Count == 0
                    ? "STATUS: Finished renders will appear in the publication queue."
                    : "STATUS: Select videos to schedule. Finished renders are added automatically.");
            }
        }
    }

    private void SetWorkspaceMode(bool youtubeMode) =>
        SetWorkspaceMode(youtubeMode ? WorkspaceTab.Publisher : WorkspaceTab.Editor);

    private void PreviewScrubberSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PreviewScrubberTimeText is null) return;
        var current = TimeSpan.FromSeconds(Math.Max(0, PreviewScrubberSlider.Value));
        var total = TimeSpan.FromSeconds(Math.Max(0, PreviewScrubberSlider.Maximum));
        PreviewScrubberTimeText.Text = $"{current:mm\\:ss} / {total:mm\\:ss}";
    }

    private FileSystemWatcher? _downloadsWatcher;

    private void StartDownloadsWatcher()
    {
        if (_downloadsWatcher is not null) return;
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (!Directory.Exists(downloads)) return;
        _downloadsWatcher = new FileSystemWatcher(downloads)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.LastWrite,
            EnableRaisingEvents = true
        };
        _downloadsWatcher.Created += OnDownloadCreated;
        _downloadsWatcher.Renamed += OnDownloadCreated;
    }

    private void StopDownloadsWatcher()
    {
        if (_downloadsWatcher is null) return;
        _downloadsWatcher.EnableRaisingEvents = false;
        _downloadsWatcher.Created -= OnDownloadCreated;
        _downloadsWatcher.Renamed -= OnDownloadCreated;
        _downloadsWatcher.Dispose();
        _downloadsWatcher = null;
    }

    private async void OnDownloadCreated(object sender, FileSystemEventArgs e)
    {
        var ext = Path.GetExtension(e.FullPath);
        if (!ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
            return;

        await Task.Delay(600);
        if (!File.Exists(e.FullPath)) return;

        await Dispatcher.InvokeAsync(() =>
        {
            if (ThumbnailClipList.SelectedItem is not ClipCandidate clip) return;
            var outputFolder = OutputBox.Text;
            if (string.IsNullOrWhiteSpace(outputFolder)) return;
            Directory.CreateDirectory(outputFolder);

            var baseName = ClipPipeline.BuildFileName(_scan?.Title ?? "video", clip);
            var destPath = Path.Combine(outputFolder, baseName + ".jpg");
            try
            {
                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(e.FullPath, destPath);
                WriteLog($"Thumbnail saved for {clip.Name}: {destPath}");
            }
            catch (Exception ex)
            {
                WriteLog($"Could not move downloaded thumbnail: {ex.Message}");
            }
        });
    }

    private void ThumbnailClipList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
    }

    private void ThumbnailRemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = ThumbnailClipList.SelectedItems.OfType<ClipCandidate>().ToList();
        if (selected.Count == 0) return;
        foreach (var item in selected) _clips.Remove(item);
        ClipList.Items.Refresh();
        ThumbnailClipList.Items.Refresh();
        RenderButton.IsEnabled = _clips.Count > 0;
    }

    private void ThumbnailClearAll_Click(object sender, RoutedEventArgs e)
    {
        _clips.Clear();
        ClipList.Items.Refresh();
        ThumbnailClipList.Items.Refresh();
        RenderButton.IsEnabled = false;
    }

    private async Task<(Dictionary<string, string> Paths, Dictionary<string, double> Offsets)> PrepareCompositeSourcesAsync(
        CompositeJobManifest manifest, string fallbackUrl, Action<JobProgress> report, CancellationToken ct)
    {
        var ytdlp = new YtDlpService();
        var srcCacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Clipper98", "Cache", "composite_sources");
        Directory.CreateDirectory(srcCacheDir);
        static string CacheKey(string url, double start, double end)
        {
            var raw = $"{url}|{start:0.00}|{end:0.00}";
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
        var sourceRanges = new Dictionary<string, List<(double Start, double End)>>(StringComparer.OrdinalIgnoreCase);
        void TrackRange(string? sid, double s, double e)
        {
            if (string.IsNullOrWhiteSpace(sid)) return;
            if (!sourceRanges.TryGetValue(sid, out var ranges)) sourceRanges[sid] = ranges = [];
            ranges.Add((Math.Max(0, s - 2), e + 2));
        }
        foreach (var job in manifest.Jobs)
        {
            foreach (var seg in job.Segments)
            {
                TrackRange(seg.Anchor.SourceId, seg.Anchor.StartSeconds, seg.Anchor.EndSeconds);
                if (seg.Overlay is not null)
                    TrackRange(seg.Overlay.SourceId, seg.Overlay.StartSeconds, seg.Overlay.EndSeconds);
            }
        }

        var sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sourceOffsets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (_manifest is not null)
        {
            var sources = _manifest.Sources.Count > 0
                ? _manifest.Sources
                : string.IsNullOrWhiteSpace(_manifest.Source.Url)
                    ? []
                    : [new ClipperJobSource { SourceId = "source_01", Url = _manifest.Source.Url }];
            foreach (var src in sources)
            {
                if (string.IsNullOrWhiteSpace(src.SourceId) || string.IsNullOrWhiteSpace(src.Url)) continue;
                if (!sourceRanges.TryGetValue(src.SourceId, out var ranges)) continue;
                var mergedRanges = ranges.OrderBy(range => range.Start).Aggregate(
                    new List<(double Start, double End)>(),
                    (merged, range) =>
                    {
                        if (merged.Count == 0 || range.Start > merged[^1].End + 30)
                            merged.Add(range);
                        else
                            merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
                        return merged;
                    });
                if (mergedRanges.Count == 0) continue;
                foreach (var (dlStart, dlEnd) in mergedRanges)
                {
                    var dest = Path.Combine(srcCacheDir, $"{src.SourceId}_{CacheKey(src.Url, dlStart, dlEnd)}.mp4");
                    if (!File.Exists(dest) || new FileInfo(dest).Length <= 1024)
                        await ytdlp.DownloadSectionAsync(src.Url, dlStart, dlEnd, dest, srcCacheDir, report, ct);
                    var rangeKey = $"{src.SourceId}@{dlStart.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}-{dlEnd.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)}";
                    sourcePaths[rangeKey] = dest;
                    sourceOffsets[rangeKey] = dlStart;
                    if (!sourcePaths.ContainsKey(src.SourceId))
                    {
                        sourcePaths[src.SourceId] = dest;
                        sourceOffsets[src.SourceId] = dlStart;
                    }
                }
            }
        }
        if (sourcePaths.Count == 0 && !string.IsNullOrWhiteSpace(fallbackUrl) && sourceRanges.TryGetValue("source_01", out var fallbackRanges))
        {
            var dlStart = fallbackRanges.Min(range => range.Start);
            var dlEnd = fallbackRanges.Max(range => range.End);
            var dest = Path.Combine(srcCacheDir, $"source_01_{CacheKey(fallbackUrl, dlStart, dlEnd)}.mp4");
            if (!File.Exists(dest) || new FileInfo(dest).Length <= 1024)
                await ytdlp.DownloadSectionAsync(fallbackUrl, dlStart, dlEnd, dest, srcCacheDir, report, ct);
            sourcePaths["source_01"] = dest;
            sourceOffsets["source_01"] = dlStart;
        }
        return (sourcePaths, sourceOffsets);
    }

    private static async Task ApplyCompositeIntroAsync(
        string mainClipPath,
        CompositeClipJob compositeJob,
        CompositeJobManifest compositeManifest,
        IReadOnlyDictionary<string, string> sourcePaths,
        IReadOnlyDictionary<string, double> sourceOffsets,
        TtsOptions ttsOptions,
        bool runWhisperAfterConcat,
        string language,
        CaptionStyle style,
        RenderPerformanceOptions performance,
        IProgress<JobProgress> progress,
        CancellationToken ct,
        bool enableColdOpenVo = true)
    {
        var ffmpeg = ProcessRunner.FindTool("ffmpeg")
            ?? throw new FileNotFoundException("ffmpeg.exe tidak ditemukan.");
        var workDir = Path.Combine(Path.GetTempPath(), "Clipper98", "composite_merge", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);

        try
        {
            var introPath = Path.Combine(workDir, "intro_composite.mp4");
            var compiler = new CompositeVideoCompiler();
            await compiler.CompileJobAsync(
                compositeManifest, compositeJob, sourcePaths, introPath,
                ttsOptions, skipColdOpening: false, performance, progress, ct, sourceOffsets);

            var mainCopyPath = Path.Combine(workDir, "main_clip.mp4");
            File.Move(mainClipPath, mainCopyPath, overwrite: true);

            var mergedPath = runWhisperAfterConcat ? Path.Combine(workDir, "merged_raw.mp4") : mainClipPath;
            progress.Report(JobProgress.Stage($"[{compositeJob.ClipId}] Menggabungkan Intro Composite + Klip Utama..."));
            var mainProbe = await MediaProbe.ProbeAsync(mainCopyPath, ct);
            var targetFps = mainProbe.FrameRate is > 0 ? mainProbe.FrameRate.Value : 30.0;
            var fpsStr = targetFps.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

            var concatRes = await ProcessRunner.RunAsync(ffmpeg,
            [
                "-y",
                "-i", introPath,
                "-i", mainCopyPath,
                "-filter_complex",
                $"[0:v]scale=1080:1920:force_original_aspect_ratio=decrease,pad=1080:1920:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsStr},format=yuv420p,setpts=PTS-STARTPTS[v0];" +
                $"[1:v]scale=1080:1920:force_original_aspect_ratio=decrease,pad=1080:1920:(ow-iw)/2:(oh-ih)/2,setsar=1,fps={fpsStr},format=yuv420p,setpts=PTS-STARTPTS[v1];" +
                "[0:a]aresample=48000,aformat=channel_layouts=stereo,asetpts=PTS-STARTPTS[a0];" +
                "[1:a]aresample=48000,aformat=channel_layouts=stereo,asetpts=PTS-STARTPTS[a1];" +
                "[v0][a0][v1][a1]concat=n=2:v=1:a=1[vout][aout]",
                "-map", "[vout]", "-map", "[aout]",
                "-c:v", "libx264", "-preset", performance.CpuPreset, "-crf", "20", "-maxrate", "8M", "-bufsize", "16M", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "192k",
                mergedPath
            ], workDir, null, ct);
            if (concatRes.ExitCode != 0)
                throw new InvalidOperationException("Gagal menggabungkan Intro Composite + Klip Utama: " + concatRes.Tail(8));

            if (runWhisperAfterConcat)
            {
                progress.Report(JobProgress.Stage($"[{compositeJob.ClipId}] Menjalankan Whisper pada video gabungan (Intro + Klip Utama)..."));
                var wavPath = Path.Combine(workDir, "merged_audio.wav");
                await ProcessRunner.RunAsync(ffmpeg, ["-y", "-i", mergedPath, "-vn", "-acodec", "pcm_s16le", "-ar", "16000", "-ac", "1", wavPath], workDir, null, ct);
                var whisper = new WhisperService();
                var cues = await whisper.TranscribeAsync(wavPath, language, workDir, ct);
                var assPath = Path.Combine(workDir, "merged_subs.ass");
                CaptionWriter.WriteAss(assPath, cues, style);
                var escapedAss = assPath.Replace("\\", "/").Replace(":", "\\:");
                var burnRes = await ProcessRunner.RunAsync(ffmpeg,
                    ["-y", "-i", mergedPath, "-vf", $"ass='{escapedAss}'", "-c:v", "libx264", "-preset", performance.CpuPreset, "-crf", "20", "-maxrate", "8M", "-bufsize", "16M", "-c:a", "copy", mainClipPath],
                    workDir, null, ct);
                if (burnRes.ExitCode != 0)
                    throw new InvalidOperationException("Gagal burn subtitle Tab 1 ke video gabungan: " + burnRes.Tail(8));
            }
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
        }
    }

    private void AddRenderedClipToUploadQueue(string filePath, ClipCandidate clip)
    {
        var fullPath = Path.GetFullPath(filePath);
        var originalTitle = clip.YouTubeTitle;
        var originalDescription = clip.YouTubeDescription;
        var item = _uploadItems.FirstOrDefault(existing => !string.IsNullOrWhiteSpace(existing.FilePath)
            && string.Equals(Path.GetFullPath(existing.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            item = new YouTubeUploadItem
            {
                FilePath = fullPath,
                ClipName = Path.GetFileName(fullPath),
                OriginalTitle = originalTitle,
                OriginalDescription = originalDescription,
                HasEmbeddedMetadata = !string.IsNullOrWhiteSpace(originalTitle) || !string.IsNullOrWhiteSpace(originalDescription),
                PublishDay = clip.PublishDay,
                PublishSlot = clip.PublishSlot,
                TargetMarket = clip.TargetMarket,
                MarketLanguage = clip.MarketLanguage,
                Title = originalTitle,
                Description = originalDescription,
                IsSelected = true
            };
            item.PropertyChanged += UploadItem_PropertyChanged;
            _uploadItems.Add(item);
        }
        else
        {
            item.IsSelected = true;
            item.OriginalTitle = originalTitle;
            item.OriginalDescription = originalDescription;
            item.HasEmbeddedMetadata = !string.IsNullOrWhiteSpace(originalTitle) || !string.IsNullOrWhiteSpace(originalDescription);
            item.PublishDay = clip.PublishDay;
            item.PublishSlot = clip.PublishSlot;
            item.TargetMarket = clip.TargetMarket;
            item.MarketLanguage = clip.MarketLanguage;
            item.Title = originalTitle;
            item.Description = originalDescription;
        }

        UploadScheduleGrid.SelectedItem = item;
        RefreshQueueNumbers();
        UploadScheduleGrid.Items.Refresh();
        PersistUploadQueue();
        UpdateUploadQueueSummary();
        WriteLog("Finished render added to the YouTube queue: " + Path.GetFileName(fullPath));
    }

    private async void AddVideosToUploadQueue_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Add videos to the publication queue",
            Filter = "Video MP4 (*.mp4)|*.mp4",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        var added = 0;
        YouTubeUploadItem? lastAdded = null;
        foreach (var path in dialog.FileNames)
        {
            var fullPath = Path.GetFullPath(path);
            if (_uploadItems.Any(item => !string.IsNullOrWhiteSpace(item.FilePath)
                && string.Equals(Path.GetFullPath(item.FilePath), fullPath, StringComparison.OrdinalIgnoreCase)))
                continue;

            var original = await VideoMetadataCodec.ReadAsync(fullPath);
            lastAdded = new YouTubeUploadItem
            {
                FilePath = fullPath,
                ClipName = Path.GetFileName(fullPath),
                Title = original.Found ? original.Title : Path.GetFileNameWithoutExtension(fullPath),
                Description = original.Description,
                OriginalTitle = original.Title,
                OriginalDescription = original.Description,
                HasEmbeddedMetadata = original.Found,
                PublishDay = original.Day,
                PublishSlot = original.Slot,
            TargetMarket = original.TargetMarket,
            MarketLanguage = original.Language,
                IsSelected = true
            };
            lastAdded.PropertyChanged += UploadItem_PropertyChanged;
            _uploadItems.Add(lastAdded);
            added++;
        }

        if (added == 0)
        {
            SetStatus("STATUS: Every selected video is already in the queue.");
            return;
        }

        RefreshQueueNumbers();
        UploadScheduleGrid.SelectedItem = lastAdded;
        PersistUploadQueue();
        UploadScheduleGrid.Items.Refresh();
        UpdateUploadQueueSummary();
        SetStatus($"STATUS: Added {added} video{(added == 1 ? "" : "s")} to the publication queue.");
    }

    private void ImportUploadMetadata_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Import metadata from a Clipper Python file",
            Filter = "Clipper Python manifest (*.py)|*.py|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var loaded = ClipperJobScript.Load(dialog.FileName);
            if (loaded.Warning is not null
                && WpfMessageBox.Show(this, loaded.Warning, "Manifest terpotong", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            var outputFolder = OutputBox.Text;
            var outputFiles = Directory.Exists(outputFolder)
                ? Directory.EnumerateFiles(outputFolder, "*.mp4", SearchOption.TopDirectoryOnly).ToList()
                : [];
            outputFiles.AddRange(_uploadItems.Where(item => File.Exists(item.FilePath)).Select(item => item.FilePath));
            var fileByName = outputFiles
                .GroupBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            var matched = 0;
            var unmatched = new List<string>();

            foreach (var clip in loaded.Clips)
            {
                var sourceTitle = string.IsNullOrWhiteSpace(clip.SourceTitle) ? loaded.Manifest.Source?.Title ?? string.Empty : clip.SourceTitle;
                var outputName = Path.GetFileNameWithoutExtension(ClipPipeline.BuildFileName(sourceTitle, clip));
                if (!fileByName.TryGetValue(outputName, out var videoPath))
                {
                    unmatched.Add(clip.Name);
                    continue;
                }

                var fullPath = Path.GetFullPath(videoPath);
                var item = _uploadItems.FirstOrDefault(existing =>
                    string.Equals(Path.GetFullPath(existing.FilePath), fullPath, StringComparison.OrdinalIgnoreCase));
                if (item is null)
                {
                    item = new YouTubeUploadItem
                    {
                        FilePath = fullPath,
                        ClipName = Path.GetFileName(fullPath),
                        IsSelected = true
                    };
                    item.PropertyChanged += UploadItem_PropertyChanged;
                    _uploadItems.Add(item);
                }

                var title = string.IsNullOrWhiteSpace(clip.YouTubeTitle) ? loaded.Manifest.YouTubeTitle : clip.YouTubeTitle;
                var description = string.IsNullOrWhiteSpace(clip.YouTubeDescription) ? loaded.Manifest.YouTubeDescription : clip.YouTubeDescription;
                if (!string.IsNullOrWhiteSpace(title)) item.Title = title;
                if (!string.IsNullOrWhiteSpace(description)) item.Description = description;
                item.OriginalTitle = title ?? string.Empty;
                item.OriginalDescription = description ?? string.Empty;
                item.HasEmbeddedMetadata = !string.IsNullOrWhiteSpace(item.OriginalTitle) || !string.IsNullOrWhiteSpace(item.OriginalDescription);
                item.PublishDay = clip.PublishDay;
                item.PublishSlot = clip.PublishSlot;
                item.TargetMarket = !string.IsNullOrWhiteSpace(clip.TargetMarket) ? clip.TargetMarket : loaded.Manifest.TargetMarket;
                item.MarketLanguage = loaded.Manifest.Source?.Language ?? string.Empty;
                item.IsSelected = true;
                matched++;
            }

            RefreshQueueNumbers();
            PersistUploadQueue();
            UploadScheduleGrid.Items.Refresh();
            UpdateUploadQueueSummary();
            if (matched > 0)
            {
                _selectedUploadItem = _uploadItems.LastOrDefault(item => item.IsSelected);
                UploadScheduleGrid.SelectedItem = _selectedUploadItem;
            }

            var message = matched == 0
                ? "No rendered video matched this manifest. Add the original MP4 files or place them in the configured output folder, then import the manifest again."
                : $"Imported metadata for {matched} video{(matched == 1 ? "" : "s")}.";
            if (unmatched.Count > 0 && matched > 0)
                message += $" {unmatched.Count} manifest item{(unmatched.Count == 1 ? " was" : "s were")} not matched by filename.";
            SetStatus("STATUS: " + message, matched == 0);
            if (matched == 0 || unmatched.Count > 0)
                WpfMessageBox.Show(this, message, "Metadata import", MessageBoxButton.OK,
                    matched == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            SetStatus("STATUS: Metadata could not be imported.", true);
            WriteLog("ERROR: " + ex.Message);
            WpfMessageBox.Show(this, ex.Message, "Metadata import", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UploadScheduleGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedUploadItem = UploadScheduleGrid.SelectedItem as YouTubeUploadItem;
        var selectedCount = UploadScheduleGrid.SelectedItems.Count;
        _loadingQueueMetadata = true;

        if (selectedCount <= 1)
        {
            QueueTitleBox.Text = _selectedUploadItem?.Title ?? string.Empty;
            QueueDescriptionBox.Text = _selectedUploadItem?.Description ?? string.Empty;
        }
        else
        {
            QueueTitleBox.Text = $"[{selectedCount} videos selected]";
            QueueDescriptionBox.Text = string.Empty;
        }

        if (_selectedUploadItem?.PublishAt is { } scheduled)
        {
            var local = TimeZoneInfo.ConvertTime(scheduled, GetWibTimeZone());
            PublishDatePicker.SelectedDate = local.Date;
            PublishTimeBox.Text = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        else
        {
            PublishDatePicker.SelectedDate = GetWibNow().Date;
            PublishTimeBox.Text = "19:30";
        }

        var isBusy = _youtubeCts is not null;
        var hasEditableItem = !isBusy && UploadScheduleGrid.SelectedItems.Cast<YouTubeUploadItem>()
            .Any(item => string.IsNullOrWhiteSpace(item.YouTubeVideoId));

        QueueTitleBox.IsEnabled = !isBusy && selectedCount == 1 && _selectedUploadItem is not null && string.IsNullOrWhiteSpace(_selectedUploadItem.YouTubeVideoId);
        QueueDescriptionBox.IsEnabled = !isBusy && selectedCount == 1 && _selectedUploadItem is not null && string.IsNullOrWhiteSpace(_selectedUploadItem.YouTubeVideoId);
        ResetQueueMetadataButton.IsEnabled = !isBusy && selectedCount == 1 && _selectedUploadItem?.HasEmbeddedMetadata == true && string.IsNullOrWhiteSpace(_selectedUploadItem.YouTubeVideoId);
        PublishDatePicker.IsEnabled = hasEditableItem;
        PublishTimeBox.IsEnabled = hasEditableItem;
        SetPublishTimeButton.IsEnabled = hasEditableItem;
        ClearPublishTimeButton.IsEnabled = hasEditableItem;

        _loadingQueueMetadata = false;
        RemoveUploadQueueItemButton.IsEnabled = selectedCount > 0 && !isBusy;
        UpdateQueueActionButtons();
    }

    private void SelectAllUpload_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingSelection) return;
        _updatingSelection = true;
        var select = _uploadItems.Any(item => !item.IsSelected);
        foreach (var item in _uploadItems) item.IsSelected = select;
        _updatingSelection = false;
        PersistUploadQueue();
        UpdateUploadQueueSummary();
    }

    private void UploadItem_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(YouTubeUploadItem.IsSelected) || _updatingSelection) return;
        PersistUploadQueue();
        UpdateUploadQueueSummary();
    }

    private void MoveQueueUp_Click(object sender, RoutedEventArgs e) => MoveSelectedQueueRows(up: true);

    private void MoveQueueDown_Click(object sender, RoutedEventArgs e) => MoveSelectedQueueRows(up: false);

    private void MoveSelectedQueueRows(bool up)
    {
        var selected = UploadScheduleGrid.SelectedItems.Cast<YouTubeUploadItem>().ToHashSet();
        if (selected.Count == 0) return;

        if (up)
        {
            for (var index = 1; index < _uploadItems.Count; index++)
            {
                if (selected.Contains(_uploadItems[index]) && !selected.Contains(_uploadItems[index - 1]))
                    _uploadItems.Move(index, index - 1);
            }
        }
        else
        {
            for (var index = _uploadItems.Count - 2; index >= 0; index--)
            {
                if (selected.Contains(_uploadItems[index]) && !selected.Contains(_uploadItems[index + 1]))
                    _uploadItems.Move(index, index + 1);
            }
        }

        UploadScheduleGrid.SelectedItems.Clear();
        foreach (var item in selected) UploadScheduleGrid.SelectedItems.Add(item);
        RefreshQueueNumbers();
        PersistUploadQueue();
        UpdateUploadQueueSummary();
    }

    private BrowserOption? PromptSelectBrowser()
    {
        var browsers = YouTubeUploadService.DetectInstalledBrowsers();
        var win = new Window
        {
            Title = "Pilih Browser untuk Login YouTube",
            Width = 360,
            Height = 165,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            ResizeMode = ResizeMode.NoResize,
            Background = (System.Windows.Media.Brush)FindResource("FaceBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush")
        };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = "Pilih browser untuk membuka login Google/YouTube:", Margin = new Thickness(0, 0, 0, 8) });
        var combo = new System.Windows.Controls.ComboBox { ItemsSource = browsers, DisplayMemberPath = "Name", SelectedIndex = 0, Height = 28 };
        panel.Children.Add(combo);
        var btnRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var okBtn = new System.Windows.Controls.Button { Content = "CONNECT", Width = 90, Height = 28, IsDefault = true };
        var cancelBtn = new System.Windows.Controls.Button { Content = "CANCEL", Width = 80, Height = 28, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        okBtn.Click += (_, _) => { win.DialogResult = true; win.Close(); };
        btnRow.Children.Add(okBtn);
        btnRow.Children.Add(cancelBtn);
        panel.Children.Add(btnRow);
        win.Content = panel;
        return win.ShowDialog() == true ? combo.SelectedItem as BrowserOption : null;
    }

    private async void YouTubeConnection_Click(object sender, RoutedEventArgs e)
    {
        if (_youtubeService is not null)
        {
            var choice = WpfMessageBox.Show(this,
                "Disconnect the YouTube account on this PC? Clipper will remove its saved sign-in token.",
                "Disconnect YouTube", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (choice != MessageBoxResult.Yes) return;

            _youtubeService.Dispose();
            _youtubeService = null;
            await new ProtectedYouTubeTokenStore().ClearAsync();
            UpdateQueueActionButtons();
            SetStatus("STATUS: YouTube account disconnected on this PC.");
            return;
        }

        if (string.IsNullOrWhiteSpace(_settings.YouTubeClientSecretsJson))
        {
            var dialog = new WpfOpenFileDialog
            {
                Title = "Select a Google OAuth Desktop client JSON file",
                Filter = "JSON credentials (*.json)|*.json|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true) return;

            try
            {
                var clientJson = File.ReadAllText(dialog.FileName);
                ValidateYouTubeClientSecrets(clientJson);
                _settings.YouTubeClientSecretsJson = clientJson;
                SettingsStore.Save(_settings);
            }
            catch (Exception ex)
            {
                SetStatus("STATUS: The selected OAuth file is not a valid Desktop client file.", true);
                WpfMessageBox.Show(this, ex.Message, "YouTube setup", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        _youtubeCts = new CancellationTokenSource();
        YouTubeConnectionButton.IsEnabled = false;
        UploadDisabledButton.IsEnabled = false;
        SetStatus("STATUS: Opening Google sign-in...");
        try
        {
        var selectedBrowser = PromptSelectBrowser();
        if (selectedBrowser is null) return;
            _youtubeService = await _youtubeUploader.ConnectAsync(
                _settings.YouTubeClientSecretsJson,
                selectedBrowser?.ExecutablePath,
                _youtubeCts.Token);
            _settings.LastYouTubeChannelTitle = await _youtubeUploader.GetActiveChannelTitleAsync(_youtubeService, _youtubeCts.Token);
            SettingsStore.Save(_settings);
            SetStatus("STATUS: YouTube account connected on this PC.");
            WriteLog("YouTube OAuth authorization completed.");
        }
        catch (Exception ex)
        {
            _youtubeService?.Dispose();
            _youtubeService = null;
            SetStatus("STATUS: YouTube could not connect. Check the OAuth setup and try again.", true);
            WriteLog("YouTube connection failed: " + ex.Message);
            var detail = ex.Message.Contains("insufficient authentication scopes", StringComparison.OrdinalIgnoreCase)
                ? "Google menolak scope OAuth untuk membaca profil channel. Hubungkan ulang dan setujui izin YouTube read-only serta upload. Token lama sudah dihapus saat proses koneksi; coba CONNECT YOUTUBE sekali lagi."
                : ex.Message;
            WpfMessageBox.Show(this, detail, "YouTube connection", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _youtubeCts?.Dispose();
            _youtubeCts = null;
            UpdateQueueActionButtons();
        }
    }

    private static void ValidateYouTubeClientSecrets(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("installed", out var installed)
            || !installed.TryGetProperty("client_id", out _)
            || !installed.TryGetProperty("client_secret", out _))
            throw new InvalidOperationException(
                "Choose the JSON file for an OAuth client with application type Desktop app. Enable YouTube Data API v3 in the same Google Cloud project first.");
    }

    private async void UploadSelectedVideos_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingSchedulePreview.Count > 0)
        {
            foreach (var row in _pendingSchedulePreview)
            {
                var item = _uploadItems.FirstOrDefault(candidate => string.Equals(candidate.FileName, row.FileName, StringComparison.OrdinalIgnoreCase));
                if (item is null || !item.IsSelected || !string.IsNullOrWhiteSpace(item.YouTubeVideoId)) continue;
                if (!TryGetPublishDayOfWeek(item.PublishDay, out _) || item.PublishSlot <= 0)
                {
                    var marketSequence = _pendingSchedulePreview.TakeWhile(other => !ReferenceEquals(other, row))
                        .Count(other => other.TargetMarket == row.TargetMarket);
                    var slots = GetMarketPublishSlots(row.TargetMarket);
                    item.PublishDay = StartDatePicker.SelectedDate!.Value.Date.AddDays(marketSequence / slots.Count)
                        .ToString("dddd", CultureInfo.GetCultureInfo("id-ID"));
                    item.PublishSlot = marketSequence % slots.Count + 1;
                }
                item.TargetMarket = row.TargetMarket;
                item.PublishAt = row.PublishAt;
            }
            PersistUploadQueue();
            UploadScheduleGrid.Items.Refresh();
            UpdateUploadQueueSummary();
        }
        CommitUploadQueueMetadata();
        var selected = _uploadItems.Where(item => item.IsSelected).ToList();
        if (selected.Any(item => item.PublishAt is null))
        {
            SetStatus("STATUS: Klik AUTO-SCHEDULE dan tinjau tabel jadwal sebelum upload.", true);
            return;
        }
        if (_youtubeService is null)
        {
            SetStatus("STATUS: Connect a YouTube channel before uploading.", true);
            return;
        }
        if (selected.Count == 0)
        {
            SetStatus("STATUS: Check the videos you want to upload.", true);
            return;
        }

        var invalid = selected.FirstOrDefault(item =>
            !File.Exists(item.FilePath)
            || string.IsNullOrWhiteSpace(item.Title)
            || item.Title.Length > 100
            || item.Description.Length > 5000
            || item.PublishAt is not { } publishAt
            || publishAt <= DateTimeOffset.UtcNow
            || !string.IsNullOrWhiteSpace(item.YouTubeVideoId));
        var uncertain = selected.FirstOrDefault(item => item.UploadStatus == "Check YouTube Studio");
        if (uncertain is not null)
        {
            var uncertainItems = selected.Where(item => item.UploadStatus == "Check YouTube Studio").ToList();
            var names = string.Join(Environment.NewLine, uncertainItems.Take(3).Select(item => item.FileName));
            if (uncertainItems.Count > 3) names += Environment.NewLine + $"and {uncertainItems.Count - 3} more";
            var retryChoice = WpfMessageBox.Show(this,
                $"Confirm that these videos do not appear in YouTube Studio before retrying. Retrying a video that is already there can create a duplicate.{Environment.NewLine}{Environment.NewLine}{names}{Environment.NewLine}{Environment.NewLine}Retry the selected videos?",
                "Confirm YouTube upload retry", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (retryChoice != MessageBoxResult.Yes) return;
            foreach (var item in uncertainItems) item.UploadStatus = "Queued";
        }
        if (invalid is not null)
        {
            SetStatus($"STATUS: Check the title, description, local file, and future publish time for {invalid.FileName}.", true);
            return;
        }

        var choice = WpfMessageBox.Show(this,
            $"Upload {selected.Count} selected video{(selected.Count == 1 ? "" : "s")} now? YouTube will keep each video Private and publish it at its scheduled WIB time.",
            "Upload scheduled videos", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (choice != MessageBoxResult.Yes) return;

        _pendingSchedulePreview.Clear();

        _youtubeCts = new CancellationTokenSource();
        UpdateQueueActionButtons();
        WorkProgress.IsIndeterminate = false;
        WorkProgress.Value = 0;
        var failures = 0;
        try
        {
            for (var index = 0; index < selected.Count; index++)
            {
                _youtubeCts.Token.ThrowIfCancellationRequested();
                var item = selected[index];
                item.UploadStatus = "Uploading";
                PersistUploadQueue();
                var totalBytes = new FileInfo(item.FilePath).Length;
                var progress = new Progress<IUploadProgress>(update =>
                {
                    var percent = totalBytes > 0 ? Math.Clamp(update.BytesSent * 100.0 / totalBytes, 0, 100) : 0;
                    WorkProgress.IsIndeterminate = false;
                    WorkProgress.Value = (index + percent / 100.0) * 100.0 / selected.Count;
                    SetStatus($"STATUS: Uploading {index + 1}/{selected.Count}: {item.FileName} ({percent:0}%).");
                });

                try
                {
                    var uploaded = await _youtubeUploader.UploadScheduledAsync(
                        _youtubeService,
                        item,
                        progress,
                        _youtubeCts.Token);
                    item.YouTubeVideoId = uploaded.Id ?? string.Empty;
                    item.UploadStatus = "Scheduled on YouTube";
                    item.IsSelected = false;
                    _settings.LastUploadedPublishAt = item.PublishAt;
                    _settings.LastUploadedVideoId = uploaded.Id ?? string.Empty;
                    WriteLog($"Scheduled on YouTube: {item.FileName} (https://youtu.be/{uploaded.Id})");
                }
                catch (OperationCanceledException) when (_youtubeCts.IsCancellationRequested)
                {
                    item.UploadStatus = "Upload interrupted";
                    PersistUploadQueue();
                    throw;
                }
                catch (YouTubeUploadLimitExceededException ex)
                {
                    failures++;
                    item.UploadStatus = "Upload limit — retry tomorrow";
                    item.IsSelected = false;
                    WriteLog($"Upload stopped for {item.FileName}: {ex.Message}");
                    // Mark remaining selected items so the user knows they were not attempted
                    for (var remaining = index + 1; remaining < selected.Count; remaining++)
                    {
                        selected[remaining].UploadStatus = "Upload limit — retry tomorrow";
                        selected[remaining].IsSelected = false;
                        failures++;
                    }
                    PersistUploadQueue();
                    UploadScheduleGrid.Items.Refresh();
                    UpdateUploadQueueSummary();
                    SetStatus("STATUS: YouTube daily upload limit reached. No videos were uploaded. It is safe to retry tomorrow.", true);
                    return;
                }
                catch (YouTubeUploadOutcomeUnknownException ex)
                {
                    failures++;
                    item.UploadStatus = "Check YouTube Studio";
                    item.IsSelected = false;
                    WriteLog($"Upload outcome needs review for {item.FileName}: {ex.Message}");
                }
                catch (Exception ex)
                {
                    failures++;
                    item.UploadStatus = "Upload failed";
                    WriteLog($"Upload failed for {item.FileName}: {ex.Message}");
                }

                PersistUploadQueue();
                UploadScheduleGrid.Items.Refresh();
                UpdateUploadQueueSummary();
                WorkProgress.Value = (index + 1) * 100.0 / selected.Count;
            }

            SetStatus(failures == 0
                ? $"STATUS: {selected.Count} video{(selected.Count == 1 ? "" : "s")} uploaded and scheduled on YouTube."
                : $"STATUS: Upload finished with {failures} error{(failures == 1 ? "" : "s")}. Review the YouTube status column and process log.", failures > 0);
        }
        catch (OperationCanceledException)
        {
            SetStatus("STATUS: Upload was interrupted. Check YouTube Studio before retrying to avoid a duplicate upload.", true);
        }
        finally
        {
            _youtubeCts?.Dispose();
            _youtubeCts = null;
            WorkProgress.IsIndeterminate = false;
            UpdateQueueActionButtons();
        }
    }

    private void QueueMetadata_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingQueueMetadata || _selectedUploadItem is null
            || UploadScheduleGrid.SelectedItems.Count != 1
            || !ReferenceEquals(UploadScheduleGrid.SelectedItem, _selectedUploadItem)) return;
        _selectedUploadItem.Title = QueueTitleBox.Text;
        _selectedUploadItem.Description = QueueDescriptionBox.Text;
    }

    private void QueueMetadata_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loadingQueueMetadata || UploadScheduleGrid.SelectedItems.Count != 1
            || _selectedUploadItem is null
            || !ReferenceEquals(UploadScheduleGrid.SelectedItem, _selectedUploadItem)) return;
        CommitUploadQueueMetadata();
        PersistUploadQueue();
    }

    private void CommitUploadQueueMetadata()
    {
        if (_selectedUploadItem is null || _loadingQueueMetadata || UploadScheduleGrid.SelectedItems.Count != 1
            || !ReferenceEquals(UploadScheduleGrid.SelectedItem, _selectedUploadItem)) return;
        _selectedUploadItem.Title = QueueTitleBox.Text.Trim();
        _selectedUploadItem.Description = QueueDescriptionBox.Text.Trim();
    }

    private void ResetQueueMetadata_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedUploadItem is null || !_selectedUploadItem.HasEmbeddedMetadata) return;
        _loadingQueueMetadata = true;
        _selectedUploadItem.Title = _selectedUploadItem.OriginalTitle;
        _selectedUploadItem.Description = _selectedUploadItem.OriginalDescription;
        QueueTitleBox.Text = _selectedUploadItem.OriginalTitle;
        QueueDescriptionBox.Text = _selectedUploadItem.OriginalDescription;
        _loadingQueueMetadata = false;
        PersistUploadQueue();
        UploadScheduleGrid.Items.Refresh();
        UpdateQueueActionButtons();
    }

    private void UploadSelection_Click(object sender, RoutedEventArgs e)
    {
        PersistUploadQueue();
        UpdateUploadQueueSummary();
    }

    private async void AutoScheduleButton_Click(object sender, RoutedEventArgs e)
    {
        CommitUploadQueueMetadata();

        // Gunakan baris yang sedang aktif/di-block di tabel jika ada
        var activeTargets = UploadScheduleGrid.SelectedItems.Cast<YouTubeUploadItem>().ToList();
        List<YouTubeUploadItem> targetList;
        if (activeTargets.Count > 0)
        {
            targetList = activeTargets;
        }
        else
        {
            var checkedItems = _uploadItems.Where(item => item.IsSelected).ToList();
            targetList = checkedItems.Count > 0 ? checkedItems : _uploadItems.ToList();
        }

        var waiting = targetList.Where(item => item.PublishAt is null
            && string.IsNullOrWhiteSpace(item.YouTubeVideoId)
            && File.Exists(item.FilePath)).ToList();
        if (waiting.Count == 0)
        {
            SetStatus("STATUS: Selected videos already have publish times, are on YouTube, or have missing files.", true);
            return;
        }
        try
        {
            var start = StartDatePicker.SelectedDate?.Date
                ?? throw new InvalidOperationException("Pilih Start Date untuk menghitung jadwal.");
            AutoScheduleButton.IsEnabled = false;
            SetStatus($"STATUS: Membaca metadata dan menghitung jadwal untuk {waiting.Count} video...");
            var metadataByPath = new Dictionary<string, VideoMetadata>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in waiting)
            {
                try
                {
                    var metadata = await VideoMetadataCodec.ReadAsync(item.FilePath);
                    metadataByPath[item.FilePath] = metadata;
                    if (string.IsNullOrWhiteSpace(item.TargetMarket)) item.TargetMarket = NormalizeMarket(metadata.TargetMarket);
                    if (string.IsNullOrWhiteSpace(item.MarketLanguage)) item.MarketLanguage = metadata.Language;
                    if (string.IsNullOrWhiteSpace(item.PublishDay)) item.PublishDay = metadata.Day;
                    if (item.PublishSlot <= 0) item.PublishSlot = metadata.Slot;
                }
                catch { metadataByPath[item.FilePath] = new VideoMetadata(string.Empty, string.Empty, false); }
            }
            var preview = await BuildSchedulePreviewAsync(waiting, start, metadataByPath);
            _pendingSchedulePreview = preview;
            SchedulePreviewGrid.ItemsSource = preview;
            SchedulePreviewPanel.Visibility = Visibility.Visible;
            foreach (var row in preview)
            {
                var item = waiting.First(candidate => string.Equals(candidate.FileName, row.FileName, StringComparison.OrdinalIgnoreCase));
                item.TargetMarket = row.TargetMarket;
                if (!TryGetPublishDayOfWeek(item.PublishDay, out _) || item.PublishSlot <= 0)
                {
                    var sequence = preview.TakeWhile(other => !ReferenceEquals(other, row)).Count(other => other.TargetMarket == row.TargetMarket);
                    var slots = GetMarketPublishSlots(row.TargetMarket);
                    item.PublishDay = start.AddDays(sequence / slots.Count).ToString("dddd", CultureInfo.GetCultureInfo("id-ID"));
                    item.PublishSlot = sequence % slots.Count + 1;
                }
                item.PublishAt = row.PublishAt;
            }
            _pendingSchedulePreview.Clear();
            PersistUploadQueue();
            UploadScheduleGrid.Items.Refresh();
            UpdateUploadQueueSummary();
            SetStatus($"STATUS: Jadwal WIB terpasang untuk {preview.Count} video. Tinjau tabel sebelum upload.");
            WriteLog($"Auto-Schedule assigned {preview.Count} WIB times from Start Date.");
        }
        catch (InvalidOperationException ex)
        {
            SetStatus("STATUS: " + ex.Message, true);
        }
        finally
        {
            AutoScheduleButton.IsEnabled = true;
            UpdateQueueActionButtons();
        }
    }

    private void SetPublishTime_Click(object sender, RoutedEventArgs e)
    {
        CommitUploadQueueMetadata();
        var targets = UploadScheduleGrid.SelectedItems.Cast<YouTubeUploadItem>().ToList();
        if (targets.Count == 0 && _selectedUploadItem is not null)
            targets.Add(_selectedUploadItem);

        if (targets.Count == 0)
        {
            SetStatus("STATUS: Select at least one video in the queue to set its publish time.", true);
            return;
        }

        var eligible = targets.Where(item => string.IsNullOrWhiteSpace(item.YouTubeVideoId) && File.Exists(item.FilePath)).ToList();
        if (eligible.Count == 0)
        {
            SetStatus("STATUS: Selected videos are already on YouTube or local files are missing.", true);
            return;
        }

        if (PublishDatePicker.SelectedDate is not { } date
            || !TimeOnly.TryParse(PublishTimeBox.Text, CultureInfo.InvariantCulture, out var time))
        {
            SetStatus("STATUS: Enter a valid WIB date and 24-hour time, such as 19:30.", true);
            return;
        }

        var zone = GetWibTimeZone();
        var wallClock = DateTime.SpecifyKind(date.Date.Add(time.ToTimeSpan()), DateTimeKind.Unspecified);
        var scheduled = new DateTimeOffset(wallClock, zone.GetUtcOffset(wallClock));
        if (scheduled <= GetWibNow())
        {
            SetStatus("STATUS: The publish time must be in the future.", true);
            return;
        }

        if (eligible.Count == 1)
        {
            if (_uploadItems.Any(item => !ReferenceEquals(item, eligible[0])
                && item.PublishAt is { } existing && existing == scheduled))
            {
                SetStatus("STATUS: Another video in this local queue already uses that time.", true);
                return;
            }

            eligible[0].PublishAt = scheduled;
            PersistUploadQueue();
            UploadScheduleGrid.Items.Refresh();
            UpdateUploadQueueSummary();
            SetStatus($"STATUS: Publish time saved for {scheduled:MMM d, yyyy h:mm tt} WIB.");
            WriteLog($"Publish time set for {eligible[0].FileName}: {scheduled:yyyy-MM-dd HH:mm} WIB.");
        }
        else
        {
            var occupied = _uploadItems
                .Where(item => item.PublishAt.HasValue && !eligible.Contains(item))
                .Select(item => item.PublishAt!.Value)
                .ToHashSet();

            DateTimeOffset cursor;
            if (!occupied.Contains(scheduled))
            {
                eligible[0].PublishAt = scheduled;
                occupied.Add(scheduled);
                cursor = scheduled;
            }
            else
            {
                var firstSlot = FindNextScheduleSlot(scheduled, occupied);
                eligible[0].PublishAt = firstSlot;
                occupied.Add(firstSlot);
                cursor = firstSlot;
            }

            for (var i = 1; i < eligible.Count; i++)
            {
                var slot = FindNextScheduleSlot(cursor, occupied);
                eligible[i].PublishAt = slot;
                occupied.Add(slot);
                cursor = slot;
            }

            PersistUploadQueue();
            UploadScheduleGrid.Items.Refresh();
            UpdateUploadQueueSummary();
            SetStatus($"STATUS: Assigned publish times to {eligible.Count} videos starting from {eligible[0].PublishAtDisplay}.");
            WriteLog($"Batch publish times set for {eligible.Count} videos starting from {eligible[0].PublishAtDisplay}.");
        }
    }

    private void ClearPublishTime_Click(object sender, RoutedEventArgs e)
    {
        var targets = UploadScheduleGrid.SelectedItems.Cast<YouTubeUploadItem>().ToList();
        if (targets.Count == 0 && _selectedUploadItem is not null)
            targets.Add(_selectedUploadItem);

        if (targets.Count == 0)
        {
            SetStatus("STATUS: Select one or more videos to clear publish time.", true);
            return;
        }

        var clearedCount = 0;
        var onYouTubeCount = 0;
        foreach (var item in targets)
        {
            if (!string.IsNullOrWhiteSpace(item.YouTubeVideoId))
            {
                onYouTubeCount++;
                continue;
            }
            if (item.PublishAt.HasValue)
            {
                item.PublishAt = null;
                clearedCount++;
            }
        }

        if (clearedCount == 0 && onYouTubeCount > 0)
        {
            SetStatus("STATUS: Selected videos are already scheduled on YouTube. Change their publish time in YouTube Studio.", true);
            return;
        }

        PersistUploadQueue();
        UploadScheduleGrid.Items.Refresh();
        UpdateUploadQueueSummary();
        SetStatus($"STATUS: Cleared publish time for {clearedCount} video{(clearedCount == 1 ? "" : "s")}.");
        WriteLog($"Cleared publish time for {clearedCount} video{(clearedCount == 1 ? "" : "s")} from the local queue.");
    }

    private void RemoveUploadQueueItem_Click(object sender, RoutedEventArgs e)
    {
        var selected = UploadScheduleGrid.SelectedItems.Cast<YouTubeUploadItem>().ToList();
        if (selected.Count == 0)
        {
            SetStatus("STATUS: Select one or more queue rows to remove.", true);
            return;
        }
        foreach (var item in selected) _uploadItems.Remove(item);
        _selectedUploadItem = null;
        QueueTitleBox.Clear();
        QueueDescriptionBox.Clear();
        UploadScheduleGrid.SelectedItem = null;
        RefreshQueueNumbers();
        PersistUploadQueue();
        UpdateUploadQueueSummary();
        SetStatus($"STATUS: Removed {selected.Count} row{(selected.Count == 1 ? "" : "s")} from the queue. Video files remain on disk.");
    }

    private void PersistUploadQueue()
    {
        _settings.YouTubeUploadQueue = _uploadItems.ToList();
        SettingsStore.Save(_settings);
    }

    private void RefreshQueueNumbers()
    {
        for (var index = 0; index < _uploadItems.Count; index++)
            _uploadItems[index].QueueNumber = index + 1;
        UploadScheduleGrid.Items.Refresh();
        UpdateSelectAllState();
    }

    private void UpdateUploadQueueSummary()
    {
        if (UploadQueueSummaryText is null) return;
        var selectedItems = _uploadItems.Where(item => item.IsSelected).ToList();
        var scheduled = selectedItems.Count(item => item.PublishAt.HasValue);
        UploadQueueSummaryText.Text = $"{selectedItems.Count} selected · {scheduled} scheduled · times use WIB";
        UploadEmptyStateText.Visibility = _uploadItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateQueueActionButtons();
    }

    private void UpdateSelectAllState()
    {
        if (SelectAllUploadCheckBox is null) return;
        var selected = _uploadItems.Count(item => item.IsSelected);
        _updatingSelection = true;
        SelectAllUploadCheckBox.IsChecked = selected == 0 ? false : selected == _uploadItems.Count ? true : null;
        _updatingSelection = false;
    }

    private void UpdateQueueActionButtons()
    {
        if (UploadScheduleGrid is null || UploadDisabledButton is null) return;
        var busy = _youtubeCts is not null;
        var selected = _uploadItems.Where(item => item.IsSelected).ToList();
        var ready = selected.Count > 0 && selected.All(item =>
            File.Exists(item.FilePath)
            && !string.IsNullOrWhiteSpace(item.Title)
            && item.Title.Length <= 100
            && item.Description.Length <= 5000
            && item.PublishAt is { } publishAt
            && publishAt > DateTimeOffset.UtcNow
            && string.IsNullOrWhiteSpace(item.YouTubeVideoId));
        UploadDisabledButton.IsEnabled = _youtubeService is not null && (ready || _pendingSchedulePreview.Count > 0) && !busy;
        UploadDisabledButton.ToolTip = _youtubeService is null
            ? "Connect a YouTube channel to enable scheduled uploads."
            : ready
                ? "Upload selected videos as Private and publish them at their scheduled WIB times."
                : "Select videos with a local file, title, description within limits, and a future publish time.";
        YouTubeConnectionButton.Content = _youtubeService is null ? "CONNECT YOUTUBE" : "DISCONNECT YOUTUBE";
        YouTubeConnectionStatusText.Text = _youtubeService is null
            ? "Not connected. Connect a YouTube channel to upload scheduled videos."
            : "Connected. Selected videos will upload as Private and publish at their scheduled WIB times.";
        AddQueueVideosButton.IsEnabled = !busy;
        ImportQueueMetadataButton.IsEnabled = !busy;
        MoveQueueUpButton.IsEnabled = !busy && UploadScheduleGrid.SelectedItems.Count > 0;
        MoveQueueDownButton.IsEnabled = !busy && UploadScheduleGrid.SelectedItems.Count > 0;
        RemoveUploadQueueItemButton.IsEnabled = !busy && UploadScheduleGrid.SelectedItems.Count > 0;
        SelectAllUploadCheckBox.IsEnabled = !busy;
        UploadScheduleGrid.IsReadOnly = busy;
        var canEditMetadata = !busy && _selectedUploadItem is not null
            && string.IsNullOrWhiteSpace(_selectedUploadItem.YouTubeVideoId);
        QueueTitleBox.IsEnabled = canEditMetadata;
        QueueDescriptionBox.IsEnabled = canEditMetadata;
        ResetQueueMetadataButton.IsEnabled = canEditMetadata && _selectedUploadItem?.HasEmbeddedMetadata == true;
        PublishDatePicker.IsEnabled = canEditMetadata;
        PublishTimeBox.IsEnabled = canEditMetadata;
        AutoScheduleButton.IsEnabled = !busy;
        SetPublishTimeButton.IsEnabled = !busy && _selectedUploadItem is not null && string.IsNullOrWhiteSpace(_selectedUploadItem.YouTubeVideoId);
        ClearPublishTimeButton.IsEnabled = !busy && _selectedUploadItem is not null && string.IsNullOrWhiteSpace(_selectedUploadItem.YouTubeVideoId);
        YouTubeConnectionButton.IsEnabled = !busy;
    }

    private static DateTimeOffset GetWibNow() => TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, GetWibTimeZone());

    private static TimeZoneInfo GetWibTimeZone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("SE Asia Standard Time"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.Local; }
        catch (InvalidTimeZoneException) { return TimeZoneInfo.Local; }
    }

    private DateTimeOffset FindNextScheduleSlot(DateTimeOffset after, HashSet<DateTimeOffset> occupied) =>
        FindNextScheduleSlot(after, occupied, GetMarketPublishSlots("ID"), GetMarketPublishSlots("ID"));

    private static DateTimeOffset FindNextScheduleSlot(
        DateTimeOffset after,
        HashSet<DateTimeOffset> occupied,
        IReadOnlyList<TimeOnly> weekdaySlots,
        IReadOnlyList<TimeOnly> weekendSlots)
    {
        var zone = GetWibTimeZone();
        var now = GetWibNow();
        var minTime = after > now ? after : now;
        var localStart = TimeZoneInfo.ConvertTime(minTime, zone).Date;
        for (var dayOffset = 0; dayOffset < 366; dayOffset++)
        {
            var date = localStart.AddDays(dayOffset);
            var slots = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday
                ? weekendSlots
                : weekdaySlots;
            foreach (var slot in slots)
            {
                var wallClock = DateTime.SpecifyKind(date.Add(slot.ToTimeSpan()), DateTimeKind.Unspecified);
                var candidate = new DateTimeOffset(wallClock, zone.GetUtcOffset(wallClock));
                if (candidate <= after || candidate <= now || occupied.Contains(candidate)) continue;
                return candidate;
            }
        }
        throw new InvalidOperationException("Tidak ditemukan slot publikasi kosong untuk 12 bulan ke depan.");
    }

    private DateTimeOffset FindNextCategoryScheduleSlot(string dayName, int slotNumber, HashSet<DateTimeOffset> occupied)
    {
        if (!TryGetPublishDayOfWeek(dayName, out var targetDay))
            throw new InvalidOperationException($"Hari publikasi '{dayName}' tidak valid.");
        var times = GetMarketPublishSlots("ID");
        if (slotNumber < 1 || slotNumber > times.Count)
            throw new InvalidOperationException($"Slot {slotNumber} is not configured for {dayName}.");

        var zone = GetWibTimeZone();
        var now = GetWibNow();
        var localToday = TimeZoneInfo.ConvertTime(now, zone).Date;
        for (var dayOffset = 0; dayOffset < 366; dayOffset++)
        {
            var date = localToday.AddDays(dayOffset);
            if (date.DayOfWeek != targetDay) continue;
            var wallClock = DateTime.SpecifyKind(date.Add(times[slotNumber - 1].ToTimeSpan()), DateTimeKind.Unspecified);
            var candidate = new DateTimeOffset(wallClock, zone.GetUtcOffset(wallClock));
            if (candidate <= now || occupied.Contains(candidate)) continue;
            return candidate;
        }
        throw new InvalidOperationException($"Tidak ditemukan jadwal kosong untuk {dayName}_Slot_{slotNumber} dalam 12 bulan ke depan.");
    }

    private static bool TryGetPublishDayOfWeek(string? dayName, out DayOfWeek day)
    {
        day = (dayName ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "senin" => DayOfWeek.Monday,
            "selasa" => DayOfWeek.Tuesday,
            "rabu" => DayOfWeek.Wednesday,
            "kamis" => DayOfWeek.Thursday,
            "jumat" or "jum'at" => DayOfWeek.Friday,
            "sabtu" => DayOfWeek.Saturday,
            "minggu" => DayOfWeek.Sunday,
            _ => (DayOfWeek)(-1)
        };
        return (int)day >= 0;
    }

    private string? GetSlotCompatibilityWarning(ClipperJobManifest manifest, IReadOnlyCollection<ClipCandidate> clips)
    {
        if (manifest.RequestedSlotCount is not { } requested || !clips.Any(clip => clip.PublishSlot > 0)) return null;
        var days = clips.Where(clip => !string.IsNullOrWhiteSpace(clip.PublishDay)).Select(clip => clip.PublishDay)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var dayName in days)
        {
            if (!TryGetPublishDayOfWeek(dayName, out var day)) continue;
            var configured = GetMarketPublishSlots(NormalizeMarket(manifest.TargetMarket) is "US" ? "US" : "ID").Count;
            if (requested > configured)
                return $"This manifest requests {requested} daily slot(s), but Clipper98 currently has {configured} time(s) configured for {dayName}. Add the missing time(s) manually under CUSTOMIZE SLOTS. Rendering will still work; Auto-Schedule will wait until the needed slots are configured.";
        }
        return null;
    }

    private static readonly TimeOnly[] DefaultUsPublishSlots = [new(7, 30), new(20, 0), new(2, 0)];
    private static readonly TimeOnly[] DefaultIdPublishSlots = [new(11, 30), new(16, 30), new(19, 0)];

    private List<SchedulePreviewRow> BuildSchedulePreview(IReadOnlyList<YouTubeUploadItem> items, DateTime startDate)
    {
        var scheduled = new List<SchedulePreviewRow>();
        var categoryOccurrences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var marketSequence = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            if (!TryResolveMarket(item, out var market))
                throw new InvalidOperationException($"Market video '{item.FileName}' tidak ditemukan.");

            var day = item.PublishDay;
            var slot = item.PublishSlot;
            if (string.IsNullOrWhiteSpace(day) || slot <= 0)
            {
                var marketSlots = GetMarketPublishSlots(market);
                marketSequence.TryGetValue(market, out var sequence);
                marketSequence[market] = sequence + 1;
                var linearIndex = sequence;
                day = startDate.AddDays(linearIndex / marketSlots.Count).ToString("dddd", CultureInfo.GetCultureInfo("id-ID"));
                slot = linearIndex % marketSlots.Count + 1;
            }
            if (!TryGetPublishDayOfWeek(day, out var targetDay))
                throw new InvalidOperationException($"Hari '{day}' untuk {item.FileName} tidak valid.");

            var key = $"{market}|{targetDay}|{slot}";
            categoryOccurrences.TryGetValue(key, out var occurrence);
            categoryOccurrences[key] = occurrence + 1;
            var targetDate = startDate.Date.AddDays(((int)targetDay - (int)startDate.DayOfWeek + 7) % 7 + occurrence * 7);
            var slotTime = GetMarketSlotTime(market, slot);
            if (slot > GetMarketPublishSlots(market).Count)
            {
                var dayOffset = (int)Math.Floor(slotTime.ToTimeSpan().TotalHours / 24);
                targetDate = targetDate.AddDays(dayOffset);
                slotTime = slotTime.AddHours(-24 * dayOffset);
            }
            var wallClock = DateTime.SpecifyKind(targetDate.Add(slotTime.ToTimeSpan()), DateTimeKind.Unspecified);
            var publishAt = new DateTimeOffset(wallClock, TimeSpan.FromHours(7));
            if (publishAt <= GetWibNow())
                throw new InvalidOperationException($"Jadwal {item.FileName} ({targetDate:yyyy-MM-dd} {slotTime:HH\\:mm} WIB) sudah lewat. Geser Start Date ke hari berikutnya.");

            scheduled.Add(new SchedulePreviewRow(item, market, publishAt));
        }
        return scheduled;
    }

    private Task<List<SchedulePreviewRow>> BuildSchedulePreviewAsync(IReadOnlyList<YouTubeUploadItem> items, DateTime startDate, IReadOnlyDictionary<string, VideoMetadata> metadataByPath)
    {
        var resolved = new List<YouTubeUploadItem>(items.Count);
        foreach (var item in items)
        {
            var metadata = metadataByPath.GetValueOrDefault(item.FilePath);
            var market = NormalizeMarket(item.TargetMarket);
            if (market.Length == 0 && metadata is not null) market = NormalizeMarket(metadata.TargetMarket);
            if (market.Length == 0) market = NormalizeMarket(MarketFromLanguage(item.MarketLanguage));
            if (market.Length == 0 && metadata is not null) market = NormalizeMarket(MarketFromLanguage(metadata.Language));
            if (market.Length == 0) market = NormalizeMarket(MarketFromChannelProfile(_settings.LastYouTubeChannelTitle));
            if (market.Length == 0)
                throw new InvalidOperationException($"Market video '{item.FileName}' belum terdeteksi. Isi target_market: US atau ID di manifest.");
            var day = item.PublishDay;
            var slot = item.PublishSlot;
            if (string.IsNullOrWhiteSpace(day) && metadata is not null) day = metadata.Day;
            if (slot <= 0 && metadata is not null) slot = metadata.Slot;
            resolved.Add(new YouTubeUploadItem
            {
                FilePath = item.FilePath,
                ClipName = item.ClipName,
                PublishDay = day,
                PublishSlot = slot,
                TargetMarket = market,
                MarketLanguage = item.MarketLanguage
            });
        }
        return Task.Run(() => BuildSchedulePreview(resolved, startDate));
    }

    private bool TryResolveMarket(YouTubeUploadItem item, out string market)
    {
        market = NormalizeMarket(item.TargetMarket);
        if (market.Length > 0) return true;
        market = NormalizeMarket(MarketFromLanguage(item.MarketLanguage));
        if (market.Length > 0) { item.TargetMarket = market; return true; }
        var activeProfile = NormalizeMarket(MarketFromChannelProfile(_settings.LastYouTubeChannelTitle));
        if (activeProfile.Length > 0) { item.TargetMarket = activeProfile; market = activeProfile; return true; }
        return false;
    }

    private static string NormalizeMarket(string? value)
    {
        if (string.Equals(value?.Trim(), "US", StringComparison.OrdinalIgnoreCase)) return "US";
        if (string.Equals(value?.Trim(), "ID", StringComparison.OrdinalIgnoreCase)) return "ID";
        return string.Empty;
    }

    private static string MarketFromLanguage(string? language)
    {
        var code = (language ?? string.Empty).Trim().ToLowerInvariant().Replace('_', '-');
        if (code is "id" or "id-id" or "in") return "ID";
        if (code.StartsWith("en-us", StringComparison.Ordinal) || code == "en") return "US";
        return string.Empty;
    }

    private static string MarketFromChannelProfile(string? profile)
    {
        var value = (profile ?? string.Empty).ToLowerInvariant();
        if (value.Contains("youtube.com/@") && (value.Contains("-us") || value.Contains("usa"))) return "US";
        if (value.Contains("youtube.com/@") && (value.Contains("-id") || value.Contains("indo"))) return "ID";
        return string.Empty;
    }

    private IReadOnlyList<TimeOnly> GetMarketPublishSlots(string market)
    {
        var custom = market == "US" ? _settings.CustomUsPublishSlots : _settings.CustomIdPublishSlots;
        var parsed = ParseSlotList(custom);
        return parsed.Count > 0 ? parsed : market == "US" ? DefaultUsPublishSlots : DefaultIdPublishSlots;
    }

    private TimeOnly GetMarketSlotTime(string market, int slot)
    {
        var slots = GetMarketPublishSlots(market);
        if (slot <= slots.Count) return slots[slot - 1];
        var interval = Math.Clamp(_settings.AdditionalSlotIntervalHours, 1, 24);
        var baseTime = slots.Count > 0 ? slots[^1] : TimeOnly.MinValue;
        return baseTime.AddHours((slot - slots.Count) * interval);
    }

    private void StartDatePicker_SelectedDateChanged(object sender, SelectionChangedEventArgs e) { }

    private static List<TimeOnly> ParseSlotList(IEnumerable<string> slots)
    {
        var result = new List<TimeOnly>();
        foreach (var s in slots)
        {
            if (TimeOnly.TryParse(s.Trim(), CultureInfo.InvariantCulture, out var t))
                result.Add(t);
        }
        return result.Distinct().OrderBy(t => t).ToList();
    }

    private static List<TimeOnly> ParseSlotInputString(string input, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Slot waktu tidak boleh kosong.";
            return [];
        }

        var parts = input.Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            error = "Masukkan minimal 1 slot waktu.";
            return [];
        }

        var parsed = new List<TimeOnly>();
        foreach (var p in parts)
        {
            if (!TimeOnly.TryParse(p, CultureInfo.InvariantCulture, out var time))
            {
                error = $"Format waktu tidak valid: '{p}'. Gunakan format 24 jam seperti 06:30 atau 19:30.";
                return [];
            }
            parsed.Add(time);
        }

        return parsed.Distinct().OrderBy(t => t).ToList();
    }

    private static string FormatSlotsForDisplay(string prefix, IReadOnlyList<TimeOnly> slots)
    {
        var times = slots.Select(s =>
        {
            var dt = DateTime.Today.Add(s.ToTimeSpan());
            return dt.ToString("h:mm tt", CultureInfo.InvariantCulture);
        });
        return $"{prefix}  {string.Join(" · ", times)}";
    }

    private void UpdatePublishSlotsSummary()
    {
        if (UsSlotsSummaryText is not null)
            UsSlotsSummaryText.Text = FormatSlotsForDisplay("US", GetMarketPublishSlots("US"));
        if (IdSlotsSummaryText is not null)
            IdSlotsSummaryText.Text = FormatSlotsForDisplay("ID", GetMarketPublishSlots("ID"));
    }

    private void CustomizeSlots_Click(object sender, RoutedEventArgs e)
    {
        UsSlotsBox.Text = string.Join(", ", GetMarketPublishSlots("US").Select(t => t.ToString("HH:mm")));
        IdSlotsBox.Text = string.Join(", ", GetMarketPublishSlots("ID").Select(t => t.ToString("HH:mm")));
        AdditionalSlotIntervalBox.Text = Math.Clamp(_settings.AdditionalSlotIntervalHours, 1, 24).ToString(CultureInfo.InvariantCulture);
        CustomSlotsPanel.Visibility = Visibility.Visible;
    }

    private void CloseSlotsPanel_Click(object sender, RoutedEventArgs e)
    {
        CustomSlotsPanel.Visibility = Visibility.Collapsed;
    }

    private void SaveSlots_Click(object sender, RoutedEventArgs e)
    {
        var usSlots = ParseSlotInputString(UsSlotsBox.Text, out var usError);
        if (usError is not null)
        {
            SetStatus($"STATUS: US: {usError}", true);
            return;
        }

        var idSlots = ParseSlotInputString(IdSlotsBox.Text, out var idError);
        if (idError is not null)
        {
            SetStatus($"STATUS: ID: {idError}", true);
            return;
        }
        if (usSlots.Count < 3 || idSlots.Count < 3)
        { SetStatus("STATUS: US dan ID harus memiliki setidaknya tiga slot.", true); return; }
        if (!int.TryParse(AdditionalSlotIntervalBox.Text, out var interval) || interval is < 1 or > 24)
        { SetStatus("STATUS: Interval slot tambahan harus 1–24 jam.", true); return; }

        _settings.CustomUsPublishSlots = usSlots.Select(t => t.ToString("HH:mm")).ToList();
        _settings.CustomIdPublishSlots = idSlots.Select(t => t.ToString("HH:mm")).ToList();
        _settings.AdditionalSlotIntervalHours = interval;
        SettingsStore.Save(_settings);

        UpdatePublishSlotsSummary();
        CustomSlotsPanel.Visibility = Visibility.Collapsed;
        SetStatus($"STATUS: Preset US/ID dan interval {interval} jam berhasil disimpan.");
        WriteLog($"Market publish presets updated: US {usSlots.Count}, ID {idSlots.Count}, extra interval {interval}h.");
    }

    private void ResetDefaultSlots_Click(object sender, RoutedEventArgs e)
    {
        _settings.CustomWeekdaySlots.Clear();
        _settings.CustomWeekendSlots.Clear();
        _settings.CustomUsPublishSlots.Clear();
        _settings.CustomIdPublishSlots.Clear();
        _settings.AdditionalSlotIntervalHours = 3;
        SettingsStore.Save(_settings);

        UsSlotsBox.Text = string.Join(", ", DefaultUsPublishSlots.Select(t => t.ToString("HH:mm")));
        IdSlotsBox.Text = string.Join(", ", DefaultIdPublishSlots.Select(t => t.ToString("HH:mm")));
        AdditionalSlotIntervalBox.Text = "3";
        UpdatePublishSlotsSummary();
        SetStatus("STATUS: Slot publikasi dikembalikan ke default bawaan.");
    }

    private void SetupButton_Click(object sender, RoutedEventArgs e)
    {
        var models = Path.Combine(AppContext.BaseDirectory, "tools", "models");
        var checks = new[]
        {
            ("yt-dlp.exe", ProcessRunner.FindTool("yt-dlp") is not null),
            ("Node.js for YouTube", ProcessRunner.FindTool("node") is not null || ProcessRunner.FindCommand("node") is not null),
            ("ffmpeg.exe", ProcessRunner.FindTool("ffmpeg") is not null),
            ("whisper-cli.exe", ProcessRunner.FindTool("whisper-cli") is not null),
            ("Whisper Large-v3-Turbo", File.Exists(Path.Combine(models, "ggml-large-v3-turbo.bin"))),
            ("Face detection model", File.Exists(Path.Combine(models, "haarcascade_frontalface_default.xml"))),
            ("OpenCV native runtime", File.Exists(Path.Combine(AppContext.BaseDirectory, "OpenCvSharpExtern.dll")) || File.Exists(Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "OpenCvSharpExtern.dll"))),
            ("PNG frame", string.IsNullOrWhiteSpace(_settings.FramePngPath) || File.Exists(_settings.FramePngPath))
        };
        var report = string.Join(Environment.NewLine, checks.Select(item => $"{item.Item1}: {(item.Item2 ? "OK" : "Missing")}"));
        var downloadable = new HashSet<string>(StringComparer.Ordinal)
        {
            "yt-dlp.exe", "Node.js for YouTube", "ffmpeg.exe", "whisper-cli.exe", "Whisper Large-v3-Turbo", "Face detection model"
        };
        var missing = checks.Where(item => !item.Item2 && downloadable.Contains(item.Item1)).Select(item => item.Item1).ToList();
        new SetupWindow(report, missing, _settings) { Owner = this }.ShowDialog();
    }
    private async void UrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var url = _manifest?.Source?.Url?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(url) || !IsYouTubeUrl(url))
        {
            _thumbnailCts?.Cancel();
            PreviewBackdrop.Source = null;
            PreviewFullFrame.Source = null;
            PreviewBackdrop.Effect = null;
            PreviewThumbnailImage.Source = null;
            PreviewPlaceholder.Visibility = Visibility.Visible;
            UpdatePreview();
            return;
        }
        var id = YouTubeVideoId(url);
        if (id.Length > 0) await LoadYouTubeThumbnailAsync(id);
        ScheduleThumbnailPreview();
    }

    private async Task LoadYouTubeThumbnailAsync(string videoId)
    {
        _thumbnailCts?.Cancel();
        _thumbnailCts?.Dispose();
        var cts = new CancellationTokenSource();
        _thumbnailCts = cts;
        try
        {
            await Task.Delay(350, cts.Token);
            var bytes = await PreviewHttpClient.GetByteArrayAsync($"https://i.ytimg.com/vi/{Uri.EscapeDataString(videoId)}/hqdefault.jpg", cts.Token);
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            if (cts.IsCancellationRequested) return;
            PreviewBackdrop.Source = bitmap;
            PreviewFullFrame.Source = bitmap;
            PreviewPlaceholder.Visibility = Visibility.Collapsed;
            UpdatePreview();
            ScheduleThumbnailPreview();
        }
        catch (OperationCanceledException) { }
        catch
        {
            if (ReferenceEquals(_thumbnailCts, cts))
                PreviewPlaceholder.Visibility = Visibility.Visible;
        }
    }

    private void FrameUploadButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Select a transparent 1080 x 1920 PNG frame",
            Filter = "Transparent PNG (*.png)|*.png",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ValidateFramePng(dialog.FileName);
            _settings.FramePngPath = dialog.FileName;
            SettingsStore.Save(_settings);
            FramePathText.Text = dialog.FileName;
            LoadFramePreview();
            WriteLog("PNG frame applied to preview and render: " + dialog.FileName);
        }
        catch (Exception ex)
        {
            SetStatus("STATUS: The PNG frame is invalid.", true);
            WpfMessageBox.Show(ex.Message, "PNG frame", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ImportFontButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Import a subtitle font",
            Filter = "Font TrueType/OpenType (*.ttf;*.otf)|*.ttf;*.otf",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var importedPath = SubtitleFonts.Import(dialog.FileName);
            var options = SubtitleFonts.LoadOptions();
            FontBox.ItemsSource = options;
            var importedOption = options.FirstOrDefault(option =>
                string.Equals(option.FilePath, importedPath, StringComparison.OrdinalIgnoreCase));
            FontBox.SelectedItem = importedOption;
            UpdatePreview();
            WriteLog($"Font imported: {importedOption?.FamilyName ?? Path.GetFileName(importedPath)} ({Path.GetFileName(importedPath)})");
        }
        catch (Exception ex)
        {
            SetStatus("STATUS: The font file could not be imported.", true);
            WpfMessageBox.Show(this, ex.Message, "Import font", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void FontBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_windowReady || FontBox.SelectedItem is not SubtitleFontOption) return;
        UpdatePreview();
        SaveEditorAndThumbnailPreferences();
    }

    private void FrameRemoveButton_Click(object sender, RoutedEventArgs e)
    {
        _settings.FramePngPath = string.Empty;
        SettingsStore.Save(_settings);
        PreviewFrame.Source = null;
        FramePathText.Text = "No frame selected";
        WriteLog("PNG frame removed from the preview and render.");
    }

    private void LoadFramePreview()
    {
        if (string.IsNullOrWhiteSpace(_settings.FramePngPath) || !File.Exists(_settings.FramePngPath))
        {
            PreviewFrame.Source = null;
            return;
        }
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(_settings.FramePngPath, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        PreviewFrame.Source = bitmap;
    }

    private static void ValidateFramePng(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0) throw new InvalidDataException("The PNG does not contain a readable image frame.");
        var frame = decoder.Frames[0];
        if (frame.PixelWidth != 1080 || frame.PixelHeight != 1920)
            throw new InvalidDataException($"The frame must be 1080 x 1920 pixels. This file is {frame.PixelWidth} x {frame.PixelHeight}.");
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] < 255) return;
        throw new InvalidDataException("The PNG frame must contain transparent areas so the video remains visible.");
    }

    private void PresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingClipControls || !IsLoaded) return;
        if (PresetBox.SelectedItem is ComboBoxItem selected
            && selected.Tag?.ToString() is { } tag
            && tag.StartsWith("saved:", StringComparison.Ordinal))
        {
            var name = tag[6..];
            var saved = _settings.SubtitlePresets.FirstOrDefault(preset =>
                preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (saved is not null)
            {
                PresetNameBox.Text = saved.Name;
                ApplyCaptionStyle(saved.Style);
            }
        }
        else switch (PresetBox.SelectedIndex)
        {
            case 1:
                SetFontFamily("Segoe UI"); SetCombo(FontStyleBox, "bold"); SetCombo(TextColorBox, "White"); FontSizeSlider.Value = 80; OutlineSlider.Value = 3; SetCombo(AnimationStyleBox, "none"); break;
            case 2:
                SetFontFamily("Segoe UI"); SetCombo(FontStyleBox, "bold"); SetCombo(TextColorBox, "White"); FontSizeSlider.Value = 120; OutlineSlider.Value = 6; SetCombo(AnimationStyleBox, "highlight"); SetCombo(HighlightColorBox, "Yellow"); break;
            default:
                SetFontFamily("Segoe UI"); SetCombo(FontStyleBox, "bold"); SetCombo(TextColorBox, "White"); FontSizeSlider.Value = 100; OutlineSlider.Value = 5; SetCombo(AnimationStyleBox, "highlight"); SetCombo(HighlightColorBox, "Yellow"); break;
        }
        UpdatePresetDeleteButton();
        UpdatePreview();
        SaveEditorAndThumbnailPreferences();
    }

    private void ScheduleThumbnailPreview() { }

    private void UpdatePresetDeleteButton()
    {
        if (DeletePresetButton is null || PresetBox is null) return;
        var tag = (PresetBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        DeletePresetButton.IsEnabled = tag.StartsWith("saved:", StringComparison.Ordinal) && _cts is null;
    }

    private void LoadSavedSubtitlePresets(string? selectName = null)
    {
        if (PresetBox is null) return;
        _settings.SubtitlePresets ??= [];
        var wasUpdating = _updatingClipControls;
        _updatingClipControls = true;

        var selectedTag = (PresetBox.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        PresetBox.Items.Clear();
        PresetBox.Items.Add(new ComboBoxItem { Content = "CapCut Default (100px, Highlight)", Tag = "builtin:0" });
        PresetBox.Items.Add(new ComboBoxItem { Content = "Clean Classic (80px, Static)", Tag = "builtin:1" });
        PresetBox.Items.Add(new ComboBoxItem { Content = "Big Bold (120px, Highlight)", Tag = "builtin:2" });
        foreach (var preset in _settings.SubtitlePresets.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            PresetBox.Items.Add(new ComboBoxItem { Content = $"[Saved] {preset.Name}", Tag = "saved:" + preset.Name });
        }

        if (!string.IsNullOrWhiteSpace(selectName))
            SetCombo(PresetBox, "saved:" + selectName);
        else if (!string.IsNullOrWhiteSpace(selectedTag))
            SetCombo(PresetBox, selectedTag);
        else
            PresetBox.SelectedIndex = 0;

        _updatingClipControls = wasUpdating;
        UpdatePresetDeleteButton();
    }

    private void CustomSubtitlePresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e) { }

    private void SaveSubtitlePresetButton_Click(object sender, RoutedEventArgs e)
    {
        var name = PresetNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetStatus("STATUS: Enter a preset name first.", true);
            return;
        }

        _settings.SubtitlePresets ??= [];
        var existing = _settings.SubtitlePresets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var style = CopyStyle(ReadStyle());
        if (existing is not null)
        {
            existing.Name = name;
            existing.Style = style;
        }
        else
        {
            _settings.SubtitlePresets.Add(new SubtitleStylePreset { Name = name, Style = style });
        }

        SettingsStore.Save(_settings);
        LoadSavedSubtitlePresets(name);
        SetStatus($"STATUS: Preset \"{name}\" saved.");
    }

    private void DeleteSubtitlePresetButton_Click(object sender, RoutedEventArgs e)
    {
        var tag = (PresetBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        if (!tag.StartsWith("saved:", StringComparison.Ordinal)) return;
        var selectedName = tag[6..];
        if (string.IsNullOrWhiteSpace(selectedName)) return;

        _settings.SubtitlePresets.RemoveAll(p => p.Name.Equals(selectedName, StringComparison.OrdinalIgnoreCase));
        SettingsStore.Save(_settings);
        PresetNameBox.Text = string.Empty;
        LoadSavedSubtitlePresets();
        SetStatus($"STATUS: Preset \"{selectedName}\" deleted.");
    }

    private void SubtitlePresetBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        SettingsStore.Save(_settings);
        UpdatePreview();
        ScheduleThumbnailPreview();
    }

    private void ApplyCaptionStyle(CaptionStyle style)
    {
        var font = FontBox.Items.OfType<SubtitleFontOption>().FirstOrDefault(option =>
            !string.IsNullOrWhiteSpace(style.FontFilePath)
            && string.Equals(option.FilePath, style.FontFilePath, StringComparison.OrdinalIgnoreCase));
        if (font is not null) FontBox.SelectedItem = font;
        else SetFontFamily(style.FontName);
        FontSizeSlider.Value = Math.Clamp(style.FontSize, (int)FontSizeSlider.Minimum, (int)FontSizeSlider.Maximum);
        SetColorChoice(TextColorBox, TextColorHexBox, style.TextColor);
        SetColorChoice(HighlightColorBox, HighlightColorHexBox, style.HighlightColor);
        SetCombo(HighlightModeBox, style.HighlightMode);
        OutlineSlider.Value = Math.Clamp(style.Outline, (int)OutlineSlider.Minimum, (int)OutlineSlider.Maximum);
        LetterSpacingSlider.Value = Math.Clamp(style.LetterSpacing, LetterSpacingSlider.Minimum, LetterSpacingSlider.Maximum);
        LineSpacingSlider.Value = Math.Clamp(style.LineSpacing, (int)LineSpacingSlider.Minimum, (int)LineSpacingSlider.Maximum);
        SetCombo(AnimationStyleBox, style.HighlightEnabled ? "highlight" : "none");
        SetCombo(MaxLinesBox, style.WordByWord ? "word" : style.MaxLines.ToString());
        SetCombo(TextCaseBox, style.TextCase);
        if (SubtitleGlowCheckBox is not null) SubtitleGlowCheckBox.IsChecked = style.GlowEnabled;
        PositionYSlider.Value = Math.Clamp(style.PositionY, (int)PositionYSlider.Minimum, (int)PositionYSlider.Maximum);
    }

    private void ApplyThumbnailHookStyle(ThumbnailHookStyle style)
    {
        if (style is null) style = new ThumbnailHookStyle();
        var wasUpdating = _updatingClipControls;
        _updatingClipControls = true;
        SetThumbnailFont(string.IsNullOrWhiteSpace(style.FontName) ? "Anton" : style.FontName, style.FontFilePath);
        ThumbnailHookEnabledCheckBox.IsChecked = style.HookEnabled;
        SetCombo(OpeningAnimationPresetBox, string.IsNullOrWhiteSpace(style.OpeningAnimationPreset) ? "pop" : style.OpeningAnimationPreset);
        SetCombo(OpeningTransitionPresetBox, string.IsNullOrWhiteSpace(style.OpeningTransitionPreset) ? "smoothleft" : style.OpeningTransitionPreset);
        ThumbnailFontSizeSlider.Value = Math.Clamp(style.FontSize, (int)ThumbnailFontSizeSlider.Minimum, (int)ThumbnailFontSizeSlider.Maximum);
        ThumbnailFirstLineColorBox.Text = style.FirstLineColor;
        ThumbnailSecondLineColorBox.Text = style.SecondLineColor;
        ThumbnailBadgeCheckBox.IsChecked = style.BadgeEnabled;
        SetCombo(ThumbnailBadgeShapeBox, string.IsNullOrWhiteSpace(style.BadgeShape) ? "rounded" : style.BadgeShape);
        ThumbnailBadgeColorBox.Text = style.BadgeColor;
        ThumbnailPositionSlider.Value = Math.Clamp(style.PositionY, (int)ThumbnailPositionSlider.Minimum, (int)ThumbnailPositionSlider.Maximum);
        _updatingClipControls = wasUpdating;
        _settings.ThumbnailHookStyle = CopyThumbnailHookStyle(style);
        _settings.ThumbnailFontName = style.FontName;
        UpdateThumbnailStyleLabels();
        UpdateThumbnailStyleControlStates();
        UpdatePreview();
    }

    private static ThumbnailHookStyle CopyThumbnailHookStyle(ThumbnailHookStyle style) => new()
    {
        FontName = style.FontName,
        FontFilePath = style.FontFilePath,
        HookEnabled = style.HookEnabled,
        FontSize = style.FontSize,
        FirstLineColor = style.FirstLineColor,
        SecondLineColor = style.SecondLineColor,
        OutlineColor = style.OutlineColor,
        OutlineSize = style.OutlineSize,
        ShadowEnabled = style.ShadowEnabled,
        ShadowColor = style.ShadowColor,
        ShadowBlur = style.ShadowBlur,
        ShadowOffset = style.ShadowOffset,
        ShadowOpacity = style.ShadowOpacity,
        BadgeEnabled = style.BadgeEnabled,
        BadgeColor = style.BadgeColor,
        BadgeShape = style.BadgeShape,
        LineSpacing = style.LineSpacing,
        PositionY = style.PositionY,
        OpeningAnimationPreset = style.OpeningAnimationPreset,
        OpeningTransitionPreset = style.OpeningTransitionPreset
    };

    private ThumbnailHookStyle ReadThumbnailHookStyle() => new()
    {
        FontName = (ThumbnailFontBox?.SelectedItem as SubtitleFontOption)?.FamilyName ?? "Anton",
        FontFilePath = (ThumbnailFontBox?.SelectedItem as SubtitleFontOption)?.FilePath ?? string.Empty,
        HookEnabled = ThumbnailHookEnabledCheckBox?.IsChecked == true,
        FontSize = (int)(ThumbnailFontSizeSlider?.Value ?? 128),
        FirstLineColor = ReadHexColor(ThumbnailFirstLineColorBox, "#FFFFFF"),
        SecondLineColor = ReadHexColor(ThumbnailSecondLineColorBox, "#FFF000"),
        OutlineColor = "#000000",
        OutlineSize = 10,
        ShadowEnabled = true,
        ShadowColor = "#000000",
        ShadowBlur = 7,
        ShadowOffset = 5,
        ShadowOpacity = 0.8,
        BadgeEnabled = ThumbnailBadgeCheckBox?.IsChecked == true,
        BadgeColor = ReadHexColor(ThumbnailBadgeColorBox, "#D9232E"),
        BadgeShape = SelectedText(ThumbnailBadgeShapeBox, "rounded"),
        LineSpacing = 8,
        PositionY = (int)(ThumbnailPositionSlider?.Value ?? 565),
        OpeningAnimationPreset = SelectedText(OpeningAnimationPresetBox, "pop"),
        OpeningTransitionPreset = SelectedText(OpeningTransitionPresetBox, "smoothleft")
    };

    private static string ReadHexColor(System.Windows.Controls.TextBox? box, string fallback)
    {
        var value = box?.Text.Trim() ?? fallback;
        return System.Text.RegularExpressions.Regex.IsMatch(value, @"^#[0-9A-Fa-f]{6}$")
            ? value.ToUpperInvariant()
            : fallback;
    }

    private void ThumbnailStyle_Changed(object sender, RoutedEventArgs e)
    {
        if (!_windowReady || _updatingClipControls) return;
        var style = ReadThumbnailHookStyle();
        _settings.ThumbnailHookStyle = style;
        _settings.ThumbnailFontName = style.FontName;
        SettingsStore.Save(_settings);
        UpdateThumbnailStyleLabels();
        UpdateThumbnailStyleControlStates();
        if (SelectedText(PreviewModeBox, "thumbnail") != "thumbnail")
            SetCombo(PreviewModeBox, "thumbnail");
        UpdatePreview();
        ScheduleThumbnailPreview();
    }

    private void UpdateThumbnailStyleLabels()
    {
        var style = ReadThumbnailHookStyle();
        ThumbnailFontSizeLabel.Text = $"{style.FontSize} px";
        ThumbnailPositionLabel.Text = $"{style.PositionY} / 1920 px";
    }

    private void UpdateThumbnailStyleControlStates()
    {
        var hasHook = ThumbnailHookEnabledCheckBox.IsChecked == true;
        ThumbnailHookBox.IsEnabled = hasHook && _cts is null;
        ThumbnailFontBox.IsEnabled = hasHook && _cts is null;
        ThumbnailStylePanel.IsEnabled = hasHook && _cts is null;
        OpeningMotionCheckBox.IsEnabled = hasHook && _cts is null;
        var openingActive = hasHook && OpeningMotionCheckBox.IsChecked == true && _cts is null;
        OpeningMotionDurationBox.IsEnabled = openingActive;
        ColdOpenVoCheckBox.IsEnabled = openingActive;
        OpeningTransitionPresetBox.IsEnabled = openingActive;
        var hasBadge = ThumbnailBadgeCheckBox.IsChecked == true;
        ThumbnailBadgeColorBox.IsEnabled = hasBadge;
    }

    private void SetThumbnailFont(string familyName, string? filePath = null)
    {
        var options = ThumbnailFontBox.Items.OfType<SubtitleFontOption>().ToList();
        ThumbnailFontBox.SelectedItem = options.FirstOrDefault(option =>
                !string.IsNullOrWhiteSpace(filePath)
                && string.Equals(option.FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            ?? options.FirstOrDefault(option => option.FamilyName.Equals(familyName, StringComparison.OrdinalIgnoreCase))
            ?? options.FirstOrDefault(option => option.FamilyName.Equals("Anton", StringComparison.OrdinalIgnoreCase))
            ?? options.FirstOrDefault();
    }

    private static CaptionStyle CopyStyle(CaptionStyle style) => new()
    {
        FontName = style.FontName,
        FontFilePath = style.FontFilePath,
        FontBold = style.FontBold,
        FontItalic = style.FontItalic,
        FontSize = style.FontSize,
        LetterSpacing = style.LetterSpacing,
        LineSpacing = style.LineSpacing,
        TextColor = style.TextColor,
        HighlightColor = style.HighlightColor,
        HighlightMode = style.HighlightMode,
        Outline = style.Outline,
        HighlightEnabled = style.HighlightEnabled,
        GlowEnabled = style.GlowEnabled,
        ShadowEnabled = style.ShadowEnabled,
        WordByWord = style.WordByWord,
        PositionY = style.PositionY,
        MaxLines = style.MaxLines,
        TextCase = style.TextCase,
        AnimationPreset = style.AnimationPreset
    };

    private void StyleControl_Changed(object sender, RoutedEventArgs e)
    {
        UpdatePreview();
        SaveEditorAndThumbnailPreferences();
    }
    private void StyleControl_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        UpdatePreview();
        SaveEditorAndThumbnailPreferences();
    }

    private CaptionStyle ReadStyle() => new()
    {
        FontName = (FontBox?.SelectedItem as SubtitleFontOption)?.FamilyName ?? "Segoe UI",
        FontFilePath = (FontBox?.SelectedItem as SubtitleFontOption)?.FilePath ?? string.Empty,
        FontBold = SelectedText(FontStyleBox, "bold") is "bold" or "bold-italic",
        FontItalic = SelectedText(FontStyleBox, "regular") is "italic" or "bold-italic",
        FontSize = (int)(FontSizeSlider?.Value ?? 100),
        LetterSpacing = LetterSpacingSlider?.Value ?? 0,
        LineSpacing = (int)(LineSpacingSlider?.Value ?? 10),
        TextColor = ReadColorChoice(TextColorBox, TextColorHexBox, "White"),
        HighlightColor = ReadColorChoice(HighlightColorBox, HighlightColorHexBox, "Yellow"),
        HighlightMode = SelectedText(HighlightModeBox, "color"),
        HighlightEnabled = SelectedText(AnimationStyleBox, "highlight") != "none",
        Outline = (int)(OutlineSlider?.Value ?? 4),
        GlowEnabled = SubtitleGlowCheckBox?.IsChecked == true,
        PositionY = (int)(PositionYSlider?.Value ?? 1420),
        MaxLines = int.TryParse(SelectedText(MaxLinesBox, "2"), out var lines) ? lines : 2,
        WordByWord = SelectedText(MaxLinesBox, "2") == "word",
        TextCase = SelectedText(TextCaseBox, "sentence")
    };

    private TtsOptions ReadTtsOptions() => new()
    {
        Provider = SelectedText(TtsProviderBox, "fish"),
        Voice = SelectedText(TtsVoiceBox, "budi"),
        RatePercent = Math.Clamp((int)TtsRateSlider.Value, -30, 30),
        VolumePercent = Math.Clamp((int)TtsVolumeSlider.Value, 0, 150),
        OriginalVolumePercent = Math.Clamp((int)OriginalVolumeSlider.Value, 0, 150),
        PitchCents = Math.Clamp((int)TtsPitchSlider.Value, -300, 300)
    };

    private void ColorChoice_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (TextColorHexBox is null || HighlightColorHexBox is null) return;
        TextColorHexBox.IsEnabled = SelectedText(TextColorBox, "White") == "custom";
        HighlightColorHexBox.IsEnabled = SelectedText(HighlightColorBox, "Yellow") == "custom";
        UpdatePreview();
        SaveEditorAndThumbnailPreferences();
    }

    private void ColorHex_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePreview();
        SaveEditorAndThumbnailPreferences();
    }

    private static void SetColorChoice(System.Windows.Controls.ComboBox box, System.Windows.Controls.TextBox hexBox, string color)
    {
        var isNamed = box.Items.OfType<ComboBoxItem>().Any(item =>
            item.Tag?.ToString()?.Equals(color, StringComparison.OrdinalIgnoreCase) == true);
        if (isNamed)
        {
            SetCombo(box, color);
            hexBox.Text = ColorToHex(color);
        }
        else
        {
            SetCombo(box, "custom");
            hexBox.Text = color;
        }
    }

    private static string ReadColorChoice(System.Windows.Controls.ComboBox box, System.Windows.Controls.TextBox hexBox, string fallback)
    {
        if (SelectedText(box, fallback) != "custom") return SelectedText(box, fallback);
        var value = hexBox.Text.Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"^#[0-9A-Fa-f]{6}$")) return fallback;
        return value.ToUpperInvariant();
    }

    private void ValidateCustomColors()
    {
        if (SelectedText(TextColorBox, "White") == "custom"
            && !System.Text.RegularExpressions.Regex.IsMatch(TextColorHexBox.Text.Trim(), @"^#[0-9A-Fa-f]{6}$"))
            throw new InvalidOperationException("Custom text colors must use HEX format #RRGGBB.");
        if (SelectedText(HighlightColorBox, "Yellow") == "custom"
            && !System.Text.RegularExpressions.Regex.IsMatch(HighlightColorHexBox.Text.Trim(), @"^#[0-9A-Fa-f]{6}$"))
            throw new InvalidOperationException("Custom highlight colors must use HEX format #RRGGBB.");
        foreach (var color in new[]
                 {
                     ThumbnailFirstLineColorBox.Text,
                     ThumbnailSecondLineColorBox.Text,
                     ThumbnailBadgeColorBox.Text
                 })
            if (!System.Text.RegularExpressions.Regex.IsMatch(color.Trim(), @"^#[0-9A-Fa-f]{6}$"))
                throw new InvalidOperationException("Thumbnail hook colors must use HEX format #RRGGBB.");
    }

    private static string ColorToHex(string value) => value switch
    {
        "Yellow" => "#FFD329",
        "Pink" => "#FF4FA3",
        "Red" => "#FF5A4B",
        _ => "#FFFFFF"
    };

    private void UpdatePreview()
    {
        if (!_windowReady || FontSizeLabel is null || FontBox is null || TextColorBox is null || HighlightColorBox is null || AnimationStyleBox is null) return;
        var style = ReadStyle();
        FontSizeLabel.Text = style.FontSize + " px";
        PositionYLabel.Text = $"{style.PositionY} / 1920 px";
        PreviewCaption.Update(style, SubtitleFonts.ResolvePreviewFamily(FontBox.SelectedItem as SubtitleFontOption));
        var subtitlesDisabled = IsCondensedMode
            ? CondensedSubtitleCheckBox.IsChecked != true
            : ShortClipSubtitleCheckBox.IsChecked != true;
        var preserveFullFrame = ClipList.SelectedItem is ClipCandidate clip && clip.PreserveFullFrame;
        PreviewBackdrop.Effect = preserveFullFrame ? new System.Windows.Media.Effects.BlurEffect { Radius = 18 } : null;
        PreviewFullFrame.Source = PreviewBackdrop.Source;
        Canvas.SetTop(PreviewCaption, 0);
        PreviewBackdrop.Visibility = Visibility.Visible;
        PreviewFrame.Visibility = Visibility.Visible;
        PreviewFullFrame.Visibility = preserveFullFrame && PreviewBackdrop.Source is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        PreviewThumbnailImage.Visibility = Visibility.Collapsed;
        PreviewCaption.Visibility = !subtitlesDisabled
            ? Visibility.Visible
            : Visibility.Collapsed;

        PreviewPlaceholder.Visibility = PreviewBackdrop.Source is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetFontFamily(string familyName) =>
        FontBox.SelectedItem = FontBox.Items.OfType<SubtitleFontOption>()
            .FirstOrDefault(option => option.FamilyName.Equals(familyName, StringComparison.OrdinalIgnoreCase)
                                      && !option.IsImported)
            ?? FontBox.Items.OfType<SubtitleFontOption>()
                .FirstOrDefault(option => option.FamilyName.Equals(familyName, StringComparison.OrdinalIgnoreCase));

    private static string FontStyleTag(bool bold, bool italic) => (bold, italic) switch
    {
        (true, true) => "bold-italic",
        (true, false) => "bold",
        (false, true) => "italic",
        _ => "regular"
    };

    private static string SelectedText(System.Windows.Controls.ComboBox? box, string fallback)
    {
        if (box?.SelectedItem is not ComboBoxItem item) return fallback;
        return item.Tag?.ToString() ?? item.Content?.ToString() ?? fallback;
    }
    private static void SetCombo(System.Windows.Controls.ComboBox box, string value) =>
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item =>
            string.Equals(item.Tag?.ToString(), value, StringComparison.Ordinal)
            || string.Equals(item.Content?.ToString(), value, StringComparison.Ordinal));

    private static bool IsYouTubeUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.ToLowerInvariant() is "youtube.com" or "www.youtube.com" or "m.youtube.com" or "youtu.be" or "www.youtube-nocookie.com";

    private static string YouTubeVideoId(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return string.Empty;
        var host = uri.Host.ToLowerInvariant();
        if (host == "youtu.be") return uri.AbsolutePath.Trim('/').Split('/').FirstOrDefault() ?? string.Empty;
        foreach (var item in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2);
            if (pair.Length == 2 && pair[0] == "v") return Uri.UnescapeDataString(pair[1]);
        }
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && segments[0] is "shorts" or "live" or "embed") return segments[1];
        return segments.LastOrDefault() ?? string.Empty;
    }

    private void ToggleBusy(bool busy)
    {
        ProcessingModeBox.IsEnabled = !busy;
        TargetDurationBox.IsEnabled = !busy;
        CondensedAspectBox.IsEnabled = !busy;
        ShortClipSubtitleCheckBox.IsEnabled = !busy;
        CondensedSubtitleCheckBox.IsEnabled = !busy;
        TtsProviderBox.IsEnabled = !busy;
        TtsVoiceBox.IsEnabled = !busy;
        FishApiKeyBox.IsEnabled = !busy;
        TtsRateSlider.IsEnabled = !busy;
        TtsVolumeSlider.IsEnabled = !busy;
        OriginalVolumeSlider.IsEnabled = !busy;
        TtsPitchSlider.IsEnabled = !busy;
        ImportScriptButton.IsEnabled = !busy;
        PresetBox.IsEnabled = !busy;
        PresetNameBox.IsEnabled = !busy;
        SavePresetButton.IsEnabled = !busy;
        UpdatePresetDeleteButton();
        FontBox.IsEnabled = !busy;
        FontStyleBox.IsEnabled = !busy;
        TextCaseBox.IsEnabled = !busy;
        FontSizeSlider.IsEnabled = !busy;
        TextColorBox.IsEnabled = !busy;
        HighlightColorBox.IsEnabled = !busy;
        OutlineSlider.IsEnabled = !busy;
        LetterSpacingSlider.IsEnabled = !busy;
        LineSpacingSlider.IsEnabled = !busy;
        AnimationStyleBox.IsEnabled = !busy;
        SubtitleGlowCheckBox.IsEnabled = !busy;
        MaxLinesBox.IsEnabled = !busy;
        PositionYSlider.IsEnabled = !busy;
        ThumbnailVoEnabledCheckBox.IsEnabled = !busy;
        OpeningIntroModeBox.IsEnabled = !busy;
        RenderButton.Content = busy ? "CANCEL" : "RENDER";
        RenderButton.IsEnabled = busy || ClipList.SelectedItem is not null || _clips.Any(c => c.IsSelected);
        if (FlowRenderVideoButton is not null) FlowRenderVideoButton.IsEnabled = !busy && _clips.Any(c => c.IsSelected);
        if (FlowUseThumbnailCheckBox is not null) FlowUseThumbnailCheckBox.IsEnabled = !busy;
        ClearOutputFolderButton.IsEnabled = !busy;
        SetupButton.IsEnabled = !busy;
        EditorModeButton.IsEnabled = !busy;
        ThumbnailModeButton.IsEnabled = !busy;
        YouTubeModeButton.IsEnabled = !busy;
        UpdateModeDependentControls();
        Cursor = busy ? System.Windows.Input.Cursors.Wait : System.Windows.Input.Cursors.Arrow;
    }

    private void SaveManifestEdits()
    {
        if (_manifest is null) return;
        // Keep the imported .py manifest file strictly read-only on disk.
        // User edits to titles, descriptions, and timestamps stay in memory for rendering and queue.
        if (_manifest.Mode.Equals("condense", StringComparison.OrdinalIgnoreCase))
        {
            var first = _clips.FirstOrDefault();
            _manifest.KeepSegments = first?.KeptSegments ?? [];
            _manifest.YouTubeTitle = first?.YouTubeTitle ?? string.Empty;
            _manifest.YouTubeDescription = first?.YouTubeDescription ?? string.Empty;
            _manifest.HeroFrameSeconds = first?.HeroFrameSeconds;
            _manifest.SecondaryFrameSeconds = first?.SecondaryFrameSeconds;
            _manifest.ThumbnailHook = first?.ThumbnailHook ?? string.Empty;
            _manifest.ThumbnailFont = first?.ThumbnailFontName ?? "Anton";
            _manifest.EnableColdOpenVo = first?.EnableColdOpenVo ?? true;
            _manifest.OpeningMotionDurationSeconds = first?.OpeningMotionDurationSeconds ?? 3.0;
            _manifest.OpeningTransitionPreset = first?.OpeningTransitionPreset ?? "smoothleft";
        }
        else
        {
            _manifest.ClipsData = _clips.Select(clip => new ClipperJobClip
            {
                Id = clip.Name,
                StartSeconds = clip.Start,
                EndSeconds = clip.End,
                HeroFrameSeconds = clip.HeroFrameSeconds,
                SecondaryFrameSeconds = clip.SecondaryFrameSeconds,
                ThumbnailHook = clip.ThumbnailHook,
                ThumbnailFont = clip.ThumbnailFontName,
                EnableOpeningMotion = clip.EnableOpeningMotion,
                EnableColdOpenVo = clip.EnableColdOpenVo,
                OpeningMotionDurationSeconds = clip.OpeningMotionDurationSeconds,
                OpeningTransitionPreset = clip.OpeningTransitionPreset,
                PreserveFullFrame = clip.PreserveFullFrame,
                Selected = clip.IsSelected,
                Hook = clip.Hook,
                Reason = clip.Reason,
                Caption = clip.Caption,
                Hashtags = clip.Hashtags.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                YouTubeTitle = clip.YouTubeTitle,
                YouTubeDescription = clip.YouTubeDescription,
                Day = clip.PublishDay,
                Slot = clip.PublishSlot
            }).ToList();
        }
    }

    private void SetStatus(string message, bool error = false)
    {
        StatusText.Text = message;
        StatusText.Foreground = error ? WpfBrushes.LightSalmon : WpfBrushes.White;
    }
    private void WriteLog(string message)
    {
        if (LogBox is null) return;
        var color = message.Contains("ERROR", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failed", StringComparison.OrdinalIgnoreCase)
                ? System.Windows.Media.Color.FromRgb(255, 112, 112)
                : message.Contains("warning", StringComparison.OrdinalIgnoreCase)
                    ? System.Windows.Media.Color.FromRgb(255, 204, 102)
                    : message.Contains("Completed", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("successfully", StringComparison.OrdinalIgnoreCase)
                            ? System.Windows.Media.Color.FromRgb(126, 220, 155)
                            : System.Windows.Media.Color.FromRgb(210, 222, 238);
        var paragraph = new Paragraph { Margin = new Thickness(0), LineHeight = 16 };
        paragraph.Inlines.Add(new Run($"[{DateTime.Now:HH:mm:ss}] ")
        {
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(126, 145, 166))
        });
        paragraph.Inlines.Add(new Run(message) { Foreground = new SolidColorBrush(color) });
        LogBox.Document.Blocks.Add(paragraph);
        while (LogBox.Document.Blocks.Count > 3000)
            LogBox.Document.Blocks.Remove(LogBox.Document.Blocks.FirstBlock!);
        LogBox.ScrollToEnd();
    }

    private readonly List<FlowThumbnailClipItem> _flowClips = [];
    private string _flowLastOutputPath = string.Empty;
    private bool _updatingFlowControls;
    private FileSystemWatcher? _flowDownloadsWatcher;
    private string _lastCaughtDownloadPath = string.Empty;

    private static string GetDownloadsFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    private void StartFlowDownloadsWatcher()
    {
        if (_flowDownloadsWatcher is not null) return;
        var downloadsDir = GetDownloadsFolder();
        if (!Directory.Exists(downloadsDir)) return;

        _flowDownloadsWatcher = new FileSystemWatcher(downloadsDir)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
            EnableRaisingEvents = true
        };
        _flowDownloadsWatcher.Created += OnDownloadsFileEvent;
        _flowDownloadsWatcher.Renamed += OnDownloadsFileEvent;
        _flowDownloadsWatcher.Changed += OnDownloadsFileEvent;
    }

    private void StopFlowDownloadsWatcher()
    {
        if (_flowDownloadsWatcher is null) return;
        _flowDownloadsWatcher.EnableRaisingEvents = false;
        _flowDownloadsWatcher.Dispose();
        _flowDownloadsWatcher = null;
    }

    private void FlowAutoCatchToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (FlowAutoCatchToggle is null) return;
        var enabled = FlowAutoCatchToggle.IsChecked == true;
        FlowAutoCatchToggle.Content = enabled ? "AUTO-CATCH DOWNLOADS: ON" : "AUTO-CATCH DOWNLOADS: OFF";
        if (enabled)
        {
            StartDownloadsWatcher();
            if (FlowStatusText is not null)
                FlowStatusText.Text = "Auto-Catch ON: siap menangkap gambar baru dari folder Downloads.";
        }
        else
        {
            StopDownloadsWatcher();
            if (FlowStatusText is not null)
                FlowStatusText.Text = "Auto-Catch OFF.";
        }
    }

    private static bool IsSupportedDownloadedImage(string path)
    {
        var ext = Path.GetExtension(path);
        if (string.IsNullOrWhiteSpace(ext)) return false;
        if (ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tmp", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".part", StringComparison.OrdinalIgnoreCase))
            return false;

        return ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }

    private void OnDownloadsFileEvent(object sender, FileSystemEventArgs e)
    {
        if (!IsSupportedDownloadedImage(e.FullPath)) return;

        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(350);
                try
                {
                    if (!File.Exists(e.FullPath)) return;
                    var info = new FileInfo(e.FullPath);
                    if (info.Length == 0) continue;
                    using var stream = File.Open(e.FullPath, FileMode.Open, FileAccess.Read, FileShare.None);
                    break;
                }
                catch
                {
                    if (attempt == 19) return;
                }
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (FlowAutoCatchToggle?.IsChecked != true) return;
                if (string.Equals(_lastCaughtDownloadPath, e.FullPath, StringComparison.OrdinalIgnoreCase)) return;
                ApplyDownloadedThumbnailToActiveClip(e.FullPath, moveFile: true);
            });
        });
    }

    private void FlowCatchLatestButton_Click(object sender, RoutedEventArgs e)
    {
        var downloadsDir = GetDownloadsFolder();
        if (!Directory.Exists(downloadsDir))
        {
            FlowStatusText.Text = "Folder Downloads tidak ditemukan.";
            return;
        }

        var latestImage = Directory.EnumerateFiles(downloadsDir)
            .Where(IsSupportedDownloadedImage)
            .Select(f => new FileInfo(f))
            .Where(fi => fi.LastWriteTimeUtc >= DateTime.UtcNow.AddMinutes(-15))
            .OrderByDescending(fi => fi.LastWriteTimeUtc)
            .FirstOrDefault();

        if (latestImage is null)
        {
            FlowStatusText.Text = "Tidak ada gambar baru di folder Downloads dalam 15 menit terakhir.";
            return;
        }

        ApplyDownloadedThumbnailToActiveClip(latestImage.FullName, moveFile: true);
    }

    private void ApplyDownloadedThumbnailToActiveClip(string downloadedImagePath, bool moveFile)
    {
        if (FlowClipsList.SelectedItem is not FlowThumbnailClipItem item)
        {
            FlowStatusText.Text = "Pilih klip terlebih dahulu di daftar sebelah kiri sebelum download.";
            return;
        }

        try
        {
            var outputPath = !string.IsNullOrWhiteSpace(item.HeroImagePath)
                ? item.HeroImagePath
                : Path.Combine(
                    !string.IsNullOrWhiteSpace(OutputBox.Text) ? OutputBox.Text.Trim() : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clipper98"),
                    $"{SanitizeFileName(item.Title)}.jpg");

            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

            var bmp = LoadBitmapNoLock(downloadedImagePath);
            if (bmp is null) return;

            var encoder = new JpegBitmapEncoder { QualityLevel = 95 };
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using (var outStream = File.Create(outputPath))
            {
                encoder.Save(outStream);
            }

            _lastCaughtDownloadPath = downloadedImagePath;
            if (moveFile)
            {
                try { File.Delete(downloadedImagePath); } catch { }
            }

            _flowLastOutputPath = outputPath;
            var currentIndex = _flowClips.IndexOf(item);
            if (currentIndex >= 0)
            {
                var updated = new FlowThumbnailClipItem
                {
                    Title = item.Title,
                    HeroImagePath = outputPath,
                    Prompt = item.Prompt,
                    UseHeroFrame = item.UseHeroFrame,
                    Status = "Completed (overwritten)"
                };
                _flowClips[currentIndex] = updated;
                FlowClipsList.ItemsSource = null;
                FlowClipsList.ItemsSource = _flowClips;
                FlowClipsList.SelectedItem = updated;
            }

            FlowHeroPreviewImage.Source = LoadBitmapNoLock(outputPath);
            FlowResultPreviewImage.Source = LoadBitmapNoLock(outputPath);
            FlowResultPathText.Text = Path.GetFileName(outputPath);
            FlowOpenOutputButton.IsEnabled = true;

            WriteLog($"Auto-caught & renamed thumbnail: {Path.GetFileName(downloadedImagePath)} -> {Path.GetFileName(outputPath)}");
            FlowStatusText.Text = $"Berhasil! Disimpan sebagai {Path.GetFileName(outputPath)}";

            if (FlowAutoNextCheckBox?.IsChecked == true && currentIndex >= 0 && currentIndex + 1 < _flowClips.Count)
            {
                FlowClipsList.SelectedIndex = currentIndex + 1;
                if (FlowClipsList.SelectedItem is FlowThumbnailClipItem nextItem && !string.IsNullOrWhiteSpace(nextItem.Prompt))
                {
                    System.Windows.Clipboard.SetText(nextItem.Prompt);
                    FlowStatusText.Text = $"Saved {Path.GetFileName(outputPath)} -> Otomatis pindah & copy prompt klip #{currentIndex + 2}!";
                }
            }
        }
        catch (Exception ex)
        {
            FlowStatusText.Text = $"ERROR menangkap file: {ex.Message}";
            WriteLog($"ERROR catching downloaded thumbnail: {ex.Message}");
        }
    }

    private void SyncFlowManifestFromEditor()
    {
        if (!string.IsNullOrWhiteSpace(_manifestPath) && File.Exists(_manifestPath))
        {
            LoadFlowManifest(_manifestPath, OutputBox.Text.Trim());
            return;
        }

        if (_clips.Count == 0) return;

        var selectedClips = _clips.Where(c => c.IsSelected).ToList();
        if (selectedClips.Count == 0) return;

        var outputFolder = OutputBox.Text.Trim();
        var baseDir = !string.IsNullOrWhiteSpace(outputFolder) && Directory.Exists(outputFolder)
            ? outputFolder
            : Environment.CurrentDirectory;

        _flowClips.Clear();
        for (int i = 0; i < selectedClips.Count; i++)
        {
            var clip = selectedClips[i];
            var clipUrl = string.IsNullOrWhiteSpace(clip.SourceUrl) ? UrlBox.Text.Trim() : clip.SourceUrl;
            var stagedHero = !string.IsNullOrWhiteSpace(clipUrl)
                ? _renderCache.GetStagedHeroFramePath(clipUrl, clip.Name, clip.Start, clip.End)
                : string.Empty;
            var heroPath = File.Exists(stagedHero)
                ? stagedHero
                : ResolveHeroFramePath(baseDir, i + 1, $"{i + 1:D2}_{clip.Name}", clip.SourceTitle ?? _scan?.Title, clip);
            var prompt = !string.IsNullOrWhiteSpace(clip.FlowPrompt)
                ? clip.FlowPrompt.Trim()
                : BuildFallbackFlowPrompt(clip.Hook, clip.ThumbnailHook);

            _flowClips.Add(new FlowThumbnailClipItem
            {
                Title = !string.IsNullOrWhiteSpace(clip.YouTubeTitle) ? clip.YouTubeTitle : clip.Name,
                HeroImagePath = heroPath,
                Prompt = prompt,
                UseHeroFrame = clip.FlowUseHeroFrame,
                Status = File.Exists(heroPath) ? "Hero frame ready" : "Waiting for hero frame"
            });
        }

        FlowClipsList.ItemsSource = null;
        FlowClipsList.ItemsSource = _flowClips;
        if (_flowClips.Count > 0 && FlowClipsList.SelectedIndex < 0)
            FlowClipsList.SelectedIndex = 0;
        FlowStatusText.Text = $"Synced {_flowClips.Count} selected clip(s) from Editor.";
    }

    private void FlowClipsList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Delete)
        {
            RemoveSelectedFlowClip();
            e.Handled = true;
        }
    }

    private void FlowRemoveClipMenuItem_Click(object sender, RoutedEventArgs e) => RemoveSelectedFlowClip();

    private void FlowRemoveSingleItemButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is FlowThumbnailClipItem item)
        {
            FlowClipsList.SelectedItem = item;
            RemoveSelectedFlowClip();
        }
    }
    private void RemoveSelectedFlowClip()
    {
        if (FlowClipsList.SelectedItem is not FlowThumbnailClipItem item) return;
        var idx = _flowClips.IndexOf(item);
        if (idx < 0) return;

        _flowClips.RemoveAt(idx);
        FlowClipsList.ItemsSource = null;
        FlowClipsList.ItemsSource = _flowClips;

        if (_flowClips.Count > 0)
            FlowClipsList.SelectedIndex = Math.Min(idx, _flowClips.Count - 1);

        FlowStatusText.Text = $"Removed clip from list ({_flowClips.Count} remaining).";
    }
    private void FlowImportManifestButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Import Clipper Manifest (.py) for Thumbnail Generator",
            Filter = "Clipper Python manifest (*.py)|*.py|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        LoadFlowManifest(dialog.FileName, OutputBox.Text.Trim());
    }

    private static string FormatCompactTimestampRange(double startSec, double endSec)
    {
        var startTs = TimeSpan.FromSeconds(Math.Max(0, startSec));
        var endTs = TimeSpan.FromSeconds(Math.Max(0, endSec));
        return $"{(int)startTs.TotalHours:D2}{startTs.Minutes:D2}{startTs.Seconds:D2}-{(int)endTs.TotalHours:D2}{endTs.Minutes:D2}{endTs.Seconds:D2}";
    }

    private static string ResolveHeroFramePath(string baseDir, int clipNumber, string fallbackSafeBase, string? sourceTitle = null, ClipCandidate? clip = null)
    {
        var fallbackPath = Path.Combine(baseDir, $"{fallbackSafeBase}.jpg");
        if (File.Exists(fallbackPath)) return fallbackPath;

        if (Directory.Exists(baseDir))
        {
            var allJpgs = Directory.EnumerateFiles(baseDir, "*.jpg", SearchOption.AllDirectories).ToList();

            if (clip is not null)
            {
                var exactBase = Path.GetFileNameWithoutExtension(ClipPipeline.BuildFileName(sourceTitle ?? string.Empty, clip));
                var exactMatch = allJpgs.FirstOrDefault(f =>
                    string.Equals(Path.GetFileNameWithoutExtension(f), exactBase, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(exactMatch)) return exactMatch;

                var timeRangeTag = FormatCompactTimestampRange(clip.Start, clip.End);
                if (!string.IsNullOrWhiteSpace(clip.Name))
                {
                    var idAndTimeMatch = allJpgs
                        .Where(f =>
                        {
                            var fn = Path.GetFileNameWithoutExtension(f);
                            return fn.Contains(clip.Name, StringComparison.OrdinalIgnoreCase)
                                && fn.Contains(timeRangeTag, StringComparison.OrdinalIgnoreCase);
                        })
                        .OrderByDescending(File.GetLastWriteTimeUtc)
                        .FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(idAndTimeMatch)) return idAndTimeMatch;
                }

                var timeOnlyMatch = allJpgs
                    .Where(f => Path.GetFileNameWithoutExtension(f).EndsWith($"_{timeRangeTag}", StringComparison.OrdinalIgnoreCase)
                             || Path.GetFileNameWithoutExtension(f).Contains(timeRangeTag, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(timeOnlyMatch)) return timeOnlyMatch;
            }

            var clipTag = clip is not null && !string.IsNullOrWhiteSpace(clip.Name)
                ? $"_{clip.Name}_"
                : $"_clip_{clipNumber:D2}_";
            var matched = allJpgs
                .Where(f => Path.GetFileName(f).Contains(clipTag, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(matched)) return matched;
        }

        return fallbackPath;
    }

    private void LoadFlowManifest(string manifestPath, string outputFolder)
    {
        try
        {
            var loaded = ClipperJobScript.Load(manifestPath);
            FlowManifestPathBox.Text = manifestPath;
            _flowClips.Clear();

            var baseDir = !string.IsNullOrWhiteSpace(outputFolder) && Directory.Exists(outputFolder)
                ? outputFolder
                : Path.GetDirectoryName(manifestPath) ?? Environment.CurrentDirectory;

            var selectedClips = loaded.Clips.Where(c => c.IsSelected).ToList();
            var selectedRaw = loaded.Manifest.ClipsData.Where(c => c.Selected).ToList();

            var sourcesById = loaded.Manifest.Sources
                .Where(s => !string.IsNullOrWhiteSpace(s.SourceId))
                .ToDictionary(s => s.SourceId, StringComparer.OrdinalIgnoreCase);

            if (selectedRaw.Count > 0)
            {
                for (int i = 0; i < selectedRaw.Count; i++)
                {
                    var raw = selectedRaw[i];
                    var matchedClip = i < selectedClips.Count ? selectedClips[i] : null;
                    sourcesById.TryGetValue(raw.SourceId ?? string.Empty, out var rawSource);
                    var clipUrl = matchedClip?.SourceUrl ?? rawSource?.Url ?? loaded.Manifest.Source.Url ?? string.Empty;
                    var sourceTitle = matchedClip?.SourceTitle ?? rawSource?.Title ?? loaded.Manifest.Source.Title;
                    var title = !string.IsNullOrWhiteSpace(raw.YouTubeTitle) ? raw.YouTubeTitle : (!string.IsNullOrWhiteSpace(raw.Hook) ? raw.Hook : raw.Id);
                    var safeBase = SanitizeFileName(title);
                    var stagedHero = !string.IsNullOrWhiteSpace(clipUrl)
                        ? _renderCache.GetStagedHeroFramePath(clipUrl, raw.Id, raw.StartSeconds, raw.EndSeconds)
                        : string.Empty;
                    var heroPath = File.Exists(stagedHero)
                        ? stagedHero
                        : ResolveHeroFramePath(baseDir, i + 1, safeBase, sourceTitle, matchedClip);
                    var prompt = !string.IsNullOrWhiteSpace(raw.FlowPrompt)
                        ? raw.FlowPrompt.Trim()
                        : BuildFallbackFlowPrompt(raw.Hook, raw.ThumbnailHook);
                    var useHero = raw.FlowUseHeroFrame ?? true;
                    _flowClips.Add(new FlowThumbnailClipItem
                    {
                        Title = title,
                        HeroImagePath = heroPath,
                        Prompt = prompt,
                        UseHeroFrame = useHero,
                        Status = File.Exists(heroPath) ? "Hero frame ready" : "Hero frame not found yet"
                    });
                }
            }
            else
            {
                for (int i = 0; i < selectedClips.Count; i++)
                {
                    var clip = selectedClips[i];
                    var clipUrl = !string.IsNullOrWhiteSpace(clip.SourceUrl) ? clip.SourceUrl : (loaded.Manifest.Source.Url ?? string.Empty);
                    var sourceTitle = string.IsNullOrWhiteSpace(clip.SourceTitle) ? loaded.Manifest.Source.Title : clip.SourceTitle;
                    var title = clip.DisplayTitle;
                    var safeBase = SanitizeFileName(title);
                    var stagedHero = !string.IsNullOrWhiteSpace(clipUrl)
                        ? _renderCache.GetStagedHeroFramePath(clipUrl, clip.Name, clip.Start, clip.End)
                        : string.Empty;
                    var heroPath = File.Exists(stagedHero)
                        ? stagedHero
                        : ResolveHeroFramePath(baseDir, i + 1, safeBase, sourceTitle, clip);
                    _flowClips.Add(new FlowThumbnailClipItem
                    {
                        Title = title,
                        HeroImagePath = heroPath,
                        Prompt = BuildFallbackFlowPrompt(clip.Hook, clip.ThumbnailHook),
                        UseHeroFrame = true,
                        Status = File.Exists(heroPath) ? "Hero frame ready" : "Hero frame not found yet"
                    });
                }
            }

            FlowClipsList.ItemsSource = null;
            FlowClipsList.ItemsSource = _flowClips;
            if (_flowClips.Count > 0) FlowClipsList.SelectedIndex = 0;
            if (FlowAutoCatchToggle?.IsChecked == true) StartDownloadsWatcher();
            FlowStatusText.Text = $"Loaded {_flowClips.Count} clip(s). Auto-Catch aktif memantau folder Downloads.";
        }
        catch (Exception ex)
        {
            FlowStatusText.Text = $"ERROR loading manifest: {ex.Message}";
            WriteLog($"ERROR loading Flow manifest: {ex.Message}");
        }
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? "clip" : cleaned;
    }

    private static string BuildFallbackFlowPrompt(string? hook, string? thumbnailHook)
    {
        var subject = !string.IsNullOrWhiteSpace(thumbnailHook) ? thumbnailHook.Replace("\n", " ").Trim()
            : (!string.IsNullOrWhiteSpace(hook) ? hook.Trim() : "dramatic viral moment");
        return $"Create a high-contrast 9:16 vertical YouTube Shorts thumbnail based on this hero frame, capturing \"{subject}\", dramatic rim lighting, sharp facial focus, vibrant background, clean composition, no text.";
    }

    private void FlowClipsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FlowClipsList.SelectedItem is not FlowThumbnailClipItem item) return;
        _updatingFlowControls = true;
        FlowHeroPathBox.Text = item.HeroImagePath;
        FlowHeroPreviewImage.Source = LoadBitmapNoLock(item.HeroImagePath);
        FlowPromptBox.Text = item.Prompt;
        _updatingFlowControls = false;
    }

    private void FlowPromptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updatingFlowControls || FlowClipsList.SelectedItem is not FlowThumbnailClipItem item) return;
        item.Prompt = FlowPromptBox.Text;
    }

    private void FlowBrowseHeroButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Hero Frame Image",
            Filter = "Image Files (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp|All Files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true) return;
        FlowHeroPathBox.Text = dialog.FileName;
        FlowHeroPreviewImage.Source = LoadBitmapNoLock(dialog.FileName);
        if (FlowClipsList.SelectedItem is FlowThumbnailClipItem item)
        {
            var idx = _flowClips.IndexOf(item);
            if (idx >= 0)
            {
                var updated = new FlowThumbnailClipItem
                {
                    Title = item.Title,
                    HeroImagePath = dialog.FileName,
                    Prompt = item.Prompt,
                    UseHeroFrame = item.UseHeroFrame,
                    Status = "Hero frame ready"
                };
                _flowClips[idx] = updated;
                FlowClipsList.ItemsSource = null;
                FlowClipsList.ItemsSource = _flowClips;
                FlowClipsList.SelectedItem = updated;
            }
        }
        FlowStatusText.Text = $"Hero frame loaded: {Path.GetFileName(dialog.FileName)}";
    }

    private void FlowOpenHeroFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var path = FlowHeroPathBox.Text.Trim();
        if (File.Exists(path))
        {
            Process.Start("explorer.exe", $"/select,\"{path}\"");
            return;
        }
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            Process.Start("explorer.exe", $"\"{dir}\"");
    }

    private void FlowOpenBrowserButton_Click(object sender, RoutedEventArgs e)
    {
        if (FlowAutoCatchToggle?.IsChecked == true) StartDownloadsWatcher();
        Process.Start(new ProcessStartInfo { FileName = "https://flow.google", UseShellExecute = true });
        FlowStatusText.Text = "Google Flow dibuka di browser default kamu. Auto-Catch siap menangkap hasil download.";
    }

    private void FlowCopyPromptButton_Click(object sender, RoutedEventArgs e)
    {
        var prompt = FlowPromptBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            FlowStatusText.Text = "Prompt kosong.";
            return;
        }
        if (FlowAutoCatchToggle?.IsChecked == true) StartDownloadsWatcher();
        System.Windows.Clipboard.SetText(prompt);
        FlowStatusText.Text = "Prompt disalin! Paste ke Flow lalu download — file akan otomatis ter-rename.";
    }

    private void FlowCopyPictureButton_Click(object sender, RoutedEventArgs e)
    {
        var heroPath = FlowHeroPathBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(heroPath) || !File.Exists(heroPath))
        {
            if (FlowClipsList.SelectedItem is FlowThumbnailClipItem item && !string.IsNullOrWhiteSpace(item.HeroImagePath) && File.Exists(item.HeroImagePath))
                heroPath = item.HeroImagePath;
            else
            {
                FlowStatusText.Text = "Gambar Hero Frame belum ditemukan.";
                return;
            }
        }

        var bitmap = LoadBitmapNoLock(heroPath);
        if (bitmap is null)
        {
            FlowStatusText.Text = "Gagal membaca gambar Hero Frame.";
            return;
        }

        if (FlowAutoCatchToggle?.IsChecked == true) StartDownloadsWatcher();
        System.Windows.Clipboard.SetImage(bitmap);
        FlowStatusText.Text = $"Gambar Hero Frame ({Path.GetFileName(heroPath)}) disalin! Paste langsung ke Google Flow.";
    }

    private void FlowOpenOutputButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_flowLastOutputPath) || !File.Exists(_flowLastOutputPath)) return;
        Process.Start("explorer.exe", $"/select,\"{_flowLastOutputPath}\"");
    }

    private static BitmapImage? LoadBitmapNoLock(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
