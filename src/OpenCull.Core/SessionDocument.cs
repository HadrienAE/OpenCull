namespace OpenCull.Core;

/// <summary>Values saved in a project; no image content or derived thumbnail data.</summary>
public sealed record SessionDocument(
    string RootFolder,
    InventoryOptions Options,
    IReadOnlyList<InventoryEntry> Entries,
    int FilesExamined,
    string? SelectedJpegPath,
    bool NativeSize)
{
    // RootFolder remains the anchor of existing operation journals, even for an emptied project.
    public IReadOnlyList<ImportFolder> Folders { get; init; } = [new(RootFolder, Options.Recursive)];

    public ImportFolder? SourceFor(string path) => Folders.FirstOrDefault(folder => folder.Contains(path));

    public IReadOnlyList<string> ExcludedOriginals { get; init; } = [];
    public IReadOnlyList<string> ValidatedPhotos { get; init; } = [];
}
