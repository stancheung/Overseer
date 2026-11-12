using System.Globalization;
using Avalonia.Data.Converters;

namespace SmbFleetBrowser.Views;

/// <summary>Maps a 0–100 percent to a pixel width of the transfer track.</summary>
public sealed class PercentToWidthConverter : IValueConverter
{
    public double TrackWidth { get; set; } = 180;

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var percent = value switch
        {
            double number => number,
            float number => number,
            int number => number,
            _ => 0d
        };

        if (percent < 0)
        {
            percent = 0;
        }
        else if (percent > 100)
        {
            percent = 100;
        }

        return TrackWidth * percent / 100d;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
