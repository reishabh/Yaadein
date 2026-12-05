using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Yaadein;

public sealed record LocationLookupProgress(int Completed, int Total, int CacheHits, string LocationKey, string PlaceName);

public static class LocationResolver
{
    private static readonly HttpClient Http = CreateClient();
    private static readonly SemaphoreSlim RequestGate = new(1, 1);
    private static DateTime _lastRequestStartedUtc = DateTime.MinValue;
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Yaadein", "photon-location-cache.json");

    public static async Task<Dictionary<string, string>> ResolveAsync(
        IEnumerable<PhotoItem> photos,
        IProgress<LocationLookupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var cache = await LoadCacheAsync(cancellationToken);
        var places = photos
            .Where(photo => photo.Latitude is not null && photo.Longitude is not null)
            .GroupBy(photo => photo.LocationKey, StringComparer.Ordinal)
            .Select(group => new
            {
                Key = group.Key,
                Latitude = group.First().Latitude!.Value,
                Longitude = group.First().Longitude!.Value
            })
            .ToList();

        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        var cacheHits = 0;
        for (var index = 0; index < places.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var place = places[index];
            if (cache.TryGetValue(place.Key, out var cachedName))
            {
                resolved[place.Key] = cachedName;
                cacheHits++;
            }
            else
            {
                var name = await LookupPlaceNameAsync(place.Latitude, place.Longitude, cancellationToken);
                resolved[place.Key] = name ?? "Location unavailable";
                if (!string.IsNullOrWhiteSpace(name))
                {
                    cache[place.Key] = name;
                    await SaveCacheAsync(cache, cancellationToken);
                }
            }

                progress?.Report(new LocationLookupProgress(index + 1, places.Count, cacheHits, place.Key, resolved[place.Key]));
        }

        return resolved;
    }

    private static async Task<string?> LookupPlaceNameAsync(double latitude, double longitude, CancellationToken cancellationToken)
    {
        await RequestGate.WaitAsync(cancellationToken);
        try
        {
            var wait = TimeSpan.FromSeconds(1.1) - (DateTime.UtcNow - _lastRequestStartedUtc);
            if (_lastRequestStartedUtc != DateTime.MinValue && wait > TimeSpan.Zero)
                await Task.Delay(wait, cancellationToken);

            // Request the closest indexed address or point of interest for this location cell.
            var roundedLatitude = Math.Round(latitude, 5).ToString("F5", CultureInfo.InvariantCulture);
            var roundedLongitude = Math.Round(longitude, 5).ToString("F5", CultureInfo.InvariantCulture);
            var uri = "https://photon.komoot.io/reverse?lang=en" +
                      $"&lat={Uri.EscapeDataString(roundedLatitude)}&lon={Uri.EscapeDataString(roundedLongitude)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            _lastRequestStartedUtc = DateTime.UtcNow;
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var result = await JsonSerializer.DeserializeAsync<PhotonResponse>(stream, cancellationToken: cancellationToken);
            return result?.Features?.FirstOrDefault()?.Properties is { } place ? FormatPlaceName(place) : null;
        }
        catch (HttpRequestException) { return null; }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (JsonException) { return null; }
        finally { RequestGate.Release(); }
    }

    private static string? FormatPlaceName(PhotonProperties place)
    {
        var settlement = First(place.City, place.Town, place.Village, place.District, place.County, place.State);
        var country = place.Country;
        var poiName = place.Name;
        var poiType = GetPlaceType(place.OsmKey, place.OsmValue);

        string? locality;
        if (!string.IsNullOrWhiteSpace(poiName) && !string.Equals(poiName, settlement, StringComparison.OrdinalIgnoreCase))
            locality = string.IsNullOrWhiteSpace(poiType) ? poiName : $"{poiName} · {poiType}";
        else if (!string.IsNullOrWhiteSpace(poiType))
            locality = poiType;
        else
            locality = settlement;

        if (!string.IsNullOrWhiteSpace(locality) && !string.IsNullOrWhiteSpace(settlement) &&
            !string.Equals(locality, settlement, StringComparison.OrdinalIgnoreCase) &&
            !locality.Contains(settlement, StringComparison.OrdinalIgnoreCase))
            locality = $"{locality}, {settlement}";

        if (!string.IsNullOrWhiteSpace(locality) && !string.IsNullOrWhiteSpace(country))
            return string.Equals(locality, country, StringComparison.OrdinalIgnoreCase) ? country : $"{locality}, {country}";
        if (!string.IsNullOrWhiteSpace(locality)) return locality;
        if (!string.IsNullOrWhiteSpace(country)) return country;
        return null;
    }

    private static string? GetPlaceType(string? category, string? type)
    {
        var value = type;
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.ToLowerInvariant() switch
        {
            "restaurant" => "Restaurant",
            "cafe" => "Café",
            "fast_food" => "Fast food",
            "fuel" => "Fuel station",
            "mall" => "Shopping mall",
            "department_store" => "Department store",
            "supermarket" => "Supermarket",
            "convenience" => "Convenience store",
            "hotel" => "Hotel",
            "museum" => "Museum",
            "park" => "Park",
            "station" => "Station",
            "parking" => "Parking",
            _ when string.Equals(category, "amenity", StringComparison.OrdinalIgnoreCase) => "Place",
            _ => null
        };
    }

    private static string? First(params string?[] values) => values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("YaadeinPhotoOrganizer/1.0 (Windows desktop application)");
        return client;
    }

    private static async Task<Dictionary<string, string>> LoadCacheAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(CachePath)) return new Dictionary<string, string>(StringComparer.Ordinal);
            await using var stream = File.OpenRead(CachePath);
            return await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(stream, cancellationToken: cancellationToken)
                   ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch { return new Dictionary<string, string>(StringComparer.Ordinal); }
    }

    private static async Task SaveCacheAsync(Dictionary<string, string> cache, CancellationToken cancellationToken)
    {
        try
        {
            var directory = Path.GetDirectoryName(CachePath)!;
            Directory.CreateDirectory(directory);
            var temporaryPath = CachePath + ".tmp";
            await using (var stream = File.Create(temporaryPath))
                await JsonSerializer.SerializeAsync(stream, cache, cancellationToken: cancellationToken);
            File.Move(temporaryPath, CachePath, overwrite: true);
        }
        catch { /* Location names remain available during this run if the local cache cannot be written. */ }
    }

    private sealed class PhotonResponse
    {
        [JsonPropertyName("features")] public List<PhotonFeature>? Features { get; set; }
    }

    private sealed class PhotonFeature
    {
        [JsonPropertyName("properties")] public PhotonProperties? Properties { get; set; }
    }

    private sealed class PhotonProperties
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("city")] public string? City { get; set; }
        [JsonPropertyName("town")] public string? Town { get; set; }
        [JsonPropertyName("village")] public string? Village { get; set; }
        [JsonPropertyName("district")] public string? District { get; set; }
        [JsonPropertyName("county")] public string? County { get; set; }
        [JsonPropertyName("state")] public string? State { get; set; }
        [JsonPropertyName("country")] public string? Country { get; set; }
        [JsonPropertyName("osm_key")] public string? OsmKey { get; set; }
        [JsonPropertyName("osm_value")] public string? OsmValue { get; set; }
    }
}
