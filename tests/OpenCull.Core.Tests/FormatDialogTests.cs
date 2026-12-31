using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenCull.App;

namespace OpenCull.Core.Tests;

[Collection(WpfUiCollection.Name)]
public sealed class FormatDialogTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FormatDialogExplainsEachChoiceAndReturnsTheSelectedMode(bool light) => UiTestHost.RunAsync(() =>
    {
        ThemePalette.Set(light ? AppTheme.Porcelaine : AppTheme.Argent);
        var owner = new Window { Width = 900, Height = 600, Left = -30000, Top = -30000, WindowStartupLocation = WindowStartupLocation.Manual };
        owner.Show();
        try
        {
            var descriptions = new List<string>();
            var inspection = owner.Dispatcher.InvokeAsync(() =>
            {
                var dialog = owner.OwnedWindows.OfType<ThemedWindow>().Single();
                try
                {
                    var choices = UiTestHost.Descendants<ComboBox>(dialog).Single();
                    var panel = Assert.IsType<ImportFormatPanel>(dialog.Content);
                    Assert.True(panel.Confirm.IsVisible);
                    Assert.True(panel.Choices.ActualWidth > 380);
                    if (Environment.GetEnvironmentVariable("OPENCULL_FORMAT_PREVIEW") is { } output)
                    {
                        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)dialog.ActualWidth,
                            (int)dialog.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        bitmap.Render(dialog);
                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                        using var stream = System.IO.File.Create(System.IO.Path.Combine(output, $"format-{light}.png"));
                        encoder.Save(stream);
                    }
                    foreach (var mode in Enum.GetValues<ImportMode>())
                    {
                        choices.SelectedIndex = (int)mode;
                        var text = UiTestHost.Descendants<TextBlock>(dialog).Select(block => block.Text);
                        descriptions.Add(string.Join(" ", text));
                    }
                    dialog.DialogResult = true;
                }
                finally { if (dialog.IsVisible) { dialog.Close(); } }
            }, DispatcherPriority.ApplicationIdle);
            var result = FolderEditor.ChooseMode(owner, @"C:\Photos\Sample", new FormatSummary(77, 3, 0, 0));
            inspection.Task.GetAwaiter().GetResult();
            Assert.Equal(ImportMode.Mixed, result);
            Assert.Contains("3 fichiers sans paire", descriptions[0]);
            Assert.Contains("IMG_0123.NEF", descriptions[0]);
            Assert.Contains("Seules les paires", descriptions[0]);
            Assert.Contains("RAW sont ignorés", descriptions[1]);
            Assert.Contains("JPEG sont ignorés", descriptions[2]);
            Assert.Contains("si leur catégorie le permet", descriptions[3]);
            Assert.Equal("Associations à vérifier", FolderEditor.DetectionMessage(new(0, 0, 0, 1)));
        }
        finally { owner.Close(); }
        return Task.CompletedTask;
    });
}
