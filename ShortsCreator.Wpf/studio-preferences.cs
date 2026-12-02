using CommunityToolkit.Mvvm.ComponentModel;
using KeepShell.Bootstrap;
using System.Runtime.CompilerServices;

namespace ShortsCreator.Wpf;

public sealed class StudioPreferences(ISettingsStore settings) : ObservableObject
{
    public const string EditorPage = "editor";

    public string StartupPage
    {
        get => Read("wpf.startup.page", EditorPage) switch
        {
            "neural" => "neural",
            "tools" => "tools",
            "diagnostics" => "diagnostics",
            "logs" => "logs",
            _ => EditorPage,
        };
        set => Write("wpf.startup.page", value);
    }

    public string DefaultScene
    {
        get => Read("wpf.editor.default_scene");
        set => Write("wpf.editor.default_scene", value);
    }

    public string ExportDirectory
    {
        get => Read("wpf.editor.export_directory");
        set => Write("wpf.editor.export_directory", value);
    }

    public string NeuralProvider
    {
        get => Read("wpf.neural.provider");
        set => Write("wpf.neural.provider", value);
    }

    public string NeuralModel
    {
        get => Read("wpf.neural.model");
        set => Write("wpf.neural.model", value);
    }

    public string NeuralOutputDirectory
    {
        get => Read("wpf.neural.output_directory");
        set => Write("wpf.neural.output_directory", value);
    }

    public bool ShowToasts
    {
        get => settings.GetBool("wpf.shell.show_toasts", true);
        set => Write("wpf.shell.show_toasts", value ? "true" : "false");
    }

    public bool ShowPageHeading
    {
        get => settings.GetBool("wpf.shell.show_page_heading", true);
        set => Write("wpf.shell.show_page_heading", value ? "true" : "false");
    }

    private string Read(string key, string fallback = "") => settings.GetStringValue(key) ?? fallback;

    private void Write(string key, string? value, [CallerMemberName] string? property = null)
    {
        value ??= "";
        if (settings.GetStringValue(key) == value)
            return;
        settings.SetValue(key, value);
        OnPropertyChanged(property);
    }
}
