using OpenCull.Core;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace OpenCull.App;

public sealed class PairWarningConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is string status && !Core.InventoryEntry.IsNormal(status) ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class FileSizeText : TextBlock
{
    public static readonly DependencyProperty PathProperty = DependencyProperty.Register(nameof(Path), typeof(string), typeof(FileSizeText), new PropertyMetadata(null, Changed));
    public string? Path { get => (string?)GetValue(PathProperty); set => SetValue(PathProperty, value); }
    public string? FormatLabel { get; set; }
    public bool PresenceOnly { get; set; }
    public FileSizeText() { Text = UiText.Get("Aucun fichier associé"); }
    private int _generation;
    private static async void Changed(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        var text = (FileSizeText)owner;
        var generation = ++text._generation;
        var path = (string?)e.NewValue;
        var presence = text.PresenceOnly;
        text.Text = path is null ? UiText.Get("Aucun fichier associé") : "…";
        if (path is null) { return; }
        var result = await Task.Run(() =>
        {
            try
            {
                var info = new FileInfo(path);
                var bytes = info.Length;
                if (presence) { return UiText.Get("RAW présent"); }
                var megabytes = bytes / 1048576.0;
                return megabytes is > 0 and < 0.01 ? "< 0,01 Mo" : UiText.Format($"{megabytes:0.##} Mo");
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return presence ? UiText.Get("RAW absent") : UiText.Get("Indisponible"); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return UiText.Get("Indisponible"); }
        });
        if (generation == text._generation)
        {
            text.Text = text.FormatLabel is { } label ? $"{label} ({result})" : result;
        }
    }
}
