using KeepShell.Bootstrap;
using System.Windows;
using System.Windows.Controls;

namespace ShortsCreator.Wpf.Views;

public partial class StudioNeuralView : UserControl, IView<NeuralSession>
{
    public StudioNeuralView() => InitializeComponent();

    private void OnRun(object sender, RoutedEventArgs args)
    {
        if (DataContext is not NeuralSession session)
            return;
        session.RunCommand.Execute(session.Provider?.UsesApi == true ? ApiKey.Password : null);
        ApiKey.Clear();
    }
}
