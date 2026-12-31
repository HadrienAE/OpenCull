using OpenCull.Core;
using System.Windows;
using System.Windows.Controls;
using OpenCull.Imaging;

namespace OpenCull.App;

public partial class ComparisonView
{
    private readonly List<string> _candidates = [];
    private IReadOnlyList<string> _members = [];
    private int _candidateIndex;
    private DisplayPhoto? _candidateImage;
    private Func<string[], Task<bool>>? _reject;
    private Func<string, int, bool>? _confirm;
    internal event Action<string>? WinnerChosen;
    internal event Action<string, string>? PairChanged;
    private bool _stackBusy;
    internal ShortcutContext KeyContext => _members.Count == 0 ? ShortcutContext.Comparison : ShortcutContext.Stack;

    internal void ConfigureStack(IReadOnlyList<string> members, bool canReject,
        Func<string[], Task<bool>> reject, Func<string, int, bool> confirm)
    {
        _members = members;
        _candidates.AddRange(members.Skip(1));
        _reject = canReject ? reject : null;
        _confirm = confirm;
        StackBar.Visibility = Visibility.Visible;
        RefreshStack();
    }

    private void RefreshStack()
    {
        if (_members.Count == 0) { return; }
        StackBar.IsEnabled = _ready && !_stackBusy;
        CandidatePosition.Text = $"B · {_candidateIndex + 1} / {_candidates.Count}";
        PreviousCandidate.IsEnabled = _candidateIndex > 0;
        NextCandidate.IsEnabled = _candidateIndex + 1 < _candidates.Count;
        PromoteCandidate.IsEnabled = KeepReference.IsEnabled = _reject != null;
        if (_reject is null) { StackMessage.Text = UiText.Get("Catégorie de rejet indisponible."); }
    }

    private async void Stack_Click(object sender, RoutedEventArgs e) =>
        await RunStackAsync((string)((Button)sender).Tag);

    internal async Task RunStackAsync(string action)
    {
        if (!_ready || _stackBusy || _members.Count == 0) { return; }
        _stackBusy = true;
        StackMessage.Text = "";
        RefreshStack();
        try
        {
            if (action == "stackKeep")
            {
                if (_reject is null || !_confirm!(_pathA, _members.Count - 1)) { return; }
                if (await _reject(_members.Where(path => path != _pathA).ToArray()))
                {
                    WinnerChosen?.Invoke(_pathA);
                }
                else { StackMessage.Text = UiText.Get("Classement indisponible."); }
                return;
            }

            var promote = action == "stackPromote";
            var index = action switch
            {
                "stackNext" => _candidateIndex + 1,
                "stackPrevious" => _candidateIndex - 1,
                "stackPromote" when _reject != null => (_candidateIndex + 1) % _candidates.Count,
                _ => -1
            };
            if (index < 0 || index >= _candidates.Count) { return; }

            // Decode before committing a rejection so a missing JPEG leaves the pair unchanged.
            var last = promote && _candidates.Count == 1;
            var path = _candidates[index];
            var image = last ? null : await _loader.LoadAsync(path, 0, _lifetime.Token);
            if (!_ready) { return; }
            if (promote && !await _reject!([_pathA]))
            {
                StackMessage.Text = UiText.Get("Classement indisponible.");
                return;
            }
            if (!_ready) { return; }
            if (last)
            {
                WinnerChosen?.Invoke(_pathB);
                return;
            }

            _synchronizing = true;
            if (promote)
            {
                _pathA = _pathB;
                SetPhoto(ViewerA, _candidateImage!);
                ViewerA.SynchronizeFrom(ViewerB, relativeToFit: !_nativeComparison);
                _candidates.RemoveAt(_candidateIndex);
                if (index > _candidateIndex) { index--; }
            }
            _candidateIndex = index;
            _pathB = path;
            _candidateImage = image!;
            SetPhoto(ViewerB, image!);
            ViewerB.SynchronizeFrom(ViewerA, relativeToFit: !_nativeComparison);
            _showB = true;
            ApplyLayout();
            UpdatePair();
        }
        catch (OperationCanceledException) when (!_ready) { }
        catch (Exception exception) { StackMessage.Text = exception.Message; }
        finally
        {
            _synchronizing = false;
            _stackBusy = false;
            RefreshStack();
        }
    }
}
