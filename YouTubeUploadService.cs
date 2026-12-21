using System.Diagnostics;
using System.Text;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Requests;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Services;
using Google.Apis.YouTube.v3;
using Google.Apis.YouTube.v3.Data;
using Google.Apis.Upload;
using Google.Apis.Requests;

namespace Clipper98;

public sealed record BrowserOption(string Name, string? ExecutablePath);

public sealed class YouTubeUploadService
{
    private static readonly string[] YouTubeScopes =
    [
        YouTubeService.Scope.YoutubeUpload,
        YouTubeService.Scope.YoutubeReadonly
    ];

    private static readonly string[] DriveScopes =
    [
        UsedMomentsLog.DriveFileScope
    ];

    public ITokenAccess? DriveToken { get; private set; }

    public void Disconnect() => DriveToken = null;

    public static List<BrowserOption> DetectInstalledBrowsers()
    {
        var browsers = new List<BrowserOption>();
        var candidates = new (string Name, string[] Paths)[]
        {
            ("Google Chrome", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "Application", "chrome.exe")
            ]),
            ("Microsoft Edge", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe")
            ]),
            ("Brave", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BraveSoftware", "Brave-Browser", "Application", "brave.exe")
            ]),
            ("Mozilla Firefox", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Mozilla Firefox", "firefox.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Mozilla Firefox", "firefox.exe")
            ]),
            ("Opera", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Opera", "opera.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Opera", "opera.exe")
            ]),
            ("Vivaldi", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vivaldi", "Application", "vivaldi.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Vivaldi", "Application", "vivaldi.exe")
            ])
        };

        foreach (var (name, paths) in candidates)
        {
            var found = paths.FirstOrDefault(File.Exists);
            if (found is not null)
                browsers.Add(new BrowserOption(name, found));
        }

        browsers.Add(new BrowserOption("Default Browser (OS)", null));
        return browsers;
    }

    public async Task<YouTubeService> ConnectAsync(string clientSecretsJson, string? browserExecutablePath, CancellationToken cancellationToken, string accountKey = "youtube_user", bool forceNewLogin = true)
        {
            DriveToken = null;
            var tokenStore = new ProtectedYouTubeTokenStore();
            if (forceNewLogin)
                await tokenStore.ClearAsync();

            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(clientSecretsJson));
            var secrets = GoogleClientSecrets.FromStream(stream).Secrets;

            // 1. Otorisasi khusus YouTube (mendukung pemilihan channel Brand Account)
            var youtubeCredential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                secrets,
                YouTubeScopes,
                accountKey,
                cancellationToken,
                tokenStore,
                new CustomBrowserCodeReceiver(browserExecutablePath));

        // 2. Otorisasi terpisah khusus Google Drive Tracker (akun Google personal)
        try
        {
            DriveToken = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                secrets,
                DriveScopes,
                accountKey + "_drive",
                cancellationToken,
                tokenStore,
                new CustomBrowserCodeReceiver(browserExecutablePath));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Jika izin Drive ditutup/dilewati, upload YouTube tetap jalan dan tracker memakai antrean lokal.
            DriveToken = null;
        }

        return new YouTubeService(new BaseClientService.Initializer
        {
            HttpClientInitializer = youtubeCredential,
            ApplicationName = "Clipper98"
        });
    }

    public async Task<string> GetActiveChannelTitleAsync(YouTubeService service, CancellationToken cancellationToken)
    {
        var request = service.Channels.List("snippet");
        request.Mine = true;
        var response = await request.ExecuteAsync(cancellationToken);
        return response.Items?.FirstOrDefault()?.Snippet?.Title ?? string.Empty;
    }

    public async Task<string> GetActiveChannelIdAsync(YouTubeService service, CancellationToken cancellationToken)
    {
        var request = service.Channels.List("snippet");
        request.Mine = true;
        var response = await request.ExecuteAsync(cancellationToken);
        return response.Items?.FirstOrDefault()?.Id ?? string.Empty;
    }

    private sealed class CustomBrowserCodeReceiver : ICodeReceiver
    {
        private readonly string? _browserExecutablePath;
        private readonly int _port;

        public CustomBrowserCodeReceiver(string? browserExecutablePath)
        {
            _browserExecutablePath = browserExecutablePath;
            using var socket = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            socket.Start();
            _port = ((System.Net.IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
        }

        public string RedirectUri => $"http://127.0.0.1:{_port}/authorize/";

        public async Task<AuthorizationCodeResponseUrl> ReceiveCodeAsync(AuthorizationCodeRequestUrl url, CancellationToken taskCancellationToken)
        {
            url.RedirectUri = RedirectUri;
            var authUrl = url.Build().AbsoluteUri;

            using var listener = new System.Net.HttpListener();
            listener.Prefixes.Add(RedirectUri);
            listener.Start();

            if (!string.IsNullOrWhiteSpace(_browserExecutablePath) && File.Exists(_browserExecutablePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = _browserExecutablePath,
                    Arguments = $"\"{authUrl}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = authUrl,
                    UseShellExecute = true
                });
            }

            using var reg = taskCancellationToken.Register(() => listener.Stop());
            var context = await listener.GetContextAsync();
            var query = context.Request.Url?.Query ?? string.Empty;

            var html = "<html><body style='font-family:sans-serif;text-align:center;padding:40px'><h2>Clipper98</h2><p>Login Google berhasil! Silakan tutup tab ini dan kembali ke aplikasi Clipper98.</p></body></html>";
            var buffer = Encoding.UTF8.GetBytes(html);
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.ContentLength64 = buffer.Length;
            await context.Response.OutputStream.WriteAsync(buffer, taskCancellationToken);
            context.Response.Close();

            var parsed = new AuthorizationCodeResponseUrl();
            foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var idx = pair.IndexOf('=');
                if (idx <= 0) continue;
                var key = Uri.UnescapeDataString(pair[..idx]);
                var val = Uri.UnescapeDataString(pair[(idx + 1)..]);
                if (key == "code") parsed.Code = val;
                else if (key == "state") parsed.State = val;
                else if (key == "error") parsed.Error = val;
                else if (key == "error_description") parsed.ErrorDescription = val;
            }
            return parsed;
        }
    }

    public async Task<Video> UploadScheduledAsync(
        YouTubeService service,
        YouTubeUploadItem item,
        IProgress<IUploadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(item.FilePath))
            throw new FileNotFoundException("The queued video file could not be found.", item.FilePath);
        if (string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 100)
            throw new InvalidOperationException("Enter a video title between 1 and 100 characters.");
        if (item.Description.Length > 5000)
            throw new InvalidOperationException("The video description cannot exceed 5,000 characters.");
        if (item.PublishAt is not { } publishAt || publishAt <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("Set a future publish time before uploading this video.");

        var video = new Video
        {
            Snippet = new VideoSnippet
            {
                Title = item.Title.Trim(),
                Description = item.Description.Trim()
            },
            Status = new VideoStatus
            {
                PrivacyStatus = "private",
                PublishAtDateTimeOffset = publishAt.ToUniversalTime(),
                SelfDeclaredMadeForKids = false
            }
        };

        await using var file = new FileStream(item.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var request = service.Videos.Insert(video, "snippet,status", file, "video/mp4");
        Video? responseVideo = null;
        request.ProgressChanged += update => progress?.Report(update);
        request.ResponseReceived += uploaded => responseVideo = uploaded;

        IUploadProgress uploadResult;
        try
        {
            uploadResult = await request.UploadAsync(cancellationToken);
        }
        catch (Google.GoogleApiException apiEx) when (IsUploadLimitExceeded(apiEx))
        {
            throw new YouTubeUploadLimitExceededException();
        }

        if (uploadResult.Status == UploadStatus.Failed)
        {
            if (uploadResult.Exception is Google.GoogleApiException failApiEx && IsUploadLimitExceeded(failApiEx))
                throw new YouTubeUploadLimitExceededException();
            throw new YouTubeUploadOutcomeUnknownException(
                $"Google API upload status: {uploadResult.Status}. {uploadResult.Exception?.ToString() ?? "No additional error details were returned."}");
        }
        if (uploadResult.Status != UploadStatus.Completed)
            throw new YouTubeUploadOutcomeUnknownException(
                $"Google API upload status: {uploadResult.Status}. Check the process log for transfer progress.");

        var finalVideo = responseVideo ?? request.ResponseBody
            ?? throw new YouTubeUploadOutcomeUnknownException(
                "Google API reported a completed transfer but returned no video record.");

        if (!string.IsNullOrWhiteSpace(finalVideo.Id))
        {
            await TryUploadThumbnailAsync(service, finalVideo.Id, item.FilePath, cancellationToken);
        }

        return finalVideo;
    }

    private static async Task TryUploadThumbnailAsync(
        YouTubeService service,
        string videoId,
        string videoFilePath,
        CancellationToken cancellationToken)
    {
        try
        {
            var jpgPath = Path.ChangeExtension(videoFilePath, ".jpg");
            var pngPath = Path.ChangeExtension(videoFilePath, ".png");
            var thumbPath = File.Exists(jpgPath) ? jpgPath : (File.Exists(pngPath) ? pngPath : null);
            if (thumbPath is null) return;

            var mimeType = thumbPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
            await using var stream = new FileStream(thumbPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var thumbRequest = service.Thumbnails.Set(videoId, stream, mimeType);
            await thumbRequest.UploadAsync(cancellationToken);
        }
        catch
        {
            // Custom thumbnail memerlukan fitur lanjutan/verifikasi nomor HP di YouTube Studio.
            // Jangan gagalkan upload video jika thumbnail ditolak oleh kuota/hak akses channel.
        }
    }

    private static bool IsUploadLimitExceeded(Google.GoogleApiException ex) =>
        ex.Error?.Errors?.Any(e =>
            string.Equals(e.Reason, "uploadLimitExceeded", StringComparison.OrdinalIgnoreCase)) == true;
}

public sealed class YouTubeUploadLimitExceededException : Exception
{
    public YouTubeUploadLimitExceededException()
        : base(
            "YouTube has reached the daily upload limit for this channel. " +
            "No video was uploaded — it is safe to retry tomorrow.\n\n" +
            "To raise this limit, verify your channel with a phone number:\n" +
            "YouTube Studio → Settings → Channel → Feature eligibility → Intermediate features → Verify.")
    {
    }
}

public sealed class YouTubeUploadOutcomeUnknownException : Exception
{
    public YouTubeUploadOutcomeUnknownException(string details)
        : base($"The upload result could not be confirmed. {details} Check YouTube Studio before retrying to avoid a duplicate upload.")
    {
    }
}
