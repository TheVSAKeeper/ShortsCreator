namespace ShortsCreator.Tools;

public sealed record ToolDescriptor(string Id, string DisplayName);

public static class WellKnownShortsTools
{
    public static ToolDescriptor FFmpeg { get; } = new("ffmpeg", "FFmpeg / ffprobe");
    public static ToolDescriptor Vlc { get; } = new("vlc", "VLC");
    public static ToolDescriptor Uv { get; } = new("uv", "uv");
    public static ToolDescriptor GigaAm { get; } = new("gigaam-env", "GigaAM / Python");

    public static IReadOnlyList<ToolDescriptor> All { get; } =
        Array.AsReadOnly([FFmpeg, Vlc, Uv, GigaAm]);
}
