using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace Clipper98;

/// <summary>Tab "Animated": generator video edukasi vertikal 3D (animated_engine.py).</summary>
public partial class MainWindow
{
    private readonly ObservableCollection<AnimatedVideoItem> _animatedItems = [];
    private AnimatedSettings _animatedSettings = new();
    private string? _animatedJobPath;
    private CancellationTokenSource? _animatedCts;
    private bool _animatedRunning;
    private bool _animatedReady;

    private void InitializeAnimatedTab()
    {
        _animatedSettings = AnimatedSettings.Load();
        AnimatedWatermarkBox.Text = _animatedSettings.Watermark;
        SetCombo(AnimatedVoiceBox, _animatedSettings.Voice);
        if (AnimatedVoiceBox.SelectedItem is null) AnimatedVoiceBox.SelectedIndex = 0;
        AnimatedAutoPublishCheckBox.IsChecked = _animatedSettings.AutoPublish;
        AnimatedOutputBox.Text = _animatedSettings.OutputFolder;
        AnimatedQueueGrid.ItemsSource = _animatedItems;
        _animatedItems.CollectionChanged += (_, _) => UpdateAnimatedSummary();
        _animatedReady = true;
        UpdateAnimatedSummary();
    }

    private void ShutdownAnimatedTab()
    {
        try { _animatedCts?.Cancel(); } catch { /* sudah selesai */ }
    }

    private string CurrentAnimatedVoice() => SelectedText(AnimatedVoiceBox, AnimatedSettings.DefaultVoice);

