using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenCull.Core;
using OpenCull.Persistence;

namespace OpenCull.App;

/// <summary>Explicit preview/confirmation for an in-place rename, including interrupted plans.</summary>
public sealed class RenameWindow : ThemedWindow
{
    private readonly SqliteSessionStore _store;
    private readonly SessionDocument _document;
    private readonly string _jpegPath;
    private readonly TextBox _name = new() { MinWidth = 250 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };
    private readonly Button _execute = new() { Content = UiText.Get("Renommer"), IsDefault = true };
    internal bool Changed { get; private set; }
    private readonly Button _abandon = new() { Content = UiText.Get("Abandonner la reprise"), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    private readonly CancellationTokenSource _lifetime = new();
    private RenamePlan? _plan;
    private bool _resume;
    private bool _busy;
    private bool _closeApproved;
    private bool _closing;
    private Task _work = Task.CompletedTask;
    internal Task PendingWork => _work;

    public RenameWindow(SqliteSessionStore store, SessionDocument document, string jpegPath, RenamePlan? pending = null)
    {
        _store = store;
        _document = document;
        _jpegPath = jpegPath;
        Title = pending is null ? UiText.Get("Renommer la photo") : UiText.Get("Reprendre le renommage interrompu");
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/OpenCull;component/Assets/OpenCull.ico"));
        Width = 430; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Frame");
        SetResourceReference(ForegroundProperty, "Ink");
        _execute.SetResourceReference(StyleProperty, "PrimaryButton");
        _abandon.SetResourceReference(StyleProperty, "DangerButton");
        var layout = new StackPanel { Margin = new Thickness(18) };
        layout.Children.Add(new TextBlock { Text = UiText.Get("Nouveau nom sans extension"), Margin = new Thickness(0, 0, 0, 8) });
        layout.Children.Add(_name);
        layout.Children.Add(_status);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = new Button { Content = UiText.Get("Annuler"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        actions.Children.Add(_abandon);
        actions.Children.Add(cancel);
        actions.Children.Add(_execute);
        layout.Children.Add(actions);
        Content = layout;
        _name.Text = pending?.NewStem ?? Path.GetFileNameWithoutExtension(jpegPath);
        ContentRendered += (_, _) => { if (!_resume) { _name.Focus(); _name.SelectAll(); } };
        _name.TextChanged += (_, _) => _status.Text = "";
        _execute.Click += (_, _) => _work = RunAsync(ExecuteAsync);
        _abandon.Click += (_, _) => _work = RunAsync(async () =>
        {
            await _store.AbandonRenameAsync(_plan!.Id);
            Finish();
        });
        if (pending is not null) { SetPending(pending); }
        Closing += Window_Closing;
        Closed += (_, _) => _lifetime.Dispose();
    }

    private void SetPending(RenamePlan plan)
    {
        _plan = plan;
        _resume = true;
        _name.IsEnabled = false;
        _execute.Content = UiText.Get("Reprendre");
        _status.Text = plan.Error ?? UiText.Get("Un renommage a été interrompu.");
        _abandon.Visibility = plan.Files.All(file => file.State == RenameState.Pending) ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool Confirm(RenamePlan plan)
    {
        var remaining = plan.Files.Where(file => file.State != RenameState.Completed).ToArray();
        var dialog = new ThemedWindow
        {
            Owner = this, Title = UiText.Get("Confirmer le renommage"), Width = 430, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Background = Background, Foreground = Foreground, Icon = Icon
        };
        var content = new StackPanel { Margin = new Thickness(18) };
        var title = new TextBlock { Text = remaining.Length switch
        {
            0 => UiText.Get("Finaliser la mise à jour du catalogue ?"),
            1 => UiText.Get("Renommer 1 fichier ?"),
            _ => UiText.Format($"Renommer {remaining.Length} fichiers ?")
        }};
        title.SetResourceReference(StyleProperty, "DialogHeading");
        content.Children.Add(title);
        foreach (var file in remaining)
        {
            content.Children.Add(new TextBlock { Text = $"{Path.GetFileName(file.Source)} → {Path.GetFileName(file.Destination)}",
                Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        }
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 0) };
        var cancel = new Button { Content = UiText.Get("Annuler"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        buttons.Children.Add(cancel);
        var confirm = new Button { Content = UiText.Get("Confirmer") };
        confirm.SetResourceReference(StyleProperty, "PrimaryButton");
        confirm.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(confirm);
        content.Children.Add(buttons);
        dialog.Content = content;
        return dialog.ShowModal() == true;
    }

    private void Finish()
    {
        Changed = _closeApproved = true;
        Close();
    }

    private async Task ExecuteAsync()
    {
        var plan = _plan ?? await new PhotoRenamePlanner().PlanAsync(_document, _jpegPath, _name.Text, _lifetime.Token);
        if (_closing || !Confirm(plan)) { return; }
        var unfinished = false;
        try
        {
            await new PhotoRenamer(_store).ExecuteAsync(plan, _document, true, _resume, _lifetime.Token);
        }
        finally
        {
            if (await _store.ReadRenameAsync() is { Finalized: false } pending) { unfinished = Changed = true; SetPending(pending); }
        }
        if (!unfinished && !_closing) { Finish(); }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy || _closing) { return; }
        _busy = true;
        ((UIElement)Content).IsEnabled = false;
        try { await action(); }
        catch (OperationCanceledException) { _status.Text = UiText.Get("Interrompu. Le journal conserve l'état des noms pour la reprise."); }
        catch (Exception exception) { _status.Text = UiText.Get("Renommage non terminé : ") + exception.Message; }
        finally { _busy = false; ((UIElement)Content).IsEnabled = true; }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closeApproved) { return; }
        e.Cancel = true;
        if (_closing) { return; }
        _closing = true;
        _lifetime.Cancel();
        await Task.Yield();
        await _work;
        _closeApproved = true;
        Close();
    }
}
