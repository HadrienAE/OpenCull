using System.Windows;
using OpenCull.Core;

namespace OpenCull.App;

public partial class ValidationWindow
{
    internal Func<string, DiskCapacity> ReadCapacity { get; set; } = DiskCapacity.Read;
    private bool _spaceBlocked;

    private async void RefreshSpace_Click(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        await RefreshSpaceAsync(token);
        if (_batch != null) { ShowBatch(); }
    });

    private async Task RefreshSpaceAsync(CancellationToken token)
    {
        if (_batch is not { Finalized: false } batch)
        {
            SpacePanel.Visibility = Visibility.Collapsed;
            _spaceBlocked = false;
            return;
        }

        _spaceBlocked = true;
        var volumes = await Task.Run(() => ExportSpace.CheckAsync(batch.Files, ReadCapacity, token), token);
        token.ThrowIfCancellationRequested();
        _spaceBlocked = volumes.Any(volume => volume.Blocked);
        SpaceRows.ItemsSource = volumes.Select(volume => new SpaceRow(volume)).ToArray();
        SpacePanel.Visibility = volumes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private sealed class SpaceRow(ExportSpace volume)
    {
        public string Root => volume.Root;
        public bool Blocked => volume.Blocked;
        public bool Low => volume.Low;
        public string Status => volume.Capacity is null ? UiText.Get("Disque inaccessible")
            : Blocked ? UiText.Get("Espace insuffisant")
            : Low ? UiText.Get("Moins de 5 % libres après export") : UiText.Get("Espace suffisant");
        public string AvailableText => Size(volume.Capacity?.Available);
        public string RequiredText => Size(volume.Required);
        public string BalanceLabel => Blocked && volume.Capacity.HasValue
            ? UiText.Get("À libérer") : UiText.Get("Libre après export");
        public string Balance => volume.Capacity is { } disk
            ? Size(Math.Abs(disk.Available - volume.Required)) : "—";
        public Visibility BarVisibility => volume.Capacity.HasValue ? Visibility.Visible : Visibility.Collapsed;
        public string Legend => UiText.Get("Occupé · Export · Libre après export");
        private double Available => volume.Capacity?.Available ?? 0;
        private double Total => volume.Capacity?.Total ?? 1;
        public GridLength Used => Weight(Total - Available);
        public GridLength Export => Weight(Math.Min(Available, volume.Required));
        public GridLength Remaining => Weight(Available - volume.Required);
        private GridLength Weight(double bytes) => new(Math.Max(0, bytes / Total), GridUnitType.Star);

        private static string Size(long? bytes) => bytes switch
        {
            null => "—",
            >= 1073741824 => UiText.Format($"{bytes / 1073741824d:0.##} Go"),
            >= 1048576 => UiText.Format($"{bytes / 1048576d:0.##} Mo"),
            >= 1024 => UiText.Format($"{bytes / 1024d:0.##} Ko"),
            1 => UiText.Get("1 octet"),
            _ => UiText.Format($"{bytes} octets")
        };
    }
}
