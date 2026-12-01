using System.Text;
using System.Text.Json;

namespace ShortsCreator.Core;

public static class ShortsProfileStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.Strict,
        WriteIndented = true
    };

    public static ShortsProfile Parse(string json)
    {
        var profile = JsonSerializer.Deserialize<ShortsProfile>(json, Options)
            ?? throw new InvalidDataException("Missing shorts profile.");
        profile.Validate();
        return profile;
    }

    public static ShortsProfile Load(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static void Save(string path, ShortsProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        profile.Validate();
        WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(profile, Options));
    }

    internal static void WriteAtomically(string path, byte[] contents)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
