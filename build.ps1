param(
    [string]$SptRoot = 'D:\SPT5',
    [switch]$BuildOnly
)
$ErrorActionPreference = 'Stop'
$SptRoot = (Resolve-Path -LiteralPath $SptRoot).Path
if (!(Test-Path -LiteralPath (Join-Path $SptRoot 'BepInEx\interop\Assembly-CSharp.dll'))) {
    throw 'Missing SPT interop libraries. Run SPT 5.0.1 once to generate them.'
}
dotnet build (Join-Path $PSScriptRoot 'BodyCamera.csproj') -c Release "-p:SptRoot=$SptRoot" -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
$dll = Join-Path $PSScriptRoot 'bin\Release\net10.0\BodyCamera.dll'
& (Join-Path $PSScriptRoot 'Verify.ps1') -SptRoot $SptRoot -Dll $dll
if ($BuildOnly) { return }
if (Get-Process -Name EscapeFromTarkov -ErrorAction SilentlyContinue) { throw 'Close EscapeFromTarkov first.' }
$dir = Join-Path $SptRoot 'BepInEx\plugins\BodyCamera'
$config = Join-Path $SptRoot 'BepInEx\config'
if (Test-Path -LiteralPath $dir) {
    $backupDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'Backups'
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
    $backup = Join-Path $backupDir ("BodyCamera-" + (Get-Date -Format 'yyyyMMdd-HHmmssfff') + '.zip')
    $archive = [IO.Compression.ZipFile]::Open($backup, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = @(Get-ChildItem -LiteralPath $dir -File -Recurse)
        $files += @(Get-ChildItem -LiteralPath $config -Filter 'BodyCamera*.cfg' -File -ErrorAction SilentlyContinue)
        foreach ($file in $files) {
            $entry = [IO.Path]::GetRelativePath($SptRoot, $file.FullName).Replace('\','/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry) | Out-Null
        }
    } finally { $archive.Dispose() }
    Write-Output "Backup $backup"
}
New-Item -ItemType Directory -Force -Path $dir | Out-Null
Copy-Item -LiteralPath $dll -Destination $dir -Force
foreach ($file in 'README.md','CHANGELOG.md','LICENSE') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $dir -Force
}
foreach ($asset in 'icon.png','sounds') {
    $target = Join-Path $dir $asset
    if (!(Test-Path -LiteralPath $target)) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Assets/$asset") -Destination $dir -Recurse
    }
}
Write-Output "Installed $dir\BodyCamera.dll"
