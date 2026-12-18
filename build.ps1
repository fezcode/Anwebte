<#
.SYNOPSIS
  Run the tests, then publish ANWEBTE as a self-contained build into dist/win-x64.

.EXAMPLE
  .\build.ps1
  .\build.ps1 -SkipTests
#>
param(
  [ValidateSet('win-x64')]
  [string] $Rid    = 'win-x64',
  [string] $Config = 'Release',
  [switch] $SkipTests
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not $SkipTests) {
    Write-Host "Running tests..." -ForegroundColor Cyan
    dotnet test (Join-Path $PSScriptRoot "Anwebte.slnx") -c $Config --nologo
    if ($LASTEXITCODE -ne 0) {
        Write-Host "Tests failed - not publishing." -ForegroundColor Red
        exit $LASTEXITCODE
    }
}

$distRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'dist'))
$pubDir = [System.IO.Path]::GetFullPath((Join-Path $distRoot $Rid))
foreach ($path in @($distRoot, $pubDir)) {
    if ((Test-Path -LiteralPath $path) -and
        ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing to publish through a linked output directory: $path"
    }
}

# Publish cannot overwrite a running exe; it fails part-way and leaves a stale binary
# behind that looks like a successful build. Stop only copies running from this payload.
$outputPrefix = $pubDir + [System.IO.Path]::DirectorySeparatorChar
$running = @(Get-Process -Name Anwebte -ErrorAction SilentlyContinue | Where-Object {
    $_.Path -and [System.IO.Path]::GetFullPath($_.Path).StartsWith($outputPrefix, [StringComparison]::OrdinalIgnoreCase)
})
if ($running) {
    Write-Host "Stopping $($running.Count) ANWEBTE instance(s) running from $pubDir..." -ForegroundColor Yellow
    $running | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}
if (Test-Path -LiteralPath $pubDir) {
    Write-Host "Clearing $pubDir ..." -ForegroundColor Cyan
    Remove-Item -LiteralPath $pubDir -Recurse -Force
}

# A normal folder of assemblies rather than one packed exe: a single-file build unpacks
# itself to a temp directory on every cold start, and the installer copies a folder anyway.
Write-Host "`nPublishing ANWEBTE for $Rid ($Config)..." -ForegroundColor Cyan
dotnet publish (Join-Path $PSScriptRoot "src\Anwebte.App\Anwebte.App.csproj") -c $Config -r $Rid --self-contained `
    -p:PublishSingleFile=false -p:DebugType=embedded -o $pubDir --nologo | Write-Host
if ($LASTEXITCODE -ne 0) {
    Write-Host "PUBLISH FAILED - the binary in $pubDir is STALE." -ForegroundColor Red
    exit $LASTEXITCODE
}

# The command line (anwebte-cli.exe) goes beside Anwebte.exe; both share the same runtime files.
# Its name must differ from the app's in more than case: Windows file names ignore case.
Write-Host "`nPublishing the anwebte command line..." -ForegroundColor Cyan
dotnet publish (Join-Path $PSScriptRoot "src\Anwebte.Cli\Anwebte.Cli.csproj") -c $Config -r $Rid --self-contained `
    -p:PublishSingleFile=false -p:DebugType=embedded -o $pubDir --nologo | Write-Host
if ($LASTEXITCODE -ne 0) {
    Write-Host "PUBLISH FAILED (command line) - the binaries in $pubDir are STALE." -ForegroundColor Red
    exit $LASTEXITCODE
}
if (-not (Test-Path (Join-Path $pubDir 'anwebte-cli.exe'))) { throw "Publish reported success but anwebte-cli.exe is missing." }
$appDeps = Join-Path $pubDir 'Anwebte.deps.json'
if (-not (Test-Path $appDeps) -or -not (Select-String -Path $appDeps -Pattern '"Avalonia/' -Quiet)) {
    throw "Anwebte.deps.json no longer describes the desktop app: the command line overwrote it."
}

$exe = Join-Path $pubDir 'Anwebte.exe'
if (-not (Test-Path $exe)) { throw "Publish reported success but $exe is missing." }
$files = Get-ChildItem $pubDir -Recurse -File
Write-Host "Done. Output: $pubDir" -ForegroundColor Green
Write-Host ("  payload: {0} files, {1} MB total" -f $files.Count, [math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB, 1))
