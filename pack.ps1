param([string]$SptRoot = 'D:\SPT5')
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build.ps1') -SptRoot $SptRoot -BuildOnly
$release = Join-Path $PSScriptRoot 'Release'
New-Item -ItemType Directory -Force -Path $release | Out-Null
$assets = Join-Path $PSScriptRoot 'Assets'
$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0/BodyCamera.dll'
$version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString(3)
$name = "BodyCamera-$version-SPT-5.0.1"
$sounds = @(Get-ChildItem (Join-Path $assets 'sounds') -Recurse -File -Filter '*.wav' | Sort-Object FullName)
if ($sounds.Count -ne 208 -or !(Test-Path -LiteralPath (Join-Path $assets 'icon.png'))) { throw 'Incomplete release assets.' }
$zip = Join-Path $release "$name.zip"
$stream = [IO.File]::Create($zip)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $prefix = 'BepInEx/plugins/BodyCamera/'
        function Add-PluginFile([string]$Path, [string]$Name) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $Path, $prefix + $Name) | Out-Null
        }
        Add-PluginFile $dll 'BodyCamera.dll'
        foreach ($file in 'README.md','CHANGELOG.md','LICENSE') {
            Add-PluginFile (Join-Path $PSScriptRoot $file) $file
        }
        $icon = Join-Path $assets 'icon.png'
        Add-PluginFile $icon 'icon.png'
        foreach ($wav in $sounds) {
            Add-PluginFile $wav.FullName ([IO.Path]::GetRelativePath($assets, $wav.FullName).Replace('\','/'))
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }
$source = Join-Path $release "$name-source.zip"
$files = Get-ChildItem -LiteralPath $PSScriptRoot -File -Force | Where-Object {
    $_.Extension -in '.cs','.csproj','.ps1','.md','.png','.wav' -or $_.Name -in 'LICENSE','.gitignore'
}
$sourceZip = [IO.Compression.ZipArchive]::new([IO.File]::Create($source), [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in @($files) + @($sounds) + @(Get-Item -LiteralPath $icon)) {
        $path = [IO.Path]::GetRelativePath($PSScriptRoot, $file.FullName).Replace('\','/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($sourceZip, $file.FullName, $path) | Out-Null
    }
} finally { $sourceZip.Dispose() }
$hashFile = Join-Path $release "$name-SHA256.txt"
Get-FileHash -LiteralPath $zip,$source -Algorithm SHA256 | ForEach-Object {
    $_.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($_.Path)
} | Set-Content -LiteralPath $hashFile -Encoding ascii
Get-Item -LiteralPath $zip,$source,$hashFile | Select-Object FullName,Length
