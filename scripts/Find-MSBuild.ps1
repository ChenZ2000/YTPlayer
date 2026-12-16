# Resolve the Visual Studio MSBuild shared by builds and local test tools.
# vswhere also covers custom installation paths and standalone Build Tools.
$installerRoot = [Environment]::GetFolderPath('ProgramFilesX86')
if ($installerRoot) {
    $vswhere = Join-Path $installerRoot 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere -PathType Leaf) {
        $found = & $vswhere -latest -products '*' -prerelease -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null |
            Where-Object { [IO.File]::Exists($_) } | Select-Object -First 1
        if ($found) { return $found }
    }
}

$command = Get-Command MSBuild.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
if ($command) { return $command.Source }

# Retain the fallback for Visual Studio on secondary drives without assuming
# a particular drive letter, version or edition. Search fixed drives only.
$roots = @(
    [Environment]::GetFolderPath('ProgramFiles')
    $installerRoot
    foreach ($drive in [IO.DriveInfo]::GetDrives()) {
        if ($drive.DriveType -eq [IO.DriveType]::Fixed) {
            [IO.Path]::Combine($drive.Name, 'Program Files')
        }
    }
)
$candidates = foreach ($root in ($roots | Where-Object { $_ } | Select-Object -Unique)) {
    $pattern = Join-Path $root 'Microsoft Visual Studio\*\*\MSBuild\Current\Bin\MSBuild.exe'
    Get-Item -Path $pattern -ErrorAction SilentlyContinue
}
$candidates | Sort-Object { $_.VersionInfo.FileVersionRaw } -Descending | Select-Object -First 1 -ExpandProperty FullName
