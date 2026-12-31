using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using OpenCull.Core;

namespace OpenCull.App;

public sealed class PhotoCategoryIndexConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is PhotoCategory category ? (int)category : -1;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class PhotoFilenameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string path ? Path.GetFileName(path) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class PhotoStarsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is int rating ? new string('★', Math.Clamp(rating, 0, 5)) + new string('☆', 5 - Math.Clamp(rating, 0, 5)) : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class PhotoCategoryBrushConverter : IValueConverter
{
    private static readonly Brush[] Colors = new[] { "#818791", "#EAA09A", "#8DB7D7", "#D9C28B", "#C3D6AA" }
        .Select(value => { var brush = (Brush)new BrushConverter().ConvertFromString(value)!; brush.Freeze(); return brush; }).ToArray();

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is PhotoCategory category ? Colors[Math.Clamp((int)category, 0, 4)] : Colors[0];

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
