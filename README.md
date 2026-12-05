# Yaadein

A Windows desktop photo browser built with WPF and .NET 8. It scans a selected folder (including subfolders) and displays photos grouped by year, month, approximate GPS location, or trip. It reads files without moving or changing them. Double-click a photo card to open the original in the Windows default photo app.

The interface uses a dark aurora theme with teal and violet highlights. Choose a grouping from the left panel; the right-side tabs are labeled with the actual result groups, such as “January 2014,” a year, a location, or a trip. Photo cards animate gently on hover.

## Run

Open `Yaadein.csproj` in Visual Studio 2022 with the .NET desktop development workload, or run `dotnet run` on Windows with the .NET 8 SDK. NuGet restore downloads MetadataExtractor for EXIF date and GPS reading.

## Create a Windows installer

Install Inno Setup 6 and the .NET 8 SDK, then run `.\installer\Build-Installer.ps1` from the repository root. It publishes a self-contained x64 build and creates `artifacts\installer\Yaadein-Setup-1.0.0.exe`. See [installer/README.md](installer/README.md) for details.

## Grouping behavior

- **Yearly / Monthly:** Uses the embedded capture date, then the file's last modified date if capture time is absent. The status line reports how many photos rely on file dates.
- **Location:** Groups embedded GPS positions into roughly 10 m areas, then looks up the nearest named place or point of interest. City/town and country are included when map data has them, with categories such as restaurant, shopping mall, and fuel station when available. Coordinates are sent to Photon (Komoot) for this lookup; successful place names are cached locally. Photos without GPS appear under “Unknown location.” Map data is from OpenStreetMap contributors.
- **Trips:** Starts a new group when the approximate location changes or the date gap exceeds one day. This means photos at the same location taken on consecutive calendar dates stay together. Date fallback behavior matches the yearly and monthly views.
- The search box filters by filename or containing folder. The app supports JPEG, PNG, BMP, GIF, TIFF, and WebP photos, plus MP4, MOV, M4V, AVI, 3GP, MKV, and WebM videos. Video cards display a video marker instead of a thumbnail.
- **Move results:** Choose a destination folder to move the current search results, grouped into subfolders using the selected mode. The app uses file moves, never creates file copies, and adds a number to a filename when that name already exists. A confirmation appears before any files are moved.
