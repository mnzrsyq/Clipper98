using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clipper98;

/// <summary>Satu baris pada antrean tab Animated.</summary>
public sealed class AnimatedVideoItem : INotifyPropertyChanged
{
    private bool _isSelected = true;
    private string _status = "Ready";
    private string _voice = string.Empty;

    /// <summary>Nomor 1-based video di dalam file job (dipakai untuk --only pada engine).</summary>
    public int Number { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }

    public string Title { get; init; } = string.Empty;

    /// <summary>Voice yang tertulis di job (sudah dinormalkan), atau null bila memakai voice default.</summary>
    public string? ExplicitVoice { get; init; }

    public string Voice
    {
        get => _voice;
        private set { if (_voice == value) return; _voice = value; OnPropertyChanged(); }
    }

    public int BeatCount { get; init; }

    public string Status
    {
        get => _status;
        set { if (_status == value) return; _status = value; OnPropertyChanged(); }
    }

    public string OutputPath { get; set; } = string.Empty;
    public string YouTubeTitle { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Hashtags { get; init; } = string.Empty;

    public string PublishDescription => string.IsNullOrWhiteSpace(Hashtags)
        ? Description
        : (Description.TrimEnd() + "\n\n" + Hashtags).Trim();

    public void ApplyDefaultVoice(string defaultVoice) => Voice = ExplicitVoice ?? defaultVoice;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Pengaturan tab Animated. Disimpan sebagai JSON biasa (tidak ada rahasia di dalamnya).</summary>
public sealed class AnimatedSettings
{
    public const string DefaultVoice = "id-ID-ArdiNeural";

    public string OutputFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Clipper98", "Animated");
    public string Watermark { get; set; } = string.Empty;
    public string Voice { get; set; } = DefaultVoice;
    public bool AutoPublish { get; set; }

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Clipper98", "animated-settings.json");

    public static AnimatedSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new AnimatedSettings();
            return JsonSerializer.Deserialize<AnimatedSettings>(File.ReadAllText(SettingsPath)) ?? new AnimatedSettings();
        }
        catch { return new AnimatedSettings(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* pengaturan tidak kritis */ }
    }
}

/// <summary>
/// Membaca file job Animated (VIDEOS = [...]) tanpa mengeksekusinya, sama seperti ClipperJobScript:
/// teks literal Python dinormalkan menjadi JSON lalu dibaca.
/// </summary>
public static class AnimatedJobScript
{
    private static readonly Regex Assignment = new(@"(?m)^[ \t]*VIDEOS\s*(?::[^=\r\n]+)?=\s*", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> VoiceAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ardi"] = "id-ID-ArdiNeural",
        ["gadis"] = "id-ID-GadisNeural"
    };

    private static readonly Regex VoicePattern = new(@"^[a-z]{2,3}-[A-Z]{2}-[A-Za-z]+Neural$", RegexOptions.Compiled);
    private static readonly Regex SentenceSplit = new(@"(?<=[.!?])\s+", RegexOptions.Compiled);

    public static List<AnimatedVideoItem> Load(string path, string defaultVoice)
    {
        var source = File.ReadAllText(path).TrimStart('﻿');
        var match = Assignment.Match(source);
        if (!match.Success)
            throw new InvalidOperationException("File ini tidak berisi VIDEOS = [ ... ]. Lihat animated\\job_animated_example.py untuk format yang benar.");

        var literal = ExtractList(source, match.Index + match.Length);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(ClipperJobScript.NormalizePythonData(literal),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                $"VIDEOS tidak bisa dibaca ({ex.Message}). Gunakan data literal saja (string, angka, list, dict); file tidak pernah dieksekusi.", ex);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array || document.RootElement.GetArrayLength() == 0)
                throw new InvalidOperationException("VIDEOS harus berupa list yang berisi minimal satu video.");

