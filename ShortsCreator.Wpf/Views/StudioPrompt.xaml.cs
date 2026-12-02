using CommunityToolkit.Mvvm.Input;
using KeepShell.Bootstrap;
using KeepShell.Services.Modal;
using System.Windows.Controls;

namespace ShortsCreator.Wpf.Views;

public sealed partial class StudioPrompt(string title, string message, string actionLabel, string dismissLabel) : IDialogViewModel
{
    public string Title { get; } = title;
    public string Message { get; } = message;
    public string ActionLabel { get; } = actionLabel;
    public string DismissLabel { get; } = dismissLabel;

    public event EventHandler<bool>? RequestClose;

    [RelayCommand]
    private void Close(string? result) => RequestClose?.Invoke(this, result == "True");
}

public partial class StudioPromptView : UserControl, IView<StudioPrompt>
{
    public StudioPromptView() => InitializeComponent();
}
