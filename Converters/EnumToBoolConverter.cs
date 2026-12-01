using System.Globalization;
using System.Windows.Data;

namespace FontMaker.Converters;

/// <summary>
/// Binds a RadioButton group to an enum property. ConverterParameter is the enum value itself (use x:Static),
/// so the target enum type is never needed.
/// </summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Equals(value, parameter);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true && parameter is not null ? parameter : Binding.DoNothing;
}
