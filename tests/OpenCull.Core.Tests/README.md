# Core and desktop regression suite

This suite covers models, inventory, grouping, metadata codecs, SQLite persistence and migrations,
file-operation journals, companion handling, and Windows WPF workflows.

Run on Windows from the repository root:

```powershell
dotnet test tests/OpenCull.Core.Tests -c Release --artifacts-path .artifacts/verification
```

The solution intentionally keeps test projects separate from the application build.
The import, shortcut and standalone UI projects provide additional current-release checks.

Tests use generated images, fictional paths or disposable directories. File-removal
scenarios use temporary test trash or rejecting stubs, never the Windows Recycle Bin.
No real camera collection or Lightroom catalog is required.

WPF scenarios run on one background STA application with a fresh temporary profile
for each test, so recent projects, theme/layout preferences and draft state cannot
change the user's OpenCull profile. Shared keyboard bindings are restored between tests.
Failure-injection cleanup releases only the fixture editor after assertions; it does
not bypass the normal save/close flow in the behavior being tested.

Four-slot scenarios use explicit custom category definitions rather than assuming four
product defaults. Current defaults are tested separately. Desktop scenarios target the
current thumbnail editors, comparison menu, metadata copy menu, logarithmic zoom slider
and confirmation dialogs. Migration fixtures remove columns introduced after their
declared schema version before attempting an upgrade.

Rendered previews, test results and measurement reports are generated in build/test
output directories and remain ignored by Git. Logical-size audits do not qualify
physical mixed-DPI displays or all Windows configurations. Synthetic performance
scenarios are not measurements of real camera collections or physical storage failures.
