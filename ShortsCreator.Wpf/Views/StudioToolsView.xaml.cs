using KeepShell.Bootstrap;
using System.Windows;
using System.Windows.Controls;

namespace ShortsCreator.Wpf.Views;

public partial class StudioToolsView : UserControl, IView<ToolsSession>
{
    public StudioToolsView() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (DataContext is ToolsSession { Selected.ToolStatus.Health: ShortsCreator.Tools.ToolHealth.None } tools)
            tools.RefreshCommand.Execute(null);
    }
}
