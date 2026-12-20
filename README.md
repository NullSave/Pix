# Pix

A photo album and viewer for Windows, in the spirit of the Windows 10 Photos app. Add the folders you keep pictures in and Pix shows them as thumbnails, by month or folder by folder. Click a photo and it opens full screen with proper zoom. Pix can also be the app that opens pictures when you double-click them in File Explorer, whether or not they're in one of your folders.

There's no account, no cloud sync, no editor and no AI. Pix never changes your files: rotating only turns the view, and deleting moves the file to the Recycle Bin.

## Features

**Gallery**

- Add any number of folders (sidebar **Add a folder**, Ctrl+O, or drag folders onto the window). Subfolders are included.
- **All photos** shows everything in justified rows like the current Photos app, grouped by month using the date the photo was taken (from EXIF), or the file date when there isn't one.
- Each folder shows its subfolders as tiles (with a cover photo and a count) followed by its own photos. Breadcrumbs, Backspace, Alt+Left and the mouse back button go up a level.
- Sort by newest, oldest or name (names sort naturally, so `IMG_2` comes before `IMG_10`). Filter by name as you type (Ctrl+F).
- A thumbnail size slider (or Ctrl+mouse wheel) from small to large.
- Thumbnails come from the Windows thumbnail cache, so they're fast and match File Explorer. Pix decodes the image itself only when Windows has no thumbnail.
- The library is indexed, so it opens straight away, then catches up with changes in the background. Pix watches your folders, so new, renamed and deleted photos show up by themselves. F5 rescans.
- OneDrive files that are online-only appear with their Explorer thumbnail and aren't downloaded until you open them.

**Viewer**

- From the gallery, opens full screen by default (a setting), with the bars fading away when the mouse is still. A picture opened from File Explorer opens in a window instead, at the size and place you last left one. F11 switches between full screen and a window.
- Zoom like the current Photos app: mouse wheel at the cursor, the zoom slider, **+** and **−** buttons, presets from 25% to 1600%, double-click to flip between fit and 100%. 100% is one image pixel per screen pixel, so photos are pixel-sharp at 100% and above, even on high-DPI screens. Fit fills the view, enlarging pictures smaller than the screen; zoom out or press 1 to see one at its actual size.
- Drag to pan when zoomed in; the arrow keys pan too.
- Next and previous with the arrow keys, the on-screen arrows, the mouse side buttons or the filmstrip (T).
- Info panel (I): date taken, dimensions, file size, format, camera, lens, exposure, folder.
- Slideshow (F5), rotate the view (R), copy the picture (Ctrl+C), copy its path (Ctrl+Shift+C), show it in File Explorer (Ctrl+E), open with another app, delete to the Recycle Bin.
- Animated GIFs play. Photos are shown the right way up using their EXIF orientation.
- Opening a picture from File Explorer shows it in a viewer of its own, with the other pictures in the same folder one arrow key away.

**Formats**

Pix reads whatever Windows can decode, so the list grows with the image extensions you install. Windows itself reads JPEG, PNG, GIF, BMP, TIFF, ICO, JPEG XR and DNG. The free image extensions from the Microsoft Store (some come preinstalled) add HEIC/HEIF (iPhone photos), WebP, AVIF, JPEG XL and camera raw files. **Settings** lists what your PC can read.

## Requirements

- Windows 10 or 11 (64-bit).
- To run: the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64).
- To build: the .NET 10 SDK.

## Keyboard and mouse

**Gallery**

| Action | How |
|---|---|
| Move the selection | Arrow keys, Page Up/Down, Home/End |
| Open a photo or folder | Click, Enter or Space |
| Up one folder | Backspace, Alt+Left, mouse back button, or a breadcrumb |
| Search by name | Ctrl+F (Down or Enter goes back to the photos) |
| Larger / smaller thumbnails | Ctrl+mouse wheel, Ctrl+Plus / Ctrl+Minus, or the slider |
| Add a folder | Ctrl+O, or drag a folder onto the window |
| Rescan | F5 |
| Copy the selected photo | Ctrl+C |
| Delete the selected photo | Delete |
| More (show in folder, open with, copy path; on a sidebar folder, rescan or remove it) | Right-click |

**Viewer**

| Action | How |
|---|---|
| Next / previous photo | Right/Left (when not zoomed in), Page Down/Up, the on-screen arrows, mouse side buttons, filmstrip |
| First / last photo | Home / End |
| Zoom in / out | Mouse wheel (or Ctrl+wheel if the wheel is set to change photos), + / −, the slider |
| Fit / 100% | 0 / 1, the fit button, or double-click |
| Pan | Drag, or the arrow keys when zoomed in |
| Full screen | F11 or F |
| Slideshow | F5 (any key stops it; Left/Right still move) |
| Filmstrip | T |
| Info panel | I or Alt+Enter |
| Rotate the view right / left | R or Ctrl+R / Shift+R or Ctrl+L |
| Copy the picture / its path | Ctrl+C / Ctrl+Shift+C |
| Show in File Explorer | Ctrl+E |
| Delete | Delete |
| Back to the gallery (or close) | Esc or Backspace |

## Building and installing

From the project folder (the one containing `Pix.csproj`):

```powershell
# Debug build to try it out
dotnet run --project Pix.csproj

# Install: a single framework-dependent Pix.exe (about 0.5 MB) in a folder of your choice
dotnet publish Pix.csproj -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -o "C:\NullSave\Pix"
```

