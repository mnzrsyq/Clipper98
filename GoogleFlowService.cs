namespace Clipper98;

using System.IO;
using Microsoft.Playwright;

public sealed class GoogleFlowService : IAsyncDisposable
{
    private const string FlowUrl = "https://flow.google";
    private IPlaywright? _playwright;
    private IBrowserContext? _context;
    private IPage? _page;

    private static string ProfileDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Clipper98",
        "playwright-flow-profile");

    private static string ProfileVersionMarker => Path.Combine(ProfileDir, ".msedge_stealth_v1");

    private static void ResetProfileOnceIfNeeded()
    {
        try
        {
            if (Directory.Exists(ProfileDir) && !File.Exists(ProfileVersionMarker))
            {
                Directory.Delete(ProfileDir, recursive: true);
            }
            Directory.CreateDirectory(ProfileDir);
            File.WriteAllText(ProfileVersionMarker, "ok");
        }
        catch
        {
            Directory.CreateDirectory(ProfileDir);
        }
    }

    private static async Task HumanDelayAsync(IPage page, int minMs, int maxMs)
    {
        await page.WaitForTimeoutAsync(Random.Shared.Next(minMs, maxMs));
    }

    private async Task<IPage> EnsurePageAsync(Action<string> log, CancellationToken ct)
    {
        if (_page is not null && !_page.IsClosed)
        {
            return _page;
        }

        ResetProfileOnceIfNeeded();
        _playwright ??= await Playwright.CreateAsync();

        var launchOptions = new BrowserTypeLaunchPersistentContextOptions
        {
            Headless = false,
            ViewportSize = new ViewportSize { Width = 1366, Height = 860 },
            AcceptDownloads = true,
            Args = new[]
            {
                "--disable-blink-features=AutomationControlled",
                "--new-window",
                "--no-first-run",
                "--no-default-browser-check"
            },
            IgnoreDefaultArgs = new[]
            {
                "--enable-automation",
                "--use-mock-keychain"
            }
        };

        try
        {
            launchOptions.Channel = "msedge";
            _context = await _playwright.Chromium.LaunchPersistentContextAsync(ProfileDir, launchOptions);
            log("Launched Microsoft Edge (native Windows browser).");
        }
        catch
        {
            try
            {
                launchOptions.Channel = "chrome";
                _context = await _playwright.Chromium.LaunchPersistentContextAsync(ProfileDir, launchOptions);
                log("Launched Google Chrome.");
            }
            catch
            {
                launchOptions.Channel = null;
                _context = await _playwright.Chromium.LaunchPersistentContextAsync(ProfileDir, launchOptions);
                log("Launched fallback Chromium.");
            }
        }

        await _context.AddInitScriptAsync(
            "Object.defineProperty(navigator, 'webdriver', { get: () => undefined });" +
            "for (const key of Object.keys(window)) { if (key.startsWith('cdc_') || key.startsWith('$cdc_')) { try { delete window[key]; } catch {} } }");

        _page = _context.Pages.Count > 0 ? _context.Pages[0] : await _context.NewPageAsync();
        log("Opening https://flow.google ...");
        await _page.GotoAsync(FlowUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
        ct.ThrowIfCancellationRequested();
        return _page;
    }

    public async Task OpenFlowAsync(Action<string> log, CancellationToken ct = default)
    {
        var page = await EnsurePageAsync(log, ct);
        await page.BringToFrontAsync();
        log("Google Flow browser is open. Sign in with your Google account if prompted.");
    }

    private static async Task<ILocator?> FindPromptEditorAsync(IPage page)
    {
        var loc = page.Locator("div.ProseMirror[contenteditable='true'], [contenteditable='true'].ProseMirror").First;
        if (await loc.CountAsync() > 0 && await loc.IsVisibleAsync())
        {
            return loc;
        }
        return null;
    }

    private static async Task ClearAttachedMediaAsync(IPage page, Action<string> log)
    {
        var removeChips = page.Locator("button[aria-label*='Remove'], button[aria-label*='Delete'], button:has(mat-icon:has-text('close'))");
        var count = await removeChips.CountAsync();
        for (int i = count - 1; i >= 0; i--)
        {
            var btn = removeChips.Nth(i);
            var box = await btn.BoundingBoxAsync();
            if (box is not null && box.Y > 650 && await btn.IsVisibleAsync())
            {
                await btn.ClickAsync();
                log("Cleared previous reference frame from prompt.");
                await HumanDelayAsync(page, 400, 800);
            }
        }
    }

    private static async Task<HashSet<string>> CaptureExistingTileSrcsAsync(IPage page)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        var imgs = page.Locator("flow-image-tile img.image");
        var count = await imgs.CountAsync();
        for (int i = 0; i < count; i++)
        {
            var src = await imgs.Nth(i).GetAttributeAsync("src");
            if (!string.IsNullOrWhiteSpace(src))
            {
                set.Add(src);
            }
        }
        return set;
    }

    public async Task<string?> GenerateThumbnailAsync(
        string heroImagePath,
        string prompt,
        string outputImagePath,
        Action<string> log,
        CancellationToken ct = default)
    {
        var page = await EnsurePageAsync(log, ct);
        await page.BringToFrontAsync();

        if (!page.Url.Contains("flow.google", StringComparison.OrdinalIgnoreCase))
        {
            await page.GotoAsync(FlowUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded, Timeout = 45000 });
        }

        if (page.Url.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase))
        {
            log("Google Sign-In required. Please sign in in the opened browser window, then click Generate again.");
            return null;
        }

        var promptInput = await FindPromptEditorAsync(page);
        if (promptInput is null)
        {
            var newProjectBtn = page.Locator("button:has-text('New project'), a:has-text('New project')").First;
            if (await newProjectBtn.CountAsync() > 0 && await newProjectBtn.IsVisibleAsync())
            {
                log("Clicking 'New project'...");
                await HumanDelayAsync(page, 600, 1200);
                await newProjectBtn.ClickAsync();
            }

            for (int i = 0; i < 15; i++)
            {
                ct.ThrowIfCancellationRequested();
                promptInput = await FindPromptEditorAsync(page);
                if (promptInput is not null) break;
                await page.WaitForTimeoutAsync(1000);
            }
        }

        if (promptInput is null)
        {
            log("Could not locate ProseMirror prompt input. Please open a project workspace in Flow.");
            return null;
        }

        await HumanDelayAsync(page, 1000, 1800);

        var settingsSummary = page.Locator("span.settings-summary").First;
        if (await settingsSummary.CountAsync() > 0 && await settingsSummary.IsVisibleAsync())
        {
            var summaryText = await settingsSummary.InnerTextAsync();
            if (!summaryText.Contains("crop_9_16", StringComparison.OrdinalIgnoreCase) &&
                !summaryText.Contains("9:16", StringComparison.OrdinalIgnoreCase))
            {
                log("Switching aspect ratio to 9:16...");
                await settingsSummary.ClickAsync();
                await HumanDelayAsync(page, 500, 900);

                var imageTab = page.Locator("button[role='radio']:has-text('Image'), button:has(span.toggle-text:has-text('Image'))").First;
                if (await imageTab.CountAsync() > 0 && await imageTab.IsVisibleAsync())
                {
                    await imageTab.ClickAsync();
                    await HumanDelayAsync(page, 350, 700);
                }

                var ratio916Btn = page.Locator("button[role='radio']:has(span.toggle-text:has-text('9:16')), button:has(mat-icon:has-text('crop_9_16'))").First;
                if (await ratio916Btn.CountAsync() > 0 && await ratio916Btn.IsVisibleAsync())
                {
                    await ratio916Btn.ClickAsync();
                    await HumanDelayAsync(page, 350, 700);
                }

                await promptInput.ClickAsync();
                await HumanDelayAsync(page, 350, 700);
            }
        }

        await ClearAttachedMediaAsync(page, log);

        if (!string.IsNullOrWhiteSpace(heroImagePath) && File.Exists(heroImagePath))
        {
            var addBtn = page.Locator("button:has(mat-icon.add-menu-icon:has-text('add')), button:has(mat-icon:has-text('add'))").First;
            if (await addBtn.CountAsync() > 0 && await addBtn.IsVisibleAsync())
            {
                log($"Uploading hero frame: {Path.GetFileName(heroImagePath)}");
                await HumanDelayAsync(page, 500, 1000);
                await addBtn.ClickAsync();
                await HumanDelayAsync(page, 500, 900);

                var uploadMediaBtn = page.Locator("span.upload-text:has-text('Upload media'), button:has-text('Upload media'), [role='menuitem']:has-text('Upload media')").First;
                if (await uploadMediaBtn.CountAsync() > 0 && await uploadMediaBtn.IsVisibleAsync())
                {
                    var chooserTask = page.WaitForFileChooserAsync(new PageWaitForFileChooserOptions { Timeout = 10000 });
                    await uploadMediaBtn.ClickAsync();
                    var fileChooser = await chooserTask;

                    await fileChooser.SetFilesAsync(heroImagePath);
                    log("File selected, waiting for 'Add to prompt'...");

                    var addToPromptBtn = page.Locator("button:has-text('Add to prompt')").First;
                    for (int i = 0; i < 20; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (await addToPromptBtn.CountAsync() > 0 && await addToPromptBtn.IsVisibleAsync() && await addToPromptBtn.IsEnabledAsync())
                        {
                            await HumanDelayAsync(page, 400, 900);
                            await addToPromptBtn.ClickAsync();
                            log("Hero frame added to prompt.");
                            await HumanDelayAsync(page, 800, 1400);
                            break;
                        }
                        await page.WaitForTimeoutAsync(500);
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(prompt))
        {
            log("Entering thumbnail prompt...");
            await promptInput.ClickAsync();
            await HumanDelayAsync(page, 300, 600);
            await page.Keyboard.PressAsync("Control+A");
            await page.Keyboard.PressAsync("Backspace");
            await page.Keyboard.InsertTextAsync(prompt);
            await HumanDelayAsync(page, 700, 1300);
        }

        var existingSrcs = await CaptureExistingTileSrcsAsync(page);
        var existingCount = existingSrcs.Count;

        var submitButton = page.Locator("button[aria-label='Start generation']").First;
        if (await submitButton.CountAsync() > 0 && await submitButton.IsEnabledAsync())
        {
            log("Clicking 'Start generation'...");
            await submitButton.ClickAsync();
        }
        else
        {
            log("Start generation button not enabled, pressing Enter...");
            await promptInput.PressAsync("Enter");
        }

        log("Waiting for Google Flow generation...");
        await page.WaitForTimeoutAsync(9000);

        var deadline = DateTime.UtcNow.AddSeconds(80);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            var failedBanner = page.Locator("text='unusual activity', text='We noticed some unusual activity'").First;
            if (await failedBanner.CountAsync() > 0 && await failedBanner.IsVisibleAsync())
            {
                log("Google Flow paused generation ('unusual activity' rate limit). Wait 15-30 minutes before resuming.");
                return null;
            }

            var isGenerating = await page.Locator("[role='progressbar'], mat-spinner, mat-progress-bar").CountAsync() > 0;
            if (!isGenerating)
            {
                ILocator? newTile = null;
                var imgs = page.Locator("flow-image-tile img.image");
                var currentCount = await imgs.CountAsync();

                for (int idx = 0; idx < currentCount; idx++)
                {
                    var candidate = imgs.Nth(idx);
                    var src = await candidate.GetAttributeAsync("src");
                    if (!string.IsNullOrWhiteSpace(src) && !existingSrcs.Contains(src))
                    {
                        newTile = candidate;
                        break;
                    }
                }

                if (newTile is null && currentCount > existingCount)
                {
                    newTile = imgs.First;
                }

                if (newTile is not null && await newTile.IsVisibleAsync())
                {
                    log("Generation finished! Opening context menu on new tile...");
                    await HumanDelayAsync(page, 900, 1600);

                    await newTile.HoverAsync();
                    await HumanDelayAsync(page, 300, 600);
                    await newTile.ClickAsync(new LocatorClickOptions { Button = MouseButton.Right });
                    await HumanDelayAsync(page, 500, 900);

                    var downloadMenu = page.Locator("[role='menuitem']:has-text('Download'), button:has-text('Download'), span:has-text('Download')").Last;
                    if (await downloadMenu.CountAsync() > 0 && await downloadMenu.IsVisibleAsync())
                    {
                        await downloadMenu.HoverAsync();
                        await HumanDelayAsync(page, 450, 800);

                        var originalSizeBtn = page.Locator("span.caption:has-text('Original size'), [role='menuitem']:has-text('Original size'), button:has-text('Original size')").First;
                        if (await originalSizeBtn.CountAsync() > 0 && await originalSizeBtn.IsVisibleAsync())
                        {
                            var downloadTask = page.WaitForDownloadAsync(new PageWaitForDownloadOptions { Timeout = 20000 });
                            await originalSizeBtn.ClickAsync();
                            var download = await downloadTask;

                            Directory.CreateDirectory(Path.GetDirectoryName(outputImagePath)!);
                            await download.SaveAsAsync(outputImagePath);
                            log($"Saved Original Size thumbnail: {outputImagePath}");
                            return outputImagePath;
                        }
                    }

                    await page.Keyboard.PressAsync("Escape");
                }
            }

            await page.WaitForTimeoutAsync(1800);
        }

        log("Timed out waiting for 'Original size' download. Check the browser window to inspect the generated image.");
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        if (_context is not null)
        {
            await _context.CloseAsync();
            _context = null;
        }

        _playwright?.Dispose();
        _playwright = null;
        _page = null;
    }
}