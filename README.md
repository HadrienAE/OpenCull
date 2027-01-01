<img src="src/OpenCull.App/Assets/OpenCull.png" alt="" width="64" align="left" />

# OpenCull

**OpenCull helps you sort through hundreds or thousands of photos on Windows and bring only your best shots into your photo editor.**

## Key features

- **Custom categories** — Name each category, choose its destination, and define what happens to the JPEG, the RAW file, or both at export. Assign a category with one keystroke.
- **Automatic grouping** — Choose how similar photos need to be for OpenCull to group them, then merge or split groups as needed.
- **Photo comparison** — Compare two shots side by side or switch between them at the same zoom. Keep a reference in view while you work through a group.
- **Star ratings and filters** — Combine ratings and categories with filters for camera, lens, or capture date to narrow down your selection.
- **Batch export** — Preview which files will be copied, moved, or sent to the Recycle Bin before applying your decisions in one batch.

Available in English, French, and Simplified Chinese.

![OpenCull photo library with a large preview and rating controls](assets/screenshots/library.png)

## Install on Windows x64

1. Get the portable Windows x64 ZIP from [Releases](https://github.com/HadrienAE/OpenCull/releases).
2. Extract the entire ZIP into a local folder.
3. Run **OpenCull.exe**. Keep the extracted files together.

The portable build includes .NET and runs without administrator rights. To update, close OpenCull and extract the new version into a separate folder.

To change the language, open **Options → Preferences → General → Interface language**, save your choice, and restart OpenCull.

## Try it on a shoot

### Create your first project

1. Choose **File → New project…** and drop your photo folders into the wizard. Import leaves the originals untouched.
2. If you shoot JPEG + RAW, OpenCull pairs files such as `IMG_0421.JPG` and `IMG_0421.NEF` in the same folder. Choose **All formats · Include unpaired files** if you also want to review unpaired files.
3. Click **Next**, set destinations for categories that copy or move files, choose a grouping level, and click **Create**.

Starting with a temporary project? Press **Ctrl+S** to save an `.ocproj` file. OpenCull autosaves subsequent changes.

### Choose your favorite from a burst

Open a group and choose **Compare group**. Use **←** and **→** to browse candidates while the reference stays in place. Zoom in to compare details, then press **Space** to fit the image again.

![Side-by-side comparison in OpenCull](assets/screenshots/comparison.png)

### Export your favorites

Press **Ctrl+5** to give a photo five stars. Filter by five stars to review your picks, then assign an export category to the ones you want to keep.

**Categories determine file actions.** Open **Export** and review the full plan, including any files marked for removal. Enable **Keep originals** if you want to copy your picks and leave the source files in place.

With **Keep originals** off, OpenCull moves unchanged files directly on the same volume. Transfers between drives and files that need updated ratings require space for a verified copy. Export checks available space before starting.

## Development

Use **Windows x64** and the **.NET 10 SDK** specified in [global.json](global.json). From the repository root, build and run the WPF app with PowerShell.

```powershell
dotnet build OpenCull.slnx -c Release
dotnet run --project src/OpenCull.App -c Release
```

| Project | Where to make changes |
| --- | --- |
| `OpenCull.App` | WPF views, commands, shortcuts, and preferences |
| `OpenCull.Core` | Pairing, grouping, rating rules, export planning, and [translation catalogs](src/OpenCull.Core/Languages) |
| `OpenCull.Imaging` | Image decoding, previews, and metadata |
| `OpenCull.Persistence` | SQLite project storage, migrations, and user settings |

### Run the tests

The test projects are separate from the solution. Run the UI harness in an interactive Windows session. Use disposable fixtures for file operations.

```powershell
dotnet test tests/OpenCull.Core.Tests
dotnet test tests/OpenCull.Import.Tests
dotnet test tests/OpenCull.Shortcut.Tests
dotnet run --project tests/OpenCull.Ui.Tests
```

Run `./scripts/Publish-Windows.ps1` to build a portable ZIP under `.artifacts/releases/`.
