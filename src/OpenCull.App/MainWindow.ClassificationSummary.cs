using OpenCull.Core;

namespace OpenCull.App;

public partial class MainWindow
{
    private readonly ClassificationSummary _classificationSummary = new();

    private bool CommitPhotoDecision(LogicalPhoto photo, PhotoCategory category, int rating, string? categoryId = null)
    {
        var visible = _filter.Matches(photo);
        _classificationSummary.Change(photo.Category, photo.Rating, category, rating);
        photo.AssignCategory(category, categoryId ?? CategoryId(category));
        photo.Rating = rating;
        _dirtyDecisionGroups.Add(photo.JpegPath);
        return visible != _filter.Matches(photo);
    }

    private void UpdateCommittedClassification(bool membershipChanged)
    {
        _classifiedPhotos = _classificationSummary.Classified;
        _ratedPhotos = _classificationSummary.Rated;
        // Preserve virtualization, scroll and multi-selection when the visible members have not changed.
        if (membershipChanged || _query.Order is LibraryOrder.Category or LibraryOrder.Rating) { RebuildLibrary(); }
        else { RefreshStackDecisions(); UpdateFilterCounts(); }
        UpdateClassificationControls();
        UpdateProgress();
    }
}
