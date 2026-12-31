namespace OpenCull.Core.Tests;

// BAML resources and input devices are shared by WPF. Keep window tests in one collection.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WpfUiCollection
{
    public const string Name = "WPF windows";
}
