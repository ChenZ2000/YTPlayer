#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [Parameter(Mandatory)]
    [string]$DestinationPath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$output = Join-Path $root "bin\$Configuration"
$archive = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($DestinationPath)
if ([IO.Path]::GetExtension($archive) -ne '.zip') { throw 'Specify a ZIP destination.' }

# A developer may have run the player in bin. Take only this x64 build's
# outputs, never a recursive copy of the installation or of libs.
$files = @{}
foreach ($list in @(
    "obj\x64\$Configuration\YTPlayer.csproj.FileListAbsolute.txt"
    "Launcher\obj\x64\$Configuration\YTPlayer.Launcher.csproj.FileListAbsolute.txt"
)) {
    foreach ($entry in Get-Content -LiteralPath (Join-Path $root $list) -Encoding utf8) {
        $file = [IO.Path]::GetFullPath($entry)
        $name = [IO.Path]::GetRelativePath($output, $file).Replace('\', '/')
        if ($name -eq 'YTPlayer.exe' -or
            $name -match '^libs/[^/]+\.(dll|pdb)$' -or
            $name -match '^libs/YTPlayer(\.Updater)?\.exe\.config$' -or
            $name -match '^libs/YTPlayer\.(App|Updater)\.exe$' -or
            $name -match '^libs/YTPlayer\.App\.(runtimeconfig|deps)\.json$' -or
            $name -eq 'libs/updater/Newtonsoft.Json.dll') {
            if (![IO.File]::Exists($file)) { throw "Missing build output: $name" }
            $files[$name] = $file
        }
    }
}

foreach ($name in @(
    'YTPlayer.exe', 'libs/YTPlayer.exe.config', 'libs/YTPlayer.pdb',
    'libs/YTPlayer.App.exe', 'libs/YTPlayer.App.dll', 'libs/YTPlayer.App.deps.json', 'libs/YTPlayer.App.runtimeconfig.json',
    'libs/YTPlayer.Updater.exe', 'libs/YTPlayer.Updater.exe.config', 'libs/updater/Newtonsoft.Json.dll',
    'libs/Newtonsoft.Json.dll', 'libs/ClearScriptV8.win-x64.dll', 'libs/WebView2Loader.dll',
    'libs/bass.dll', 'libs/bassflac.dll', 'libs/nvdaControllerClient64.dll', 'libs/BoyCtrl.dll'
)) {
    if (!$files.ContainsKey($name)) { throw "Incomplete portable build: $name" }
}

$zip = [IO.Compression.ZipFile]::Open($archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $files.Keys | Sort-Object) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $files[$name], $name)
    }
}
finally {
    $zip.Dispose()
}
Write-Host "Packaged $($files.Count) files in $archive"
