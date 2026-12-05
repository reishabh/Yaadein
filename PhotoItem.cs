using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;

namespace Yaadein;

public sealed class PhotoItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private string _locationLabel = "Unknown location";

    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required BitmapSource? Thumbnail { get; init; }
    public DateTime? TakenAt { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public required string LocationKey { get; init; }
    public required string LocationLabel { get => _locationLabel; init => _locationLabel = value; }
    public bool IsVideo { get; init; }
    public bool DateFromFile { get; init; }
    public string DateLabel => TakenAt is null ? "Date unknown" :
        TakenAt.Value.ToString("d MMM yyyy · h:mm tt") + (DateFromFile ? " · file date" : "");
    public string FolderLabel => Path.GetFileName(Path.GetDirectoryName(FilePath)) ?? "";
    public string CoordinatesLabel => Latitude is not null && Longitude is not null
        ? $"{Latitude:F5}, {Longitude:F5}" : "No GPS data";

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected == value) return; _isSelected = value; OnPropertyChanged(); }
    }

    public void UpdateLocationLabel(string value)
    {
        if (_locationLabel == value) return;
        _locationLabel = value;
        OnPropertyChanged(nameof(LocationLabel));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