Name `Pix.csproj` because the folder also holds `Pix.sln`; without it the SDK builds the solution and warns about `-o`. Replace the `-o` path with wherever you want Pix installed. Install it outside the repo and outside any `bin` folder (see below). The output is `Pix.exe` plus an optional `Pix.pdb` (debug symbols).

> **Use `--no-self-contained`, not `--self-contained false`.** With the .NET 10 SDK, `--self-contained false` can still produce a self-contained build that bundles the whole .NET runtime. Add `-getProperty:SelfContained` to a publish command to check what it will produce without building anything.

## Opening pictures with Pix

Windows doesn't let an app make itself the default for a file type; since Windows 8 only the user can choose. So Pix does the part an app is allowed to do and hands you the rest:

1. Open **Settings** (bottom of the sidebar), tick the kinds of picture you want Pix to open and click **Use Pix for the selected types**.
2. Pix registers itself for those types and opens Windows **Default apps** at Pix's page. Choose Pix for each type there, or pick Pix the next time you use **Open with ▸ Choose another app**.

Registration is per-user (no admin rights) and lives under `HKCU`:

```
HKCU\Software\Classes\NullSave.Pix.<ext>            one ProgID per extension, e.g. NullSave.Pix.jpg
HKCU\Software\Classes\<ext>\OpenWithProgids          adds Pix to Open with
HKCU\Software\Classes\Applications\Pix.exe           Pix's Open with entry
HKCU\Software\NullSave\Pix\Capabilities              what Default apps shows for Pix
HKCU\Software\RegisteredApplications  Pix            points Default apps at the above
```

Nothing is taken away from other apps. If you move `Pix.exe`, the registration follows it the next time it starts. To undo it, clear every type in Settings and click **Use Pix for the selected types**, which removes all of the keys above. For any type where Pix was the default, Windows asks which app to use the next time you open one.

Don't register from a debug build: the settings page warns you when Pix is running from a `bin` folder, because double-clicked pictures would open that build.

## Launching from Win+R

Like CharPad, Pix registers itself under the per-user **App Paths** key every time it starts, so `pix` works in the Run box (Win+R), Start search and `start pix`:

```
HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\Pix.exe
    (Default) = <full path to Pix.exe>
```

The key is only rewritten when the path changes. Copies running from a folder named `bin` never register. To turn this off, comment out `AppRegistration.Register();` in `App.xaml.cs`. To remove it:

```powershell
Remove-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\App Paths\Pix.exe'
```

## Settings and data

| File | Contents |
|---|---|
| `%APPDATA%\Pix\settings.json` | Your folders, window positions, sort order, thumbnail size and the options in Settings |
| `%LOCALAPPDATA%\Pix\library.idx` | The photo index (paths, sizes, dates, dimensions). Safe to delete; Pix rebuilds it. |

Thumbnails aren't stored by Pix; they come from the Windows thumbnail cache.

Set the `PIX_DATA` environment variable to a folder to keep both files there instead, which is handy for trying Pix against a test library without touching your real settings.

## Project layout

| Path | Contents |
|---|---|
| `App.xaml(.cs)` | Startup: dark Fluent theme, App Paths registration, opening a file passed on the command line, unhandled-error dialog |
| `MainWindow.xaml(.cs)` | The gallery: sidebar, folders, search, sort, breadcrumbs, context menus, settings save/restore |
| `ViewerWindow.xaml(.cs)` | The viewer: loading and prefetching, bars, zoom controls, filmstrip, info panel, slideshow, full screen, keys |
| `SettingsWindow.xaml(.cs)` | Viewer options and file type registration |
| `Controls/PhotoGrid.cs` | The thumbnail grid: justified rows, sections, virtualized drawing, smooth scrolling, keyboard and mouse, drag out |
| `Controls/ZoomView.cs` | The zoomable image: pixel-exact 100%, zoom at the cursor, panning, fit, rotation |
| `Controls/FilmStrip.cs` | The viewer's filmstrip |
| `Helpers/PhotoLibrary.cs` | Scanning the folders, the index file and watching for changes |
| `Helpers/ThumbnailCache.cs` | Background thumbnail loading with a memory budget |
| `Helpers/ShellThumbnail.cs` | Thumbnails from the Windows thumbnail cache (`IShellItemImageFactory`) |
| `Helpers/ImageLoader.cs` | Full-size decoding, colour profiles and animated GIFs |
| `Helpers/ImageFormats.cs` | Lists the installed WIC decoders and their extensions |
| `Helpers/PhotoMetadata.cs` | EXIF: date taken, orientation, camera details |
| `Helpers/FileAssociations.cs` | Per-user file type registration |
| `Helpers/FileActions.cs` | Recycle Bin, File Explorer, Open with, clipboard |
| `Helpers/AppRegistration.cs` | App Paths self-registration |
| `Helpers/Settings.cs` | Saved settings |
| `Helpers/NaturalComparer.cs` | Natural name sorting |
| `Helpers/NativeMethods.cs` | Win32 and COM declarations |
| `Pacts/` | Small types: `PhotoItem`, `GridEntry`, `LoadedImage`, `ImageCodec`, `PhotoDetails` |
| `Themes/Pix.xaml` | Brushes and styles on top of WPF's Fluent theme |
