using System.ComponentModel;

namespace OpenCull.Core;

/// <summary>In-memory references only; never accesses the filesystem.</summary>
public sealed class LogicalPhoto : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private PhotoCategory _category;
    private int _rating;
    public string? CategoryId { get; private set; }

    public LogicalPhoto(string jpegPath, string? rawPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jpegPath);
        if (rawPath is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(rawPath);
        }

        JpegPath = jpegPath;
        RawPath = rawPath;
    }

    // The catalog key is the display source, including for a standalone RAW.
    public string JpegPath { get; }
    public string? JpegFile => IsRawOnly ? null : JpegPath;
    public string? RawFile => IsRawOnly ? JpegPath : RawPath;
    public bool IsRawOnly => RawPath is null && !RecyclePaths.IsJpeg(JpegPath);
    public PhotoFiles Components => RawPath != null ? PhotoFiles.Pair : IsRawOnly ? PhotoFiles.Raw : PhotoFiles.Jpeg;

    /// <summary>Opaque companion reference, without decoding or pairing policy.</summary>
    public string? RawPath { get; }

    public PhotoCategory Category
    {
        get => _category;
        set => AssignCategory(value, value == PhotoCategory.Unclassified ? null : CategoryDefinitions.LegacyId(value));
    }

    public void AssignCategory(PhotoCategory category, string? id)
    {
        if (!Enum.IsDefined(category) || ((category != PhotoCategory.Unclassified || id is not null) && !Guid.TryParseExact(id, "N", out _)))
        { throw new ArgumentOutOfRangeException(nameof(category)); }
        var changed = _category != category || CategoryId != id;
        _category = category;
        CategoryId = id;
        if (changed)
        {
            PropertyChanged?.Invoke(this, new(nameof(Category)));
            PropertyChanged?.Invoke(this, new(nameof(CategoryId)));
        }
    }

    public int Rating
    {
        get => _rating;
        set
        {
            if (value is < 0 or > 5)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            if (_rating != value)
            {
                _rating = value;
                PropertyChanged?.Invoke(this, new(nameof(Rating)));
            }
        }
    }
}
