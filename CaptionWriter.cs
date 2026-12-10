using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfFlowDirection = System.Windows.FlowDirection;

namespace Clipper98;

/// <summary>Membuat file caption ASS (gaya, pemecahan baris panjang, highlight kata).</summary>
public static class CaptionWriter
{
    /// <summary>
    /// Memecah cue panjang menjadi potongan pendek (sekitar 2 baris) supaya teks tidak menutupi video.
    /// Waktu dibagi sebanding dengan jumlah karakter tiap potongan.
    /// </summary>
    public static List<SubtitleCue> SplitLongCues(IEnumerable<SubtitleCue> cues, int fontSize)
    {
        var maxChars = CaptionLayout.CharactersPerLine(fontSize, 0) * 2;
        var result = new List<SubtitleCue>();

        foreach (var cue in cues)
        {
            var chunks = ChunkWords(cue.Text, maxChars);
            if (chunks.Count <= 1)
            {
                result.Add(cue);
                continue;
            }

            var totalChars = chunks.Sum(chunk => chunk.Length);
            var span = Math.Max(0.1, cue.End - cue.Start);
            var cursor = cue.Start;
            foreach (var chunk in chunks)
            {
                var length = span * chunk.Length / totalChars;
                result.Add(new SubtitleCue { Start = cursor, End = cursor + length, Text = chunk });
                cursor += length;
            }
        }
        return result;
    }

