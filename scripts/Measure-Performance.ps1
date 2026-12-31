param([ValidateRange(1, 10)][int]$Repetitions = 3)
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$reportFolder = Join-Path $repositoryRoot ('.artifacts/benchmarks/run-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $reportFolder -Force | Out-Null
Push-Location $repositoryRoot
try {
    & dotnet build tests/OpenCull.Core.Tests -c Release --artifacts-path .artifacts/verification
    if ($LASTEXITCODE -ne 0) { throw 'Benchmark build failed' }
    foreach ($scenario in @(@{ Name = 'catalog'; Filter = 'Category=Scalability'; Report = 'large-project.json' }, @{ Name = 'pipeline'; Filter = 'Category=PhotoBenchmark'; Report = 'photo-pipeline.json' })) {
        for ($index = 1; $index -le $Repetitions; $index++) {
            & dotnet test tests/OpenCull.Core.Tests -c Release --artifacts-path .artifacts/verification --no-build --filter $scenario.Filter
            if ($LASTEXITCODE -ne 0) { throw 'Benchmark verification failed' }
            Copy-Item -LiteralPath (Join-Path $repositoryRoot ('.artifacts/verification/bin/OpenCull.Core.Tests/release/Performance/' + $scenario.Report)) -Destination (Join-Path $reportFolder ($scenario.Name + '-' + $index + '.json'))
        }
    }
    $hardware = [ordered]@{ Cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1 -ExpandProperty Name); RamBytes = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory;
        Sdk = (& dotnet --version).Trim(); GitCommit = (& git rev-parse HEAD).Trim(); WorkingTreeDirty = [bool](& git status --porcelain); Repetitions = $Repetitions;
        CachePolicy = 'New test process per repetition; operating-system filesystem cache is not flushed.' }
    [IO.File]::WriteAllText((Join-Path $reportFolder 'environment.json'), ($hardware | ConvertTo-Json -Depth 3))
    Write-Output "Benchmark reports: $reportFolder"
} finally { Pop-Location }
