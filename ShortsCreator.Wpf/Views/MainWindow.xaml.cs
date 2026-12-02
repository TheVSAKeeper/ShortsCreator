using System.Windows;

using KeepShell.Services;

namespace ShortsCreator.Wpf.Views;

public partial class MainWindow : Window
{
    private const double CompactWidth = 980;
    private bool _collapsedForWidth;

    public MainWindow(StudioShell shell, IDialogService dialogs)
    {
        InitializeComponent();
        DataContext = shell;
        Closing += (_, args) =>
        {
            if (shell.Editor.IsGallery)
                return;
            if (shell.Tools.Busy || shell.Neural.Busy)
            {
                args.Cancel = true;
                dialogs.Info("Операция ещё идёт", "Дождитесь завершения операции или отмените её в нижней панели.");
                return;
            }
            if (!shell.Editor.ConfirmClose())
                args.Cancel = true;
        };
        shell.Updates.RestartRequested += OnRestartRequested;
        Closed += (_, _) =>
        {
            shell.Updates.RestartRequested -= OnRestartRequested;
            shell.Editor.StopMedia();
        };
        SizeChanged += (_, args) =>
        {
            if (args.NewSize.Width < CompactWidth &&
                (args.PreviousSize.Width == 0 || args.PreviousSize.Width >= CompactWidth))
            {
                _collapsedForWidth = !shell.IsNavCollapsed;
                shell.IsNavCollapsed = true;
            }
            else if (args.NewSize.Width >= CompactWidth && _collapsedForWidth)
            {
                shell.IsNavCollapsed = false;
                _collapsedForWidth = false;
            }
        };
    }

    private void OnRestartRequested(object? sender, EventArgs args) => Close();
}