    private void AnimatedSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (!_animatedReady) return;
        _animatedSettings.Watermark = AnimatedWatermarkBox.Text.Trim();
        _animatedSettings.Voice = CurrentAnimatedVoice();
        _animatedSettings.AutoPublish = AnimatedAutoPublishCheckBox.IsChecked == true;
        _animatedSettings.Save();
        foreach (var item in _animatedItems) item.ApplyDefaultVoice(_animatedSettings.Voice);
    }

    private void AnimatedVoice_Changed(object sender, SelectionChangedEventArgs e) => AnimatedSetting_Changed(sender, e);

    private void UpdateAnimatedSummary()
    {
        if (!_animatedReady) return;
        var selected = _animatedItems.Count(item => item.IsSelected);
        var beats = _animatedItems.Where(item => item.IsSelected).Sum(item => item.BeatCount);
        AnimatedSummaryText.Text = _animatedItems.Count == 0
            ? "0 videos"
            : $"{_animatedItems.Count} videos · {selected} selected · {beats} beats";
        AnimatedEmptyText.Visibility = _animatedItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AnimatedStartButton.IsEnabled = !_animatedRunning && selected > 0;
        AnimatedClearButton.IsEnabled = !_animatedRunning && _animatedItems.Count > 0;
    }

    private void AnimatedQueueGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(UpdateAnimatedSummary), System.Windows.Threading.DispatcherPriority.Background);

    private void AnimatedImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog
        {
            Title = "Select the Animated job file",
            Filter = "Animated job (*.py)|*.py|All files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            var loaded = AnimatedJobScript.Load(dialog.FileName, CurrentAnimatedVoice());
            _animatedItems.Clear();
            foreach (var item in loaded) _animatedItems.Add(item);
            _animatedJobPath = dialog.FileName;
            AnimatedJobPathText.Text = dialog.FileName;
            var invalid = loaded.Count(item => item.BeatCount == 0);
            WriteLog($"Animated job imported: {Path.GetFileName(dialog.FileName)} · {loaded.Count} videos"
                + (invalid > 0 ? $" · warning: {invalid} without beats are skipped" : string.Empty));
            SetStatus("STATUS: Animated job imported. Review the queue, then press START RENDER.");
            UpdateAnimatedSummary();
        }
        catch (Exception ex)
        {
            WriteLog("ERROR: Could not import the Animated job. " + ex.Message);
            SetStatus("STATUS: Could not import the Animated job.", true);
            WpfMessageBox.Show(this, ex.Message, "Animated job", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AnimatedClear_Click(object sender, RoutedEventArgs e)
    {
        if (_animatedRunning) return;
        _animatedItems.Clear();
        _animatedJobPath = null;
        AnimatedJobPathText.Text = "No job file imported.";
        SetStatus("STATUS: Animated queue cleared.");
    }

    private void AnimatedBrowse_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select the Animated output folder",
            SelectedPath = Directory.Exists(AnimatedOutputBox.Text) ? AnimatedOutputBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
        AnimatedOutputBox.Text = dialog.SelectedPath;
        _animatedSettings.OutputFolder = dialog.SelectedPath;
        _animatedSettings.Save();
        SetStatus("STATUS: Animated output folder saved.");
    }

    private void AnimatedOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AnimatedOutputBox.Text);
        Process.Start(new ProcessStartInfo { FileName = AnimatedOutputBox.Text, UseShellExecute = true });
    }

    private void AnimatedStop_Click(object sender, RoutedEventArgs e)
    {
        if (!_animatedRunning) return;
        AnimatedStopButton.IsEnabled = false;
        SetStatus("STATUS: Stopping the Animated render...");
        WriteLog("Stopping the Animated render...");
        _animatedCts?.Cancel();
    }

    private void SetAnimatedBusy(bool busy)
    {
        _animatedRunning = busy;
        AnimatedImportButton.IsEnabled = !busy;
        AnimatedWatermarkBox.IsEnabled = !busy;
        AnimatedVoiceBox.IsEnabled = !busy;
        AnimatedAutoPublishCheckBox.IsEnabled = !busy;
        AnimatedBrowseButton.IsEnabled = !busy;
        AnimatedQueueGrid.IsReadOnly = busy;
        AnimatedStopButton.IsEnabled = busy;
        // Tab Editor/Thumbnail memakai log dan progress bar yang sama dengan render Editor.
        EditorModeButton.IsEnabled = !busy;
        ThumbnailModeButton.IsEnabled = !busy;
        ImportScriptButton.IsEnabled = !busy;
        SetupButton.IsEnabled = !busy;
        AnimatedStartButton.Content = busy ? "RENDERING..." : "START RENDER";
        Cursor = busy ? System.Windows.Input.Cursors.AppStarting : System.Windows.Input.Cursors.Arrow;
        UpdateAnimatedSummary();
    }

    private async void AnimatedStart_Click(object sender, RoutedEventArgs e)
    {
        if (_animatedRunning) return;
        if (!EditorModeButton.IsEnabled)
        {
            SetStatus("STATUS: Another render is running. Wait for it to finish first.", true);
            return;
        }

        var selected = _animatedItems.Where(item => item.IsSelected).ToList();
        if (_animatedJobPath is null || selected.Count == 0)
        {
            SetStatus("STATUS: Import a job file and select at least one video.", true);
            return;
        }

        var engine = Path.Combine(AppContext.BaseDirectory, "animated", "animated_engine.py");
        if (!File.Exists(engine))
        {
            WpfMessageBox.Show(this, "animated_engine.py was not found next to Clipper98.exe (animated folder).",
                "Animated engine", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var output = AnimatedOutputBox.Text;
        try { Directory.CreateDirectory(output); }
        catch (Exception ex)
        {
            SetStatus("STATUS: The output folder is not usable. " + ex.Message, true);
            return;
        }

        foreach (var item in _animatedItems)
        {
            item.Status = item.IsSelected ? "Queued" : "Skipped";
            item.OutputPath = string.Empty;
        }

        SetAnimatedBusy(true);
        _animatedCts = new CancellationTokenSource();
        var ct = _animatedCts.Token;
        var watch = Stopwatch.StartNew();
        WorkProgress.IsIndeterminate = true;
        try
        {
            SetStatus("STATUS: Preparing Python, Edge-TTS and Playwright (the first run downloads components)...");
            var prepare = new Progress<JobProgress>(p =>
            {
                if (string.IsNullOrWhiteSpace(p.Message)) return;
                WriteLog(p.Message);
                SetStatus("STATUS: " + p.Message);
            });
            var python = await new TtsService().EnsureAnimatedPythonAsync(prepare, ct);

            var args = new List<string>
            {
                "-X", "utf8", "-u", engine, _animatedJobPath,
                "--outdir", output,
                "--default-voice", CurrentAnimatedVoice()
            };
            var watermark = AnimatedWatermarkBox.Text.Trim();
            if (watermark.Length > 0) args.AddRange(["--watermark", watermark]);
            if (selected.Count != _animatedItems.Count)
                args.AddRange(["--only", string.Join(',', selected.Select(item => item.Number))]);

            WriteLog($"Animated render started: {selected.Count} video(s) → {output}");
            var result = await ProcessRunner.RunAsync(
                python, args, Path.GetDirectoryName(engine), line => { Dispatcher.InvokeAsync(() => HandleAnimatedLine(line)); },
                ct, priority: ProcessPriorityClass.Normal);

            foreach (var item in selected.Where(i => i.Status is "Queued" or "Rendering"))
                item.Status = "Failed";

            var done = selected.Count(i => i.Status == "Done");
            var failed = selected.Count(i => i.Status == "Failed");
            WorkProgress.IsIndeterminate = false;
            if (result.ExitCode is 0 or 3 && failed == 0)
            {
                WorkProgress.Value = 100;
                WriteLog($"Completed Animated render: {done} video(s) in {watch.Elapsed:hh\\:mm\\:ss}. METADATA_KONTEN.md is in {output}");
                SetStatus($"STATUS: Animated render finished · {done} video(s).");
            }
            else
            {
                WriteLog($"ERROR: Animated render ended with {failed} failed video(s) (exit code {result.ExitCode}). {result.Tail(4)}");
                SetStatus($"STATUS: Animated render finished with errors · {done} done, {failed} failed. See the log.", true);
            }
        }
        catch (OperationCanceledException)
        {
            foreach (var item in _animatedItems.Where(i => i.Status is "Queued" or "Rendering")) item.Status = "Cancelled";
            WriteLog("Animated render cancelled.");
            SetStatus("STATUS: Animated render cancelled.");
        }
        catch (Exception ex)
        {
            foreach (var item in _animatedItems.Where(i => i.Status is "Queued" or "Rendering")) item.Status = "Failed";
            WriteLog("ERROR: Animated render failed. " + ex.Message);
            SetStatus("STATUS: Animated render failed. " + ex.Message, true);
        }
        finally
        {
            try
            {
                foreach (var partial in Directory.EnumerateFiles(output, "*.partial.mp4")) File.Delete(partial);
            }
            catch { /* file masih dipakai atau folder hilang */ }
            WorkProgress.IsIndeterminate = false;
            _animatedCts?.Dispose();
            _animatedCts = null;
            SetAnimatedBusy(false);
        }
    }

    /// <summary>Mem-parse keluaran animated_engine.py (protokol "@@KIND|field|...") dan baris log biasa.</summary>
    private void HandleAnimatedLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        if (!line.StartsWith("@@", StringComparison.Ordinal))
        {
            WriteLog(line.TrimEnd());
            return;
        }

        var parts = line.TrimEnd().Split('|');
        switch (parts[0])
        {
            case "@@STAGE" when parts.Length > 1:
                WriteLog(parts[1]);
                SetStatus("STATUS: " + parts[1]);
                break;

            case "@@PROGRESS" when parts.Length > 1:
                if (double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                {
                    WorkProgress.IsIndeterminate = false;
                    WorkProgress.Value = Math.Clamp(percent, 0, 100);
                }
                if (parts.Length > 2) SetStatus("STATUS: " + parts[2]);
                break;

            case "@@VIDEO" when parts.Length > 2 && int.TryParse(parts[1], out var number):
                var item = _animatedItems.FirstOrDefault(candidate => candidate.Number == number);
                var text = parts.Length > 3 ? string.Join('|', parts.Skip(3)) : string.Empty;
                if (item is null) break;
                switch (parts[2])
                {
                    case "running":
                        item.Status = "Rendering";
                        break;
                    case "done":
                        item.Status = "Done";
                        item.OutputPath = text;
                        WriteLog($"Completed: {text}");
                        if (_animatedSettings.AutoPublish) AddAnimatedToPublisher(item);
                        break;
                    case "failed":
                        item.Status = "Failed";
                        WriteLog($"ERROR: video {number} failed. {text}");
                        break;
                }
                break;
        }
    }

    private void AddAnimatedToPublisher(AnimatedVideoItem item)
    {
        if (string.IsNullOrWhiteSpace(item.OutputPath) || !File.Exists(item.OutputPath)) return;
        var voice = item.Voice ?? string.Empty;
        var clip = new ClipCandidate
        {
            Name = Path.GetFileNameWithoutExtension(item.OutputPath),
            YouTubeTitle = item.YouTubeTitle,
            YouTubeDescription = item.PublishDescription,
            TargetMarket = voice.StartsWith("id-", StringComparison.OrdinalIgnoreCase) ? "ID"
                : voice.StartsWith("en-", StringComparison.OrdinalIgnoreCase) ? "US" : string.Empty,
            MarketLanguage = voice.Length >= 2 ? voice[..2].ToLowerInvariant() : string.Empty
        };
        AddRenderedClipToUploadQueue(item.OutputPath, clip);
    }
}
