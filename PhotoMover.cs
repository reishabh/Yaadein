using System.IO;

namespace Yaadein;

public sealed class PhotoMoveResult
{
    public List<string> MovedSourcePaths { get; } = [];
    public List<string> Failures { get; } = [];
}

public sealed record PhotoMoveProgress(int Completed, int Total, int Moved, int Failed, string CurrentFileName);

public static class PhotoMover
{
    public static PhotoMoveResult Move(IEnumerable<PhotoGroup> groups, string destinationRoot, IProgress<PhotoMoveProgress>? progress = null)
    {
        var result = new PhotoMoveResult();
        Directory.CreateDirectory(destinationRoot);
        var items = groups.SelectMany(group => group.Photos.Select(photo => (Group: group, Photo: photo))).ToList();
        var reportEvery = Math.Max(1, items.Count / 100);
        var completed = 0;

        foreach (var (group, item) in items)
        {
            var groupFolder = Path.Combine(destinationRoot, SafeFolderName(group.Title));
            try
            {
                var sourcePath = Path.GetFullPath(item.FilePath);
                Directory.CreateDirectory(groupFolder);
                var destinationPath = Path.Combine(groupFolder, Path.GetFileName(sourcePath));
                if (!string.Equals(sourcePath, Path.GetFullPath(destinationPath), StringComparison.OrdinalIgnoreCase))
                {
                    destinationPath = FindAvailableName(destinationPath);
                    File.Move(sourcePath, destinationPath);
                    result.MovedSourcePaths.Add(sourcePath);
                }
            }
            catch (Exception ex)
            {
                result.Failures.Add($"{item.FileName}: {ex.Message}");
            }

            completed++;
            if (completed % reportEvery == 0 || completed == items.Count)
            {
                progress?.Report(new PhotoMoveProgress(completed, items.Count, result.MovedSourcePaths.Count, result.Failures.Count, item.FileName));
            }
        }

        return result;
    }

    private static string SafeFolderName(string name)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(name.Select(character => invalidCharacters.Contains(character) ? '-' : character).ToArray())
            .Trim()
            .TrimEnd('.');
        return string.IsNullOrWhiteSpace(safe) ? "Unsorted" : safe;
    }

    private static string FindAvailableName(string desiredPath)
    {
        if (!File.Exists(desiredPath) && !Directory.Exists(desiredPath)) return desiredPath;

        var folder = Path.GetDirectoryName(desiredPath)!;
        var stem = Path.GetFileNameWithoutExtension(desiredPath);
        var extension = Path.GetExtension(desiredPath);
        for (var suffix = 2; ; suffix++)
        {
            var candidate = Path.Combine(folder, $"{stem} ({suffix}){extension}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }
}
