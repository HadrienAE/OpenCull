using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenCull.Core;

namespace OpenCull.App;

public partial class LibraryFilters : UserControl
{
    private readonly DispatcherTimer _typing = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly Action<LibraryQuery> _apply;
    private readonly Func<LibraryQuery> _current;
    private bool _changing;
    private DateTime? _from;
    private DateTime? _until;
    private DateTime _month;
    private Button? _editing;
    private static CultureInfo CalendarCulture => UiText.Culture;

    internal LibraryFilters(Func<LibraryQuery> current, Action<LibraryQuery> apply, string[] folders)
    {
        InitializeComponent();
        _apply = apply;
        _current = current;
        MaxHeight = Math.Min(640, SystemParameters.WorkArea.Height * 0.75);
        var query = current();
        Filename.Text = query.Name;
        FormatChoice.SelectedIndex = (int)query.Format;
        Stacked.SelectedIndex = query.Stacked switch { true => 1, false => 2, null => 0 };
        _from = query.From;
        _until = query.Until;
        Start.Text = query.StartTime?.ToString("HH:mm:ss", CalendarCulture) ?? "";
        End.Text = query.EndTime?.ToString("HH:mm:ss", CalendarCulture) ?? "";
        Shape.SelectedIndex = (int)query.Shape;
        Year.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
        Year.ItemsSource = Enumerable.Range(1, 9999);
        UpdateDates();
        UpdateTimeHints();
        Populate(Folders, folders, query.Folders);
        _typing.Tick += (_, _) => Apply();
        Filename.TextChanged += (_, _) =>
        {
            _typing.Stop();
            if (!_changing) { _typing.Start(); }
        };
        Start.TextChanged += TimeChanged;
        End.TextChanged += TimeChanged;
        Start.IsKeyboardFocusedChanged += (_, _) => UpdateTimeHints();
        End.IsKeyboardFocusedChanged += (_, _) => UpdateTimeHints();
        Shape.SelectionChanged += (_, _) => Apply();
        FormatChoice.SelectionChanged += (_, _) => Apply();
        Stacked.SelectionChanged += (_, _) => Apply();
    }

    private void UpdateDates()
    {
        From.Content = "▦   " + (_from?.ToString(UiText.Get("dd MMM yyyy"), CalendarCulture) ?? UiText.Get("Date de début"));
        Until.Content = "▦   " + (_until?.ToString(UiText.Get("dd MMM yyyy"), CalendarCulture) ?? UiText.Get("Date de fin"));
    }

    private void Calendar_Click(object sender, RoutedEventArgs e)
    {
        if (_editing == sender) { CloseCalendar(); return; }
        _editing = (Button)sender;
        var date = (_editing == From ? _from ?? _until : _until ?? _from)
            ?? _suggestedDate ?? DateTime.Today;
        CalendarPanel.Visibility = Visibility.Visible;
        ShowMonth(new DateTime(date.Year, date.Month, 1));
        CalendarPanel.BringIntoView();
    }

    private void CloseCalendar()
    {
        _editing = null;
        CalendarPanel.Visibility = Visibility.Collapsed;
    }

    private void ClearDate(object sender, RoutedEventArgs e) => ChooseDate(null);

    private void ChooseDate(DateTime? date)
    {
        if (_editing == From) { _from = date; } else { _until = date; }
        CloseCalendar();
        UpdateDates();
        Apply();
    }

    private void PreviousMonth(object sender, RoutedEventArgs e)
    {
        if (_month > DateTime.MinValue) { ShowMonth(_month.AddMonths(-1)); }
    }

    private void NextMonth(object sender, RoutedEventArgs e)
    {
        if (_month.Year < 9999 || _month.Month < 12) { ShowMonth(_month.AddMonths(1)); }
    }

