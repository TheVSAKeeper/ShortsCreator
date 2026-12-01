using System.IO;
using System.Text.Json;

namespace ShortsCreator.Wpf.Scenes;

internal sealed class SceneLibrary(string directory)
{
    public IReadOnlyList<ShortsProfile> Read(out int unreadable)
    {
        unreadable = 0;
        var profiles = new List<ShortsProfile>();
        if (Directory.Exists(directory))
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.shorts-profile.json"))
            {
                try { profiles.Add(ProfileFiles.Read(file)); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
                {
                    unreadable++;
                }
            }
        }
        return profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public bool Contains(string name) => File.Exists(ProfileFiles.LibraryPath(directory, name));

    public void Save(ShortsProfile profile, bool overwrite)
    {
        Directory.CreateDirectory(directory);
        ProfileFiles.Save(ProfileFiles.LibraryPath(directory, profile.Name), profile, overwrite);
    }
}
