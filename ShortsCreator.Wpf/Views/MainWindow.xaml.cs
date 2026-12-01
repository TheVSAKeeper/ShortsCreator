using System.Windows;

namespace ShortsCreator.Wpf.Views;

public partial class MainWindow : Window
{
    public MainWindow(StudioShell shell)
    {
        InitializeComponent();
        DataContext = shell;
        Closing += (_, args) =>
        {
            if (!shell.Editor.IsGallery && !shell.Editor.ConfirmClose())
                args.Cancel = true;
        };
        Closed += (_, _) => shell.Editor.StopMedia();
    }
}