    private void YearChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Year.SelectedItem is int year && year != _month.Year)
        { ShowMonth(new DateTime(year, _month.Month, 1)); }
    }

    private void ShowMonth(DateTime month)
    {
        _month = month;
        Year.SelectedIndex = month.Year - 1;
        Month.Text = CalendarCulture.TextInfo.ToTitleCase(month.ToString("MMMM", CalendarCulture));
        Days.Children.Clear();
        foreach (var label in new[] { UiText.Get("Lu"), UiText.Get("Ma"), UiText.Get("Me"), UiText.Get("Je"), UiText.Get("Ve"), UiText.Get("Sa"), UiText.Get("Di") })
        {
            var text = new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center };
            text.SetResourceReference(ForegroundProperty, "Muted");
            Days.Children.Add(text);
        }
        var offset = ((int)month.DayOfWeek + 6) % 7;
        for (var i = 0; i < offset; i++) { Days.Children.Add(new Border()); }
        for (var i = 0; i < DateTime.DaysInMonth(month.Year, month.Month); i++)
        {
            var date = month.AddDays(i);
            var button = new Button
            {
                Content = date.Day, ToolTip = date.ToString("D", CalendarCulture), MinHeight = 24,
                Padding = new Thickness(0), Style = (Style)FindResource("QuietButton")
            };
            if (date == _from || date == _until)
            {
                button.SetResourceReference(BackgroundProperty, "AccentDim");
                button.SetResourceReference(ForegroundProperty, "Accent");
            }
            button.Click += (_, _) => ChooseDate(date);
            Days.Children.Add(button);
        }
    }

    private void UpdateTimeHints()
    {
        StartHint.Visibility = Start.Text.Length == 0 && !Start.IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;
        EndHint.Visibility = End.Text.Length == 0 && !End.IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;
    }

    private static TimeOnly? ReadTime(TextBox box) =>
        TimeOnly.TryParseExact(box.Text, ["H:mm:ss", "H:mm", "HHmmss", "HHmm"], CalendarCulture,
            DateTimeStyles.None, out var time) ? time : null;

    private void TimeChanged(object sender, TextChangedEventArgs e)
    {
        UpdateTimeHints();
        var box = (TextBox)sender;
        var invalid = box.Text.Length > 0 && ReadTime(box) == null;
        if (invalid) { box.SetResourceReference(BorderBrushProperty, "Error"); }
        else { box.ClearValue(BorderBrushProperty); }
        _typing.Stop();
        if (!_changing && !invalid) { _typing.Start(); }
    }

    private DateTime? _suggestedDate;

    internal void ShowMetadata(string[] cameras, string[] lenses, DateTime? suggestedDate = null)
    {
        _suggestedDate = suggestedDate;
        Populate(Cameras, cameras, _current().Cameras);
        Populate(Lenses, lenses, _current().Lenses);
        Loading.Visibility = Visibility.Collapsed;
        Dates.IsEnabled = Shape.IsEnabled = true;
    }

    private void Populate(Expander section, string[] choices, IReadOnlySet<string>? selected)
    {
        if (choices.Length < 2) { return; }
        section.Visibility = Visibility.Visible;
        var title = (string)section.Header;
        var list = new StackPanel();
        section.Content = new ScrollViewer
        {
            Content = list, MaxHeight = 134, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        void Count()
        {
            var count = list.Children.OfType<CheckBox>().Count(box => box.IsChecked == true);
            section.Header = count == 0 ? title : $"{title} · {count}";
        }
        foreach (var choice in choices)
        {
            var box = new CheckBox
            {
                Tag = choice, ToolTip = choice, IsChecked = selected?.Contains(choice) == true,
                Content = new TextBlock { Text = choice, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 205 },
                Margin = new Thickness(2, 3, 0, 3)
            };
            box.Checked += (_, _) => { Count(); Apply(); };
            box.Unchecked += (_, _) => { Count(); Apply(); };
            list.Children.Add(box);
        }
        Count();
    }

    private static HashSet<string>? Selected(Expander section)
    {
        if (section.Content is not ScrollViewer { Content: StackPanel list }) { return null; }
        var values = list.Children.OfType<CheckBox>().Where(box => box.IsChecked == true)
            .Select(box => (string)box.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return values.Count == 0 ? null : values;
    }

    internal void FinishTyping()
    {
        if (_typing.IsEnabled) { Apply(); }
    }

    private void Apply()
    {
        _typing.Stop();
        if (_changing) { return; }
        _apply(_current() with
        {
            Name = Filename.Text, Folders = Selected(Folders), Cameras = Selected(Cameras), Lenses = Selected(Lenses),
            From = _from, Until = _until, Format = (PhotoFiles)FormatChoice.SelectedIndex,
            StartTime = Start.Text.Length == 0 ? null : ReadTime(Start) ?? _current().StartTime,
            EndTime = End.Text.Length == 0 ? null : ReadTime(End) ?? _current().EndTime,
            Shape = (PhotoShape)Shape.SelectedIndex,
            Stacked = Stacked.SelectedIndex switch { 1 => true, 2 => false, _ => null }
        });
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        _changing = true;
        Filename.Clear();
        CloseCalendar();
        _from = _until = null;
        UpdateDates();
        Start.Clear();
        End.Clear();
        Shape.SelectedIndex = 0;
        FormatChoice.SelectedIndex = Stacked.SelectedIndex = 0;
        foreach (var section in new[] { Folders, Cameras, Lenses })
        {
            if (section.Content is not ScrollViewer { Content: StackPanel list }) { continue; }
            foreach (var box in list.Children.OfType<CheckBox>()) { box.IsChecked = false; }
        }
        _changing = false;
        Apply();
    }
}