            var items = new List<AnimatedVideoItem>();
            var number = 0;
            foreach (var element in document.RootElement.EnumerateArray())
            {
                number++;
                items.Add(ReadItem(element, number, defaultVoice));
            }
            return items;
        }
    }

    private static AnimatedVideoItem ReadItem(JsonElement element, int number, string defaultVoice)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return Invalid(number, $"Video #{number}", "Bukan objek", defaultVoice);

        var title = Text(element, "title", "judul");
        if (title.Length == 0) title = $"Video {number}";

        string? explicitVoice = null;
        var voiceText = Text(element, "voice", "voice_id");
        if (voiceText.Length > 0)
        {
            if (VoiceAliases.TryGetValue(voiceText, out var alias)) voiceText = alias;
            if (VoicePattern.IsMatch(voiceText)) explicitVoice = voiceText;
        }

        var beats = CountBeats(element);
        var hashtags = ReadHashtags(element);
        var description = Text(element, "description", "youtube_description");
        if (description.Length == 0) description = FirstSentences(element);
        var ytTitle = Text(element, "youtube_title");
        if (ytTitle.Length == 0) ytTitle = title;
        if (ytTitle.Length > 100) ytTitle = ytTitle[..100];

        var item = new AnimatedVideoItem
        {
            Number = number,
            Title = title,
            ExplicitVoice = explicitVoice,
            BeatCount = beats,
            YouTubeTitle = ytTitle,
            Description = description.Length > 4800 ? description[..4800] : description,
            Hashtags = hashtags,
            IsSelected = beats > 0,
            Status = beats > 0 ? "Ready" : "Invalid: no beats"
        };
        item.ApplyDefaultVoice(defaultVoice);
        return item;
    }

    private static AnimatedVideoItem Invalid(int number, string title, string reason, string defaultVoice)
    {
        var item = new AnimatedVideoItem { Number = number, Title = title, IsSelected = false, Status = "Invalid: " + reason };
        item.ApplyDefaultVoice(defaultVoice);
        return item;
    }

    private static string Text(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
            if (obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
                return value.GetString()!.Trim();
        return string.Empty;
    }

    private static int CountBeats(JsonElement obj)
    {
        foreach (var name in new[] { "beats", "sentences", "kalimat" })
            if (obj.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array)
                return list.GetArrayLength();
        var script = Text(obj, "script", "narration", "narasi");
        return script.Length == 0 ? 0 : SentenceSplit.Split(script).Count(part => !string.IsNullOrWhiteSpace(part));
    }

    private static string FirstSentences(JsonElement obj)
    {
        var sentences = new List<string>();
        foreach (var name in new[] { "beats", "sentences", "kalimat" })
        {
            if (!obj.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            foreach (var beat in list.EnumerateArray())
            {
                var text = beat.ValueKind == JsonValueKind.String
                    ? beat.GetString() ?? string.Empty
                    : beat.ValueKind == JsonValueKind.Object ? Text(beat, "text", "narration", "sentence", "kalimat") : string.Empty;
                if (text.Length > 0) sentences.Add(text.Trim());
                if (sentences.Count == 2) return string.Join(" ", sentences);
            }
            return string.Join(" ", sentences);
        }
        var script = Text(obj, "script", "narration", "narasi");
        return string.Join(" ", SentenceSplit.Split(script).Take(2));
    }

    private static string ReadHashtags(JsonElement obj)
    {
        var tags = new List<string>();
        if (obj.TryGetProperty("hashtags", out var value))
        {
            if (value.ValueKind == JsonValueKind.Array)
                tags.AddRange(value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? string.Empty));
            else if (value.ValueKind == JsonValueKind.String)
                tags.AddRange((value.GetString() ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        if (tags.Count == 0) tags.AddRange(["#shorts", "#edukasi", "#sains"]);
        return string.Join(' ', tags.Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim().StartsWith('#') ? t.Trim() : "#" + t.Trim()));
    }

    /// <summary>Mengambil literal list "[ ... ]" sampai kurung penutupnya; sadar string, triple-quote, dan komentar Python.</summary>
    private static string ExtractList(string source, int start)
    {
        while (start < source.Length && char.IsWhiteSpace(source[start])) start++;
        if (start >= source.Length || source[start] != '[')
            throw new InvalidOperationException("VIDEOS harus diikuti sebuah list: VIDEOS = [ ... ]");

        var depth = 0;
        for (var i = start; i < source.Length; i++)
        {
            var ch = source[i];
            if (ch == '#')
            {
                while (i < source.Length && source[i] is not '\r' and not '\n') i++;
                continue;
            }
            if (ch is '"' or '\'')
            {
                var triple = i + 2 < source.Length && source[i + 1] == ch && source[i + 2] == ch;
                i += triple ? 3 : 1;
                while (i < source.Length)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == ch && (!triple || (i + 2 < source.Length && source[i + 1] == ch && source[i + 2] == ch)))
                    {
                        if (triple) i += 2;
                        break;
                    }
                    i++;
                }
                continue;
            }
            if (ch is '[' or '{') depth++;
            else if (ch is ']' or '}')
            {
                depth--;
                if (depth == 0) return source[start..(i + 1)];
            }
        }
        throw new InvalidOperationException("File job terpotong: kurung penutup VIDEOS tidak ditemukan.");
    }
}
