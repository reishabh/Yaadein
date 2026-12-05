using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Yaadein;

public static class PhotoLibrary
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp" };
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".avi", ".3gp", ".3g2", ".mkv", ".webm" };

    public static (List<PhotoItem> Photos, int Unreadable) Scan(string folder, bool recursive, IEnumerable<string>? excludedFolders = null)
    {
        var photos = new List<PhotoItem>();
        var unreadable = 0;
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var excluded = excludedFolders?.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
                       ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in EnumerateSafely(folder, option, excluded))
        {
            var isVideo = VideoExtensions.Contains(Path.GetExtension(file));
            if (!isVideo && !Extensions.Contains(Path.GetExtension(file))) continue;
            try
            {
                IReadOnlyList<MetadataExtractor.Directory> dirs;
                try { dirs = ImageMetadataReader.ReadMetadata(file); }
                catch when (isVideo) { dirs = Array.Empty<MetadataExtractor.Directory>(); }
                var exif = dirs.OfType<ExifSubIfdDirectory>().FirstOrDefault();
                var gps = dirs.OfType<GpsDirectory>().FirstOrDefault();
                var quickTime = dirs.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault();
                var date = exif?.GetDateTime(ExifDirectoryBase.TagDateTimeOriginal)
                           ?? exif?.GetDateTime(ExifDirectoryBase.TagDateTimeDigitized)
                           ?? dirs.OfType<ExifIfd0Directory>().FirstOrDefault()?.GetDateTime(ExifDirectoryBase.TagDateTime);
                if (date is null)
                {
                    try { date = quickTime?.GetDateTime(QuickTimeMetadataHeaderDirectory.TagCreationDate); }
                    catch { /* A video can contain a malformed creation timestamp. */ }
                }
                var dateFromFile = date is null;
                date ??= File.GetLastWriteTime(file);

                double? latitude = null, longitude = null;
                try
                {
                    var location = gps?.GetGeoLocation();
                    if (location.HasValue && !location.Value.IsZero)
                    {
                        latitude = location.Value.Latitude;
                        longitude = location.Value.Longitude;
                    }
                }
                catch { /* GPS metadata can be incomplete or malformed. */ }
                if (latitude is null || longitude is null)
                {
                    try
                    {
                        var gpsText = quickTime?.GetString(QuickTimeMetadataHeaderDirectory.TagGpsLocation);
                        if (TryParseQuickTimeLocation(gpsText, out var videoLatitude, out var videoLongitude))
                        {
                            latitude = videoLatitude;
                            longitude = videoLongitude;
                        }
                    }
                    catch { /* QuickTime GPS metadata can be malformed. */ }
                }

                var locationKey = latitude is not null && longitude is not null
                    ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(latitude.Value, 4):F4},{Math.Round(longitude.Value, 4):F4}")
                    : "unknown";
                var locationLabel = latitude is not null && longitude is not null
                    ? "Resolving place…" : "Unknown location";

                photos.Add(new PhotoItem
                {
                    FilePath = file,
                    FileName = Path.GetFileName(file),
                    TakenAt = date,
                    DateFromFile = dateFromFile,
                    Latitude = latitude,
                    Longitude = longitude,
                    LocationKey = locationKey,
                    LocationLabel = locationLabel,
                    Thumbnail = isVideo ? null : LoadThumbnail(file),
                    IsVideo = isVideo
                });
            }
            catch
            {
                unreadable++;
            }
        }
        return (photos, unreadable);
    }

    public static IEnumerable<PhotoGroup> Group(IEnumerable<PhotoItem> source, string mode)
    {
        var photos = source.ToList();
        if (mode == "Trips") return GroupTrips(photos);

        Func<PhotoItem, string> key = mode switch
        {
            "Monthly" => p => p.TakenAt?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "unknown",
            "Location" => p => p.LocationKey,
            _ => p => p.TakenAt?.ToString("yyyy", CultureInfo.InvariantCulture) ?? "unknown"
        };

        var groups = photos.GroupBy(key).Select(group =>
        {
            var ordered = group.OrderByDescending(p => p.TakenAt).ToList();
            var title = mode switch
            {
                "Monthly" when group.Key != "unknown" => DateTime.ParseExact(group.Key, "yyyy-MM", CultureInfo.InvariantCulture).ToString("MMMM yyyy"),
                "Location" => ordered.First().LocationLabel,
                _ => group.Key == "unknown" ? "Date unknown" : group.Key
            };
            var countText = FormatMediaCount(ordered);
            var subtitle = mode == "Location" ? $"{countText} · grouped within ~10 m" : countText;
            return new PhotoGroup { Title = title, Subtitle = subtitle, Photos = new ObservableCollection<PhotoItem>(ordered) };
        });

        return mode == "Location"
            ? groups.OrderBy(g => g.Title, StringComparer.CurrentCultureIgnoreCase).ToList()
            : groups.OrderByDescending(g => g.Photos.FirstOrDefault()?.TakenAt).ToList();
    }

    private static IEnumerable<PhotoGroup> GroupTrips(List<PhotoItem> photos)
    {
        var dated = photos.Where(p => p.TakenAt is not null)
            .OrderBy(p => p.TakenAt).ToList();
        var unknown = photos.Where(p => p.TakenAt is null).ToList();
        var trips = new List<List<PhotoItem>>();

        foreach (var photo in dated)
        {
            var day = photo.TakenAt!.Value.Date;
            var current = trips.LastOrDefault();
            var previous = current?.LastOrDefault();
            if (current is null || previous?.TakenAt is null ||
                day - previous.TakenAt.Value.Date > TimeSpan.FromDays(1) ||
                photo.LocationKey != previous.LocationKey)
            {
                trips.Add(new List<PhotoItem>());
                current = trips[^1];
            }
            current.Add(photo);
        }

        var results = trips.Select((trip, index) =>
        {
            var first = trip[0].TakenAt!.Value;
            var last = trip[^1].TakenAt!.Value;
            var dateSpan = first.Date == last.Date ? first.ToString("d MMM yyyy") : $"{first:d MMM} – {last:d MMM yyyy}";
            var location = trip[0].LocationLabel;
            return new PhotoGroup
            {
                Title = $"Trip {index + 1} · {dateSpan}",
                Subtitle = $"{location} · {FormatMediaCount(trip)}",
                Photos = new ObservableCollection<PhotoItem>(trip.OrderByDescending(p => p.TakenAt))
            };
        }).OrderByDescending(g => g.Photos.First().TakenAt).ToList();

        if (unknown.Count > 0)
            results.Add(new PhotoGroup { Title = "Date unknown", Subtitle = $"{FormatMediaCount(unknown)} · cannot determine trip dates", Photos = new ObservableCollection<PhotoItem>(unknown) });
        return results;
    }

    private static string FormatMediaCount(IEnumerable<PhotoItem> source)
    {
        var photos = source.Count(item => !item.IsVideo);
        var videos = source.Count(item => item.IsVideo);
        if (videos == 0) return $"{photos} photos";
        if (photos == 0) return $"{videos} videos";
        return $"{photos} photos · {videos} videos";
    }

    private static BitmapSource? LoadThumbnail(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 192;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch { return null; }
    }

    private static bool TryParseQuickTimeLocation(string? value, out double latitude, out double longitude)
    {
        latitude = longitude = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var match = Regex.Match(value.Trim(), @"^([+-]\d{2}(?:\.\d+)?)([+-]\d{3}(?:\.\d+)?)(?:[+-]\d+(?:\.\d+)?)?/?$");
        return match.Success &&
               double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out latitude) &&
               double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out longitude) &&
               latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;
    }

    private static IEnumerable<string> EnumerateSafely(string root, SearchOption option, HashSet<string> excludedFolders)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IEnumerable<string> files;
            try { files = System.IO.Directory.EnumerateFiles(current).ToArray(); }
            catch { continue; }
            foreach (var file in files) yield return file;
            if (option != SearchOption.AllDirectories) continue;
            IEnumerable<string> directories;
            try { directories = System.IO.Directory.EnumerateDirectories(current).ToArray(); }
            catch { continue; }
            foreach (var directory in directories)
            {
                string fullPath;
                try { fullPath = Path.GetFullPath(directory); }
                catch { continue; }
                if (!excludedFolders.Contains(fullPath)) pending.Push(fullPath);
            }
        }
    }
}
