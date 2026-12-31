using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenCull.App;

internal sealed partial class CategoryEditor
{
    private CategoryRow? _draggedRow;
    private ListBoxItem? _draggedItem;
    private readonly Border _dropLine = new()
    {
        Height = 3, CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private int _insertion = -1;

    private void BeginDrag(CategoryRow row, MouseButtonEventArgs e)
    {
        if (!CaptureMouse()) { return; }
        _draggedRow = row;
        _dragStart = e.GetPosition(this);
        _draggedItem = (ListBoxItem)_list.Items[_rows.IndexOf(row)];
        e.Handled = true;
    }

    private void DragRow_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggedItem is null) { return; }
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        if (!_scrollTimer.IsEnabled)
        {
            if (Math.Abs(e.GetPosition(this).Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) { return; }
            _draggedItem.Opacity = 0.45;
            Cursor = Cursors.SizeNS;
            _scrollTimer.Tick += ScrollDuringDrag;
            _scrollTimer.Start();
        }
        ShowInsertion(e.GetPosition(_list));
        e.Handled = true;
    }

    private void ScrollDuringDrag(object? sender, EventArgs e)
    {
        if (Mouse.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        var point = Mouse.GetPosition(_categoryScroll);
        if (point.X < 0 || point.X > _categoryScroll.ActualWidth) { return; }
        var delta = point.Y < 22 ? -10 : point.Y > _categoryScroll.ActualHeight - 22 ? 10 : 0;
        if (delta == 0) { return; }
        _categoryScroll.ScrollToVerticalOffset(_categoryScroll.VerticalOffset + delta);
        _categoryScroll.UpdateLayout();
        ShowInsertion(Mouse.GetPosition(_list));
    }

    private void ShowInsertion(Point point)
    {
        if (point.X < 0 || point.X > _list.ActualWidth || point.Y < -22 || point.Y > _list.ActualHeight + 22)
        {
            _insertion = -1;
            _dropLine.Visibility = Visibility.Collapsed;
            return;
        }
        var y = 0d;
        _insertion = 0;
        foreach (ListBoxItem item in _list.Items)
        {
            y = item.TranslatePoint(new Point(), _list).Y;
            if (point.Y < y + item.ActualHeight / 2) { break; }
            _insertion++;
            y += item.ActualHeight;
        }
        _dropLine.Margin = new Thickness(4, Math.Clamp(y - 1.5, 0, Math.Max(0, _list.ActualHeight - 3)), 4, 0);
        _dropLine.Visibility = Visibility.Visible;
    }

    private void FinishDrag(object sender, MouseButtonEventArgs e)
    {
        if (_draggedRow is null) { return; }
        if (_scrollTimer.IsEnabled) { ShowInsertion(e.GetPosition(_list)); }
        var from = _rows.IndexOf(_draggedRow);
        var target = _insertion > from ? _insertion - 1 : _insertion;
        EndDrag();
        if (from >= 0 && target >= 0 && target != from) { MoveRow(from, target); }
        e.Handled = true;
    }

    private void EndDrag()
    {
        if (_draggedRow is null) { return; }
        _scrollTimer.Stop();
        _scrollTimer.Tick -= ScrollDuringDrag;
        _dropLine.Visibility = Visibility.Collapsed;
        _insertion = -1;
        if (_draggedItem is not null) { _draggedItem.Opacity = 1; }
        _draggedRow = null;
        _draggedItem = null;
        ClearValue(CursorProperty);
        if (IsMouseCaptured) { ReleaseMouseCapture(); }
    }
}
