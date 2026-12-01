using System.Globalization;
using System.Text;

namespace ShortsCreator.Core;

public static class AssSubtitleBuilder
{
    public static string? Build(ShortsProfile profile, HighlightClip clip, IReadOnlyList<TranscriptSegment> transcript)
    {
        profile.Validate();
        if (!double.IsFinite(clip.Start) || clip.Start < 0 || !double.IsFinite(clip.End) || clip.End <= clip.Start)
            throw new ArgumentOutOfRangeException(nameof(clip));

        var events = new StringBuilder();
        if (profile.Caption.Visible && !string.IsNullOrWhiteSpace(clip.Title))
        {
            var caption = profile.Caption;
            var margin = Math.Min(40, profile.OutputWidth / 10);
            var (alignment, x) = caption.X is int left ? (7, left) : caption.Alignment switch
            {
                "left" => (7, margin),
                "right" => (9, profile.OutputWidth - margin),
                _ => (8, profile.OutputWidth / 2)
            };
            int y = caption.Y ?? Math.Min(350, profile.OutputHeight / 5);
            var text = FormattableString.Invariant($"{{\\an{alignment}\\pos({x},{y})}}") + Escape(clip.Title);
            if (ProfileColor.Parse(caption.BackgroundColor).A != 0)
                AddEvent(events, 0, 0, clip.Duration, "CaptionBackground", text);
            AddEvent(events, 1, 0, clip.Duration, "Caption", text);
        }

        if (profile.Subtitles.Enabled)
        {
            foreach (var segment in transcript.OrderBy(segment => segment.Start))
            {
                if (segment.End <= clip.Start || segment.Start >= clip.End)
                    continue;
                var words = segment.Words;
                if (words is not { Count: > 0 })
                {
                    if (!string.IsNullOrWhiteSpace(segment.Text))
                        AddEvent(events, 2, Math.Max(0, segment.Start - clip.Start),
                            Math.Min(clip.Duration, segment.End - clip.Start), "Subtitle",
                            SubtitleText(segment.Text, profile.Subtitles.EmojiEnabled));
                    continue;
                }

                foreach (var chunk in words.Where(word => word.End > clip.Start && word.Start < clip.End)
                             .OrderBy(word => word.Start).Chunk(4))
                {
                    var start = Math.Max(clip.Start, chunk[0].Start);
                    var end = Math.Min(clip.End, chunk.Max(word => word.End));
                    var text = new StringBuilder();
                    var cursor = start;
                    foreach (var word in chunk)
                    {
                        var wordStart = Math.Max(start, word.Start);
                        var wordEnd = Math.Min(end, word.End);
                        if (wordStart > cursor)
                            text.Append(CultureInfo.InvariantCulture, $"{{\\k{Centiseconds(wordStart - cursor)}}}");
                        text.Append(CultureInfo.InvariantCulture,
                            $"{{\\kf{Centiseconds(Math.Max(0, wordEnd - wordStart))}}}{Escape(word.Text)} ");
                        cursor = Math.Max(cursor, wordEnd);
                    }
                    text.Append(Emoji(string.Join(' ', chunk.Select(word => word.Text)), profile.Subtitles.EmojiEnabled));
                    AddEvent(events, 2, start - clip.Start, end - clip.Start, "Subtitle", text.ToString().TrimEnd());
                }
            }
        }

        if (events.Length == 0)
            return null;

        var style = profile.Caption;
        var outline = style.OutlineColor is null ? "&HFF000000" : ProfileColor.Parse(style.OutlineColor).Ass;
        var ink = ProfileColor.Parse(style.TextColor).Ass;
        var paper = ProfileColor.Parse(style.BackgroundColor).Ass;
        var marginV = Math.Min(profile.Subtitles.MarginV, profile.OutputHeight - 1);
        return FormattableString.Invariant($"""
            [Script Info]
            ScriptType: v4.00+
            PlayResX: {profile.OutputWidth}
            PlayResY: {profile.OutputHeight}
            WrapStyle: 0
            ScaledBorderAndShadow: yes

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Caption,{style.FontName},{style.PixelSize},{ink},{ink},{outline},&HFF000000,-1,0,0,0,100,100,0,0,1,3,0,8,20,20,0,1
            Style: CaptionBackground,{style.FontName},{style.PixelSize},&HFF000000,&HFF000000,{paper},{paper},-1,0,0,0,100,100,0,0,3,6,0,8,20,20,0,1
            Style: Subtitle,Segoe UI,{profile.Subtitles.FontSize},&H0000D7FF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,4,0,2,20,20,{marginV},1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            {events}
            """);
    }

    private static void AddEvent(StringBuilder events, int layer, double start, double end, string style, string text)
    {
        if (double.IsFinite(start) && double.IsFinite(end) && Centiseconds(end) > Centiseconds(start))
            events.Append(CultureInfo.InvariantCulture,
                $"Dialogue: {layer},{Timestamp(start)},{Timestamp(end)},{style},,0,0,0,,{text}\n");
    }

    private static long Centiseconds(double seconds) => (long)Math.Round(seconds * 100);

    private static string Timestamp(double seconds)
    {
        long ticks = Centiseconds(seconds);
        return FormattableString.Invariant($"{ticks / 360000}:{ticks / 6000 % 60:00}:{ticks / 100 % 60:00}.{ticks % 100:00}");
    }

    private static string SubtitleText(string text, bool emojiEnabled) => Escape(text) + Emoji(text, emojiEnabled);

    private static string Emoji(string text, bool enabled)
    {
        if (!enabled)
            return "";
        if (text.Contains("взрыв", StringComparison.OrdinalIgnoreCase))
            return " 💥";
        if (text.Contains("смешно", StringComparison.OrdinalIgnoreCase))
            return " 😂";
        return "";
    }

    private static string Escape(string text) => text.Replace("\\", "＼", StringComparison.Ordinal)
        .Replace("{", "｛", StringComparison.Ordinal).Replace("}", "｝", StringComparison.Ordinal)
        .Replace("\r\n", "\\N", StringComparison.Ordinal).Replace('\r', '\n')
        .Replace("\n", "\\N", StringComparison.Ordinal).Replace("\0", "", StringComparison.Ordinal);
}
