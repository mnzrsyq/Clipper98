namespace Clipper98;

using System.Windows.Controls;
using System.Windows.Controls.Primitives;

public partial class MainWindow
{
    // Compatibility fields for controls referenced in v2.0.0 MainWindow.xaml.cs
    private readonly Button ClearOutputFolderButton = new();
    private readonly CheckBox ColdOpenVoCheckBox = new();
    private readonly ComboBox CustomSubtitlePresetBox = new();
    private readonly Button DeleteSubtitlePresetButton = new();
    private readonly ToggleButton FlowAutoCatchToggle = new();
    private readonly CheckBox FlowAutoNextCheckBox = new();
    private readonly ListBox FlowClipsList = new();
    private readonly TextBox FlowHeroPathBox = new();
    private readonly Image FlowHeroPreviewImage = new();
    private readonly TextBox FlowManifestPathBox = new();
    private readonly Button FlowOpenOutputButton = new();
    private readonly TextBox FlowPromptBox = new();
    private readonly Button FlowRenderVideoButton = new();
    private readonly TextBlock FlowResultPathText = new();
    private readonly Image FlowResultPreviewImage = new();
    private readonly TextBlock FlowStatusText = new();
    private readonly CheckBox FlowUseThumbnailCheckBox = new() { IsChecked = true };
    private readonly ComboBox OpeningAnimationPresetBox = new();
    private readonly CheckBox OpeningMotionCheckBox = new() { IsChecked = true };
    private readonly TextBox OpeningMotionDurationBox = new();
    private readonly ComboBox OpeningTransitionPresetBox = new();
    private readonly ComboBox PreviewModeBox = new();
    private readonly Image PreviewThumbnailImage = new();
    private readonly TextBox SubtitlePresetNameBox = new();
    private readonly CheckBox ThumbnailBadgeCheckBox = new();
    private readonly TextBox ThumbnailBadgeColorBox = new() { Text = "#D9232E" };
    private readonly ComboBox ThumbnailBadgeShapeBox = new();
    private readonly TextBox ThumbnailFirstLineColorBox = new() { Text = "#FFFFFF" };
    private readonly ComboBox ThumbnailFontBox = new();
    private readonly TextBlock ThumbnailFontSizeLabel = new();
    private readonly Slider ThumbnailFontSizeSlider = new();
    private readonly TextBox ThumbnailHookBox = new();
    private readonly CheckBox ThumbnailHookEnabledCheckBox = new() { IsChecked = true };
    private readonly ToggleButton ThumbnailGeneratorModeButton = new();
    private readonly TextBlock ThumbnailPositionLabel = new();
    private readonly Slider ThumbnailPositionSlider = new();
    private readonly TextBox ThumbnailSecondLineColorBox = new() { Text = "#FFF000" };
    private readonly StackPanel ThumbnailStylePanel = new();
    private readonly TextBox UrlBox = new();

    private void RefreshCustomSubtitlePresets(string? selectName = null) => LoadSavedSubtitlePresets(selectName);
}
