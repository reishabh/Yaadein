using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;

namespace Yaadein;

public partial class MainWindow : Window
{
    private readonly List<PhotoItem> _allPhotos = [];
    private readonly HashSet<string> _excludedFolders = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _locationLookupCancellation;
    private string? _selectedFolder;
    private string _groupMode = "Yearly";
    private bool _recursive = true;
    private bool _locationsPending;
    private bool _isMoving;
    private int _scanGeneration;

    public MainWindow()
    {
        InitializeComponent();
        UpdateModeTabs();
    }

    private async void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder containing photos", Multiselect = false };
        if (dialog.ShowDialog(this) == true)
        {
            if (_selectedFolder is null || !string.Equals(Path.GetFullPath(_selectedFolder), Path.GetFullPath(dialog.FolderName), StringComparison.OrdinalIgnoreCase))
                _excludedFolders.Clear();
            _selectedFolder = dialog.FolderName;
            FolderText.Text = _selectedFolder;
            await ScanFolderAsync();
        }
    }

    private async void Rescan_Click(object sender, RoutedEventArgs e) => await ScanFolderAsync();

    private async void MoveResults_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_selectedFolder))
        {
            StatusText.Text = "Choose a source folder before moving results.";
            return;
        }

        var groups = PhotoLibrary.Group(GetFilteredPhotos(), _groupMode).ToList();
        var itemCount = groups.Sum(group => group.Photos.Count);
        if (itemCount == 0)
        {
            StatusText.Text = "There are no results to move.";
            return;
        }

        var folderDialog = new OpenFolderDialog { Title = "Choose where to move the organized results", Multiselect = false };
        if (folderDialog.ShowDialog(this) != true) return;

        var destinationRoot = Path.GetFullPath(folderDialog.FolderName);
        var sourceRoot = Path.GetFullPath(_selectedFolder);
        if (string.Equals(destinationRoot, sourceRoot, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Choose an output folder different from the scanned source folder.", "Choose another folder", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var groupDescription = _groupMode switch
        {
            "Monthly" => "month",
            "Location" => "location",
            "Trips" => "trip",
            _ => "year"
        };
        var confirmation = MessageBox.Show(
            this,
            $"Move {itemCount:N0} photos and videos into {groups.Count:N0} {groupDescription} folders under:\n\n{destinationRoot}\n\nItems will be moved, not copied. If a name already exists, the moved item will get a number suffix. Continue?",
            "Move organized results",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirmation != MessageBoxResult.Yes) return;

        BusyOverlay.Visibility = Visibility.Visible;
        BusyProgressBar.IsIndeterminate = false;
        BusyProgressBar.Minimum = 0;
        BusyProgressBar.Maximum = itemCount;
        BusyProgressBar.Value = 0;
        BusyStatusText.Text = $"Moving 0 of {itemCount:N0} items…";
        _isMoving = true;
        SetMoveActionsEnabled(false);
        StatusText.Text = $"Moving {itemCount:N0} items into {groups.Count:N0} folders…";
        try
        {
            var moveProgress = new Progress<PhotoMoveProgress>(update =>
            {
                BusyProgressBar.Value = update.Completed;
                BusyStatusText.Text = $"Moving {update.Completed:N0} of {update.Total:N0} · {update.CurrentFileName}";
                StatusText.Text = $"Moving {update.Completed:N0} of {update.Total:N0} items · {update.Moved:N0} moved · {update.Failed:N0} failed";
            });
            var moveResult = await Task.Run(() => PhotoMover.Move(groups, destinationRoot, moveProgress));
            var movedPaths = moveResult.MovedSourcePaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
            _allPhotos.RemoveAll(photo => movedPaths.Contains(Path.GetFullPath(photo.FilePath)));

            if (IsDescendantPath(destinationRoot, sourceRoot))
                _excludedFolders.Add(destinationRoot);

            PhotoCountText.Text = $"{_allPhotos.Count:N0} items";
            RefreshGroups();
            StatusText.Text = $"Moved {moveResult.MovedSourcePaths.Count:N0} items into {groups.Count:N0} folders. No copies were made.";

            if (moveResult.Failures.Count > 0)
            {
                var examples = string.Join(Environment.NewLine, moveResult.Failures.Take(5));
                var more = moveResult.Failures.Count > 5 ? $"{Environment.NewLine}…and {moveResult.Failures.Count - 5:N0} more." : "";
                MessageBox.Show(this,
                    $"Moved {moveResult.MovedSourcePaths.Count:N0} items. {moveResult.Failures.Count:N0} could not be moved:\n\n{examples}{more}",
                    "Some items could not be moved", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not move results: {ex.Message}";
        }
        finally
        {
            _isMoving = false;
            BusyOverlay.Visibility = Visibility.Collapsed;
            SetMoveActionsEnabled(true);
        }
    }

    private async Task ScanFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(_selectedFolder) || !Directory.Exists(_selectedFolder)) return;
        _locationLookupCancellation?.Cancel();
        _locationLookupCancellation?.Dispose();
        _locationLookupCancellation = new CancellationTokenSource();
        var scanGeneration = ++_scanGeneration;
        _locationsPending = false;
        MoveResultsButton.IsEnabled = true;
        BusyOverlay.Visibility = Visibility.Visible;
        BusyProgressBar.IsIndeterminate = true;
        BusyStatusText.Text = "Scanning photos and videos…";
        StatusText.Text = "Looking for photos and reading their details…";
        try
        {
            var excludedFolders = _excludedFolders.ToArray();
            var result = await Task.Run(() => PhotoLibrary.Scan(_selectedFolder, _recursive, excludedFolders));
            _allPhotos.Clear();
            _allPhotos.AddRange(result.Photos);
            PhotoCountText.Text = $"{_allPhotos.Count:N0} items";
            var fileDates = _allPhotos.Count(photo => photo.DateFromFile);
            var note = result.Unreadable > 0 ? $" · {result.Unreadable} unreadable files skipped" : "";
            if (fileDates > 0) note += $" · {fileDates} use file dates because capture time was missing";
            StatusText.Text = $"{_allPhotos.Count:N0} photos and videos found{note}. Looking up place names in the background.";
            var photosForLookup = _allPhotos.ToArray();
            RefreshGroups();
            if (photosForLookup.Any(photo => photo.Latitude is not null && photo.Longitude is not null))
            {
                _locationsPending = true;
                MoveResultsButton.IsEnabled = false;
                _ = ResolveLocationNamesAsync(photosForLookup, scanGeneration, _locationLookupCancellation.Token);
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not scan that folder: {ex.Message}";
            EmptyState.Visibility = Visibility.Visible;
        }
        finally { BusyOverlay.Visibility = Visibility.Collapsed; }
    }

    private async Task ResolveLocationNamesAsync(PhotoItem[] photos, int scanGeneration, CancellationToken cancellationToken)
    {
        var progress = new Progress<LocationLookupProgress>(update =>
        {
            if (scanGeneration != _scanGeneration || cancellationToken.IsCancellationRequested) return;
            foreach (var photo in photos.Where(photo => photo.LocationKey == update.LocationKey))
                photo.UpdateLocationLabel(update.PlaceName);
            if (_isMoving) return;
            if (_groupMode is "Location" or "Trips") RefreshGroups();
            StatusText.Text = $"Finding place names {update.Completed:N0} of {update.Total:N0} · {update.CacheHits:N0} cached";
        });

        try
        {
            var names = await LocationResolver.ResolveAsync(photos, progress, cancellationToken);
            if (scanGeneration != _scanGeneration || cancellationToken.IsCancellationRequested) return;
            foreach (var photo in photos)
                if (_allPhotos.Contains(photo) && names.TryGetValue(photo.LocationKey, out var placeName)) photo.UpdateLocationLabel(placeName);
            _locationsPending = false;
            if (_groupMode is "Location" or "Trips") RefreshGroups();
            var namedPlaces = names.Count(pair => pair.Value != "Location unavailable");
            if (!_isMoving) StatusText.Text = $"Named {namedPlaces:N0} of {names.Count:N0} places · OpenStreetMap contributors provide the map data.";
            MoveResultsButton.IsEnabled = !_isMoving;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (scanGeneration == _scanGeneration)
            {
                _locationsPending = false;
                if (!_isMoving) StatusText.Text = $"Could not resolve some place names: {ex.Message}";
                MoveResultsButton.IsEnabled = !_isMoving;
            }
        }
    }

    private void RefreshGroups()
    {
        var query = SearchBox.Text.Trim();
        var photos = GetFilteredPhotos();
        var previousGroupTitle = (GroupTabs.SelectedItem as PhotoGroup)?.Title;
        var groups = PhotoLibrary.Group(photos, _groupMode).ToList();
        GroupTabs.ItemsSource = new ObservableCollection<PhotoGroup>(groups);
        GroupTabs.SelectedItem = groups.FirstOrDefault(group => group.Title == previousGroupTitle) ?? groups.FirstOrDefault();
        PageTitle.Text = _groupMode switch
        {
            "Monthly" => "Photos by month",
            "Location" => "Photos by location",
            "Trips" => "Photos by trip",
            _ => "Photos by year"
        };
        EyebrowText.Text = _groupMode switch { "Trips" => "MOMENTS THAT WENT TOGETHER", "Location" => "MEMORIES ON THE MAP", "Monthly" => "A MONTH AT A TIME", _ => "YOUR MEMORIES, IN ORDER" };
        if (!string.IsNullOrWhiteSpace(query)) StatusText.Text = $"Showing {photos.Count:N0} of {_allPhotos.Count:N0} items matching “{query}”.";
        else if (_allPhotos.Count == 0) StatusText.Text = "Choose a folder to scan your photo library.";
        EmptyState.Visibility = groups.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (groups.Count == 0 && !string.IsNullOrWhiteSpace(query))
        {
            EmptyTitle.Text = "No matching photos";
            EmptyMessage.Text = "Try a different filename or folder name.";
            EmptyChooseButton.Visibility = Visibility.Collapsed;
        }
        else if (_selectedFolder is not null && _allPhotos.Count == 0)
        {
            EmptyTitle.Text = "No readable media found";
            EmptyMessage.Text = "Choose another folder containing supported photos or videos.";
            EmptyChooseButton.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyTitle.Text = "Start with a photo folder";
            EmptyMessage.Text = "Choose a folder and Yaadein will arrange your photos and videos by year, month, location, and trips.";
            EmptyChooseButton.Visibility = Visibility.Visible;
        }
        UpdateModeTabs();
    }

    private List<PhotoItem> GetFilteredPhotos()
    {
        var query = SearchBox.Text.Trim();
        return string.IsNullOrWhiteSpace(query)
            ? _allPhotos.ToList()
            : _allPhotos.Where(photo =>
                photo.FileName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                photo.FolderLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private static bool IsDescendantPath(string candidate, string parent)
    {
        var relative = Path.GetRelativePath(parent, candidate);
        return !Path.IsPathRooted(relative) && relative != "." && relative != ".." &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
               !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
    }

    private void SetMoveActionsEnabled(bool enabled)
    {
        MoveResultsButton.IsEnabled = enabled && !_locationsPending;
        RescanButton.IsEnabled = enabled;
        ChooseFolderButton.IsEnabled = enabled;
        EmptyChooseButton.IsEnabled = enabled;
        SearchBox.IsEnabled = enabled;
        GroupTabs.IsEnabled = enabled;
        YearlyNavButton.IsEnabled = enabled;
        MonthlyNavButton.IsEnabled = enabled;
        LocationNavButton.IsEnabled = enabled;
        TripsNavButton.IsEnabled = enabled;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized) RefreshGroups();
    }

    private void Yearly_Click(object sender, RoutedEventArgs e) => SetMode("Yearly");
    private void Monthly_Click(object sender, RoutedEventArgs e) => SetMode("Monthly");
    private void Location_Click(object sender, RoutedEventArgs e) => SetMode("Location");
    private void Trips_Click(object sender, RoutedEventArgs e) => SetMode("Trips");

    private void SetMode(string mode)
    {
        _groupMode = mode;
        RefreshGroups();
    }

    private void UpdateModeTabs()
    {
        var options = new[]
        {
            ("Yearly", YearlyNavButton),
            ("Monthly", MonthlyNavButton),
            ("Location", LocationNavButton),
            ("Trips", TripsNavButton)
        };
        foreach (var (mode, button) in options)
        {
            var selected = mode == _groupMode;
            button.Background = selected ? (Brush)FindResource("AeroSelectedBrush") : Brushes.Transparent;
            button.Foreground = Brushes.White;
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeRestore_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        MaximizeButton.ToolTip = maximized ? "Restore" : "Maximize";
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            MaximizeRestore_Click(sender, e);
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void PhotoCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string path } || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = $"Could not open photo: {ex.Message}"; }
    }

    private void AttributionLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = $"Could not open attribution: {ex.Message}"; }
        e.Handled = true;
    }
}