    private static List<string> ChunkWords(string text, int maxChars)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > maxChars)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(word);
        }
        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }

    public static void WriteAss(string file, IEnumerable<SubtitleCue> cues, CaptionStyle style)
    {
        using var writer = new StreamWriter(file, false, Encoding.UTF8);
        writer.WriteLine("[Script Info]");
        writer.WriteLine("ScriptType: v4.00+");
        writer.WriteLine("PlayResX: 1080");
        writer.WriteLine("PlayResY: 1920");
        writer.WriteLine("[V4+ Styles]");
        writer.WriteLine("Format: Name,Fontname,Fontsize,PrimaryColour,SecondaryColour,OutlineColour,BackColour,Bold,Italic,Underline,StrikeOut,ScaleX,ScaleY,Spacing,Angle,BorderStyle,Outline,Shadow,Alignment,MarginL,MarginR,MarginV,Encoding");
        var outlineColour = string.IsNullOrWhiteSpace(style.OutlineColor) ? "&H00000000" : AssColor(style.OutlineColor);
        var backColour = string.IsNullOrWhiteSpace(style.ShadowColor) ? "&H80000000" : AssColor(style.ShadowColor);
        var shadowDepth = style.ShadowDepth > 0 ? style.ShadowDepth : 3;
        var fontName = style.FontName.Replace(",", " ").Trim();
        var spacing = style.LetterSpacing.ToString("0.##", CultureInfo.InvariantCulture);
        writer.WriteLine($"Style: Default,{fontName},{style.FontSize},{AssColor(style.TextColor)},&H00000000,{outlineColour},{backColour},{(style.FontBold ? -1 : 0)},{(style.FontItalic ? -1 : 0)},0,0,100,100,{spacing},0,1,{style.Outline},{(style.ShadowEnabled ? shadowDepth : 0)},5,80,140,0,1");
        writer.WriteLine($"Style: HighlightBox,{fontName},{style.FontSize},&HFFFFFFFF,&H00000000,{AssColor(style.HighlightColor)},&H00000000,{(style.FontBold ? -1 : 0)},{(style.FontItalic ? -1 : 0)},0,0,100,100,{spacing},0,3,10,0,5,80,140,0,1");
        writer.WriteLine("[Events]");
        writer.WriteLine("Format: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text");
        var maxCharsPerLine = CaptionLayout.CharactersPerLine(style.FontSize, style.LetterSpacing);
        var maxLines = Math.Clamp(style.MaxLines, 1, 4);
        var positionY = Math.Clamp(style.PositionY, 220, 1560);
        var cueWords = cues.OrderBy(cue => cue.Start)
            .Select(cue => cue.Words.Count > 0
                ? cue.Words.OrderBy(word => word.Start).ThenBy(word => word.End).ToList()
                : EstimateWordTimings(cue))
            .Where(words => words.Count > 0)
            .ToList();
        var convertedWords = CaptionTextCase.Apply(cueWords.SelectMany(words => words).ToList(), style.TextCase);
        var blocks = new List<CaptionBlock>();
        var wordOffset = 0;
        foreach (var rawWords in cueWords)
        {
            var words = convertedWords.Skip(wordOffset).Take(rawWords.Count).ToList();
            wordOffset += rawWords.Count;
            var groups = CaptionLayout.Group(words, word => word.Text, maxCharsPerLine, maxLines);
            foreach (var lines in groups)
            {
                var groupWords = lines.SelectMany(line => line).ToList();
                blocks.Add(new CaptionBlock(lines, groupWords));
            }
        }

        // Source subtitle cues can overlap. Schedule every word globally so the old cue
        // finishes as the next cue starts instead of drawing both phrases on top of each other.
        var scheduledWords = blocks.SelectMany(block => block.Words)
            .OrderBy(word => word.Start)
            .ThenBy(word => word.End)
            .ToList();
        var wordStarts = new Dictionary<SubtitleWord, double>();
        var previousStart = double.NegativeInfinity;
        foreach (var word in scheduledWords)
        {
            var start = Math.Max(0, word.Start);
            if (start < previousStart + 0.02) start = previousStart + 0.02;
            wordStarts[word] = start;
            previousStart = start;
        }
        var nextWordStarts = new Dictionary<SubtitleWord, double?>();
        for (var i = 0; i < scheduledWords.Count; i++)
            nextWordStarts[scheduledWords[i]] = i + 1 < scheduledWords.Count
                ? wordStarts[scheduledWords[i + 1]]
                : null;

        if (style.WordByWord)
        {
            foreach (var word in scheduledWords)
            {
                var start = wordStarts[word];
                var end = VisibleEnd(word, nextWordStarts[word], start);
                if (style.HighlightEnabled && style.HighlightMode.Equals("box", StringComparison.OrdinalIgnoreCase))
                    WriteHighlightBox(writer, [word], word, positionY, start, end, style, isPhraseContinuation: false);
                var text = FormatLine([word], style.HighlightEnabled ? word : null, style);
                var anim = AnimationTags(style, positionY);
                if (style.NeonGlow) writer.WriteLine($"Dialogue: 0,{AssTime(start)},{AssTime(end)},Default,,0,0,0,,{{{anim}{NeonTags(style)}}}{text}");
                writer.WriteLine($"Dialogue: 1,{AssTime(start)},{AssTime(end)},Default,,0,0,0,,{{{anim}}}{text}");
            }
            return;
        }

        foreach (var block in blocks)
        {
            var lines = block.Lines;
            var groupWords = block.Words;
            var groupEnd = VisibleEnd(groupWords[^1], nextWordStarts[groupWords[^1]], wordStarts[groupWords[^1]]);
            if (!style.HighlightEnabled)
            {
                for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
                {
                    var line = lines[lineIndex];
                    var text = FormatLine(line, null, style);
                    var rowY = CaptionLayout.LinePositionY(positionY, lineIndex, lines.Count, style.FontSize, style.LineSpacing);
                    var anim = AnimationTags(style, rowY);
                    if (style.NeonGlow) writer.WriteLine($"Dialogue: 0,{AssTime(wordStarts[groupWords[0]])},{AssTime(groupEnd)},Default,,0,0,0,,{{{anim}{NeonTags(style)}}}{text}");
                    writer.WriteLine($"Dialogue: 1,{AssTime(wordStarts[groupWords[0]])},{AssTime(groupEnd)},Default,,0,0,0,,{{{anim}}}{text}");
                }
                continue;
            }

            for (var wordIndex = 0; wordIndex < groupWords.Count; wordIndex++)
            {
                var word = groupWords[wordIndex];
                var start = wordStarts[word];
                var end = VisibleEnd(word, nextWordStarts[word], start);
                for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
                {
                    var line = lines[lineIndex];
                    var rowY = CaptionLayout.LinePositionY(positionY, lineIndex, lines.Count, style.FontSize, style.LineSpacing);
                    if (style.HighlightMode.Equals("box", StringComparison.OrdinalIgnoreCase)
                        && line.Any(lineWord => ReferenceEquals(lineWord, word)))
                        WriteHighlightBox(writer, line, word, rowY, start, end, style, isPhraseContinuation: wordIndex > 0);
                    var text = FormatLine(line, word, style);
                    var anim = AnimationTags(style, rowY, isPhraseContinuation: wordIndex > 0);
                    if (style.NeonGlow) writer.WriteLine($"Dialogue: 0,{AssTime(start)},{AssTime(end)},Default,,0,0,0,,{{{anim}{NeonTags(style)}}}{text}");
                    writer.WriteLine($"Dialogue: 1,{AssTime(start)},{AssTime(end)},Default,,0,0,0,,{{{anim}}}{text}");
                }
            }
        }
    }

    private static string AnimationTags(CaptionStyle style, int centerY, bool isPhraseContinuation = false)
    {
        var preset = (style.AnimationPreset ?? "pop").Trim().ToLowerInvariant();
        var glow = style.SoftBlur >= 0
            ? (style.SoftBlur > 0 ? @"\blur" + style.SoftBlur.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty)
            : (style.GlowEnabled || style.ShadowEnabled) ? @"\blur3" : string.Empty;
        if (isPhraseContinuation && preset is "pop" or "slam" or "fade-slide" or "slide" or "whip")
            return $@"\pos(510,{centerY}){glow}";

        return preset switch
        {
            "static" => $@"\pos(510,{centerY}){glow}",
            "classic" or "fade-slide" => $@"\move(510,{centerY + 24},510,{centerY},0,150)\fad(110,40){glow}",
            "pop" => $@"\pos(510,{centerY})\fscx76\fscy76\t(0,85,\fscx112\fscy112)\t(85,155,\fscx100\fscy100){glow}",
            "slam" => $@"\pos(510,{centerY})\fscx145\fscy145\t(0,110,\fscx100\fscy100)\fad(60,30){glow}",
            "whip" => $@"\move(390,{centerY},510,{centerY},0,110)\fad(70,30){glow}",
            "box-slide" or "karaoke-box" => $@"\pos(510,{centerY})\fscx95\fscy95\t(0,65,\fscx103\fscy103)\t(65,120,\fscx100\fscy100){glow}",
            _ => $@"\pos(510,{centerY})\fscx92\fscy92\t(0,70,\fscx104\fscy104)\t(70,130,\fscx100\fscy100){glow}" // karaoke-color
        };
    }

    /// <summary>Lapisan glow di bawah teks: outline berwarna yang diburamkan (dipakai preset Neon).</summary>
    private static string NeonTags(CaptionStyle style)
    {
        var color = string.IsNullOrWhiteSpace(style.OutlineColor) ? style.HighlightColor : style.OutlineColor;
        return $@"\bord{Math.Max(10, style.Outline * 2)}\3c{AssColor(color)}&\1a&HFF&\blur12";
    }

    private sealed record CaptionBlock(List<List<SubtitleWord>> Lines, List<SubtitleWord> Words);

    private static void WriteHighlightBox(StreamWriter writer, IReadOnlyList<SubtitleWord> line,
        SubtitleWord activeWord, int centerY, double start, double end, CaptionStyle style, bool isPhraseContinuation)
    {
        var boxLine = new StringBuilder();
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0) boxLine.Append(@"{\alpha&HFF&} ");
            var escaped = AssEscape(line[i].Text);
            if (ReferenceEquals(line[i], activeWord))
                boxLine.Append(@"{\alpha&H00&\1a&HFF&\3a&H00&}").Append(escaped);
            else
                boxLine.Append(@"{\alpha&HFF&}").Append(escaped);
        }
        var anim = AnimationTags(style, centerY, isPhraseContinuation);
        writer.WriteLine($"Dialogue: 0,{AssTime(start)},{AssTime(end)},HighlightBox,,0,0,0,,{{{anim}}}{boxLine}");
    }

    private static string FormatLine(IReadOnlyList<SubtitleWord> line, SubtitleWord? highlightedWord, CaptionStyle style)
    {
        var result = new StringBuilder();
        for (var i = 0; i < line.Count; i++)
        {
            if (i > 0) result.Append(' ');
            var word = line[i].Text;

            var escaped = AssEscape(word);
            if (ReferenceEquals(line[i], highlightedWord))
            {
                if (style.HighlightMode.Equals("box", StringComparison.OrdinalIgnoreCase))
                {
                    result.Append(escaped);
                }
                else
                {
                    result.Append($"{{\\c{AssColor(style.HighlightColor)}&}}{escaped}{{\\c}}");
                }
            }
            else
                result.Append(escaped);
        }
        return result.ToString();
    }

    private static List<SubtitleWord> EstimateWordTimings(SubtitleCue cue)
    {
        var tokens = Regex.Matches(cue.Text, @"\S+").Select(match => match.Value).ToList();
        var duration = cue.End - cue.Start;
        if (tokens.Count == 0 || duration <= 0) return [];

        var totalWeight = tokens.Sum(token => Math.Max(1, token.Length));
        var elapsedWeight = 0;
        var words = new List<SubtitleWord>(tokens.Count);
        foreach (var token in tokens)
        {
            var start = cue.Start + duration * elapsedWeight / totalWeight;
            elapsedWeight += Math.Max(1, token.Length);
            var end = cue.Start + duration * elapsedWeight / totalWeight;
            words.Add(new SubtitleWord { Start = start, End = Math.Max(start + 0.03, end), Text = token });
        }
        return words;
    }

    private static double VisibleEnd(SubtitleWord word, double? nextStart, double start)
    {
        var end = word.End + 0.18;
        if (nextStart is { } next && next > start) end = Math.Min(end, next);
        return Math.Max(start + 0.01, end);
    }

    private static string AssTime(double seconds) =>
        TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture);

    private static string AssColor(string color)
    {
        var rgb = color switch
        {
            "Yellow" => (R: 255, G: 211, B: 41),
            "Pink" => (R: 255, G: 79, B: 163),
            "Red" => (R: 255, G: 90, B: 75),
            _ => ParseHex(color) ?? (R: 255, G: 255, B: 255)
        };
        return $"&H00{rgb.B:X2}{rgb.G:X2}{rgb.R:X2}";
    }

    private static (int R, int G, int B)? ParseHex(string value)
    {
        if (value.Length != 7 || value[0] != '#'
            || !int.TryParse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red)
            || !int.TryParse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green)
            || !int.TryParse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue))
            return null;
        return (red, green, blue);
    }

    private static string AssEscape(string text) =>
        text.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}").Replace("\r", " ").Replace("\n", "\\N");

}
