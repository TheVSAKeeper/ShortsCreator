using System.Windows.Controls;
using System.Windows.Media;

namespace ShortsCreator.Wpf.Views;

public sealed class ColorField : ComboBox
{
    public ColorField()
    {
        SetCurrentValue(IsEditableProperty, true);
        TextSearch.SetTextPath(this, nameof(ColorChoice.Hex));
        ItemsSource = Palette;
    }

    private static readonly ColorChoice[] Palette =
    [
        new("Белый", "#FFFFFF", Brushes.White),
        new("Чёрный", "#000000", Brushes.Black),
        new("Прозрачный", "#00000000", Brushes.Transparent),
        new("Жёлтый", "#FFD700", Brushes.Gold),
        new("Красный", "#CD5C5C", Brushes.IndianRed),
        new("Зелёный", "#3CB371", Brushes.MediumSeaGreen),
        new("Синий", "#1E90FF", Brushes.DodgerBlue),
    ];

    public sealed record ColorChoice(string Name, string Hex, Brush Swatch);
}
