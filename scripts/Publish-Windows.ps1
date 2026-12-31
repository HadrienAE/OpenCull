param([string]$OutputRoot)
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if ([string]::IsNullOrWhiteSpace($OutputRoot)) { $OutputRoot = Join-Path $repositoryRoot '.artifacts/releases' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$properties = [xml][IO.File]::ReadAllText((Join-Path $repositoryRoot 'Directory.Build.props'))
$version = [string]$properties.Project.PropertyGroup.Version
$releaseFolder = Join-Path $OutputRoot ("OpenCull-$version-win-x64-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
$applicationFolder = Join-Path $releaseFolder 'OpenCull'
New-Item -ItemType Directory -Path $applicationFolder -Force | Out-Null
Push-Location $repositoryRoot
try {
    & dotnet publish src/OpenCull.App/OpenCull.App.csproj -p:PublishProfile=WindowsPortable -p:DebugType=None -p:DebugSymbols=false --artifacts-path .artifacts/publish-build -o $applicationFolder
    if ($LASTEXITCODE -ne 0) { throw 'Publishing failed; no release archive was created.' }
    if (Get-ChildItem -LiteralPath $applicationFolder -Recurse -File -Filter '*.pdb') {
        throw 'Debug symbols found in portable output; no release archive was created.'
    }
    foreach ($required in @('OpenCull.exe', 'OpenCull.dll', 'coreclr.dll', 'PresentationFramework.dll', 'e_sqlite3.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $applicationFolder $required))) { throw "Missing published dependency: $required" }
    }
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'scripts/Portable-README.txt') -Destination (Join-Path $applicationFolder 'README.txt')
    $manifest = [ordered]@{
        Version = $version; RuntimeIdentifier = 'win-x64'; SelfContained = $true
        GitCommit = (& git rev-parse HEAD).Trim(); WorkingTreeDirty = [bool](& git status --porcelain); Sdk = (& dotnet --version).Trim()
        CreatedUtc = [DateTime]::UtcNow.ToString('o'); Files = @()
    }
    $manifest.Files = @(Get-ChildItem -LiteralPath $applicationFolder -File -Recurse | Sort-Object FullName | ForEach-Object {
        [ordered]@{ Path = $_.FullName.Substring($applicationFolder.Length + 1); Bytes = $_.Length; Sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    [IO.File]::WriteAllText((Join-Path $applicationFolder 'manifest.json'), ($manifest | ConvertTo-Json -Depth 5), (New-Object Text.UTF8Encoding($false)))
    $smoke = Start-Process -FilePath (Join-Path $applicationFolder 'OpenCull.exe') -ArgumentList '--smoke-test' -WorkingDirectory $applicationFolder -WindowStyle Hidden -PassThru
    if (-not $smoke.WaitForExit(30000)) { $smoke.Kill(); throw 'Published application smoke test timed out' }
    if ($smoke.ExitCode -ne 0) { throw "Published application smoke test failed: $($smoke.ExitCode)" }
    $archive = Join-Path $releaseFolder "OpenCull-$version-win-x64.zip"
    Compress-Archive -LiteralPath $applicationFolder -DestinationPath $archive -CompressionLevel Optimal
    $checksum = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
    [IO.File]::WriteAllText($archive + '.sha256', "$checksum  $([IO.Path]::GetFileName($archive))`n")
    Write-Output "Release archive: $archive"
    Write-Output "SHA256: $checksum"
} finally { Pop-Location }
