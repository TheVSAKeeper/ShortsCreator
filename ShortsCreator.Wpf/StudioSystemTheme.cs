using KeepShell.Bootstrap;
using KeepShell.Services.Platform;
using MahApps.Metro.IconPacks;
using Microsoft.Win32;
using System.IO;
using System.Security;

namespace ShortsCreator.Wpf;

internal sealed class StudioSystemTheme : IDisposable
{
    public const string Key = "system";
    private readonly IUiDispatcher _dispatcher;

    public StudioSystemTheme(IUiDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
    }

    internal static void Register()
    {
        bool dark;
        try
        {
            dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            dark = false;
        }
        if (ThemeManager.Find(Key)?.IsDark == dark)
            return;

        var source = dark ? ThemeManager.DefaultDark : ThemeManager.DefaultLight;
        ThemeManager.Register(source with
        {
            Key = Key,
            DisplayName = "Как в Windows",
            Icon = PackIconLucideKind.Monitor,
            PreviewPalette = ThemeManager.DefaultLight.Palette,
            AlternatePreviewPalette = ThemeManager.DefaultDark.Palette,
        });
        if (ThemeManager.Current?.Key == Key)
            ThemeManager.Apply(Key);
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
            _dispatcher.Invoke(Register);
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
}
