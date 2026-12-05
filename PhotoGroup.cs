using System.Collections.ObjectModel;

namespace Yaadein;

public sealed class PhotoGroup
{
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required ObservableCollection<PhotoItem> Photos { get; init; }
    public int Count => Photos.Count;
}
