using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace SqlLogAnalyzer.Wpf.Converters;

/// <summary>Maps a bool to one of two brushes (TrueBrush / FalseBrush).</summary>
public sealed class BoolToBrushConverter : IValueConverter
{
    public Brush TrueBrush { get; set; } = Brushes.Transparent;
    public Brush FalseBrush { get; set; } = Brushes.Transparent;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? TrueBrush : FalseBrush;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
