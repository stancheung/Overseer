using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Overseer.Views;

public sealed class BoolToBrushConverter : IValueConverter
{
    public static readonly BoolToBrushConverter ErrorOrSecondary = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true
            ? new SolidColorBrush(Color.Parse("#C42B1C"))
            : new SolidColorBrush(Color.Parse("#5D5D5D"));

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class CountToVisibleConverter : IValueConverter
{
    public static readonly CountToVisibleConverter Zero = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int n && n == 0;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
