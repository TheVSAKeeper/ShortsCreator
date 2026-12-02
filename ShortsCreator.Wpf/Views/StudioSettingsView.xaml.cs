using KeepShell.Bootstrap;
using KeepShell.ViewModels;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShortsCreator.Wpf.Views;

public partial class StudioSettingsView : UserControl, IView<StudioSettings>
{
    private StudioSettings? _model;

    public StudioSettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (_model is not null || DataContext is not StudioSettings model)
            return;
        _model = model;
        model.RefreshScenes();
        model.Sections.PropertyChanged += OnSelectionChanged;
        model.Sections.ChildActivated += OnChildActivated;
        QueueScroll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (_model is not { } model)
            return;
        model.Sections.PropertyChanged -= OnSelectionChanged;
        model.Sections.ChildActivated -= OnChildActivated;
        _model = null;
    }

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SettingsSectionList.Selected) or nameof(SettingsSectionList.SelectedChild))
            QueueScroll();
    }

    private void OnChildActivated(object? sender, SettingsSubsection child) => QueueScroll();

    private void QueueScroll() => _ = Dispatcher.InvokeAsync(ScrollToSelection, DispatcherPriority.ContextIdle);

    internal void ScrollToSelection()
    {
        if (_model is null)
            return;
        if (_model.Sections.SelectedChild is not { } subsection ||
            FindVisible(CardHost, element => Equals(element.Tag, subsection.Key)) is not { } block)
        {
            Cards.ScrollToTop();
            return;
        }
        Cards.ScrollToVerticalOffset(block.TranslatePoint(new Point(), CardHost).Y);
        FindVisible(SettingsNavigation, element => element is ContentPresenter && element.DataContext == subsection)?.BringIntoView();
    }

    private static FrameworkElement? FindVisible(DependencyObject root, Predicate<FrameworkElement> matches)
    {
        if (root is FrameworkElement element)
        {
            if (!element.IsVisible)
                return null;
            if (matches(element))
                return element;
        }
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (FindVisible(VisualTreeHelper.GetChild(root, i), matches) is { } anchor)
                return anchor;
        }
        return null;
    }
}
