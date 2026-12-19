using Avalonia.Data.Converters;

namespace v2rayN.Desktop.Converters;

// SaeidN: full opacity when true, dimmed when false (pin toggle state).
public class BoolOpacityConverter : IValueConverter
{
    public static readonly BoolOpacityConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is true ? 1.0 : 0.35;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => null;
}
