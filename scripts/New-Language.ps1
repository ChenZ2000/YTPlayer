#requires -Version 7.0
using namespace Microsoft.CodeAnalysis.CSharp
using namespace Microsoft.CodeAnalysis.CSharp.Syntax
<#
.SYNOPSIS
Create a UTF-8 translation catalog with the English source messages as editable values.
.EXAMPLE
pwsh ./scripts/New-Language.ps1 -Locale fr-FR -Name Français
.EXAMPLE
pwsh ./scripts/New-Language.ps1 -Locale zh-CN -Check
#>
[CmdletBinding(DefaultParameterSetName = 'Create')]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z]{2,8}(-[A-Za-z0-9]{1,8})*$')][string]$Locale,
    [Parameter(Mandatory, ParameterSetName = 'Create')][ValidateNotNullOrEmpty()][string]$Name,
    [Parameter(Mandatory, ParameterSetName = 'Check')][switch]$Check
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$directory = Join-Path $root 'Languages'
$tag = [Globalization.CultureInfo]::GetCultureInfo($Locale).Name
if ($tag -eq 'en-US' -or -not $tag -or (-not $Check -and -not $Name.Trim())) {
    throw 'Choose a target culture other than the English source language and provide its display name.'
}
$path = Join-Path $directory "$tag.json"

# Read only the three applications' source files. Never depend on a translation
# or scan local build outputs, test fixtures or ignored files for message IDs.
$files = foreach ($project in 'YTPlayer.csproj', 'Launcher/YTPlayer.Launcher.csproj', 'Updater/YTPlayer.Updater.csproj') {
    $projectPath = Join-Path $root $project
    $xml = [xml](Get-Content -LiteralPath $projectPath -Encoding utf8 -Raw)
    foreach ($node in $xml.SelectNodes("//*[local-name()='Compile'][@Include]")) {
        if ($node.Include -like '*.g.cs') { continue }
        (Resolve-Path -LiteralPath (Join-Path (Split-Path -Parent $projectPath) $node.Include)).Path
    }
}

# PowerShell 7 ships Roslyn. Parse C# syntax, including expressions nested in
# interpolations, without loading a player assembly or installing a package.
function Get-EnglishMessage([ExpressionSyntax]$Expression) {
    if ($Expression -is [LiteralExpressionSyntax] -and $Expression.Token.Value -is [string]) {
        return $Expression.Token.ValueText
    }
    if ($Expression -isnot [InterpolatedStringExpressionSyntax]) {
        throw "Use a literal English message at $($Expression.GetLocation().GetLineSpan())."
    }
    $value = ''
    $index = 0
    foreach ($part in $Expression.Contents) {
        if ($part -is [InterpolatedStringTextSyntax]) {
            $value += $part.TextToken.ValueText
        } else {
            $value += '{' + $index++
            if ($part.AlignmentClause) { $value += ',' + $part.AlignmentClause.Value }
            if ($part.FormatClause) { $value += ':' + $part.FormatClause.FormatStringToken.ValueText }
            $value += '}'
        }
    }
    return $value
}

$strings = [Collections.Generic.SortedDictionary[string,string]]::new([StringComparer]::Ordinal)
foreach ($file in ($files | Sort-Object -Unique)) {
    $source = [IO.File]::ReadAllText($file, [Text.UTF8Encoding]::new($false, $true))
    if (-not $source.Contains('L.')) { continue }
    foreach ($defines in 'NET,NET10_0_OR_GREATER', 'NET,NET10_0_OR_GREATER,DEBUG', 'NET48,NETFRAMEWORK', 'NET48,NETFRAMEWORK,DEBUG') {
        $options = [CSharpParseOptions]::Default.WithPreprocessorSymbols($defines.Split(','))
        $tree = [CSharpSyntaxTree]::ParseText($source, $options, $file)
        foreach ($node in $tree.GetRoot().DescendantNodes()) {
            if ($node -isnot [InvocationExpressionSyntax] -or $node.Expression.ToString() -cnotin 'L.T', 'L.F') { continue }
            $arguments = $node.ArgumentList.Arguments
            $english = Get-EnglishMessage $arguments[0].Expression
            $id = if ($arguments.Count -eq 1) { $english } else {
                '[' + (Get-EnglishMessage $arguments[1].Expression) + '] ' + $english
            }
            if ($strings.ContainsKey($id) -and $strings[$id] -cne $english) { throw "Conflicting source messages for $id" }
            $strings[$id] = $english
        }
        if (-not $source.Contains('#if')) { break }
    }
}

if (-not $strings.Count) { throw 'No English messages found.' }
if ($Check) {
    $existing = Get-Content -LiteralPath $path -Encoding utf8 -Raw | ConvertFrom-Json -AsHashtable
    $missing = @($strings.Keys | Where-Object { [string]::IsNullOrWhiteSpace($existing.strings[$_]) })
    $unused = @($existing.strings.Keys | Where-Object { -not $strings.ContainsKey($_) })
    if ($missing.Count -or $unused.Count) {
        $missing | ForEach-Object { Write-Output "Missing  $_" }
        $unused | ForEach-Object { Write-Output "Unused   $_" }
        throw "$($missing.Count) missing or empty messages and $($unused.Count) unused messages in $tag."
    }
    Write-Output "All $($strings.Count) English source messages are covered by $tag."
    return
}

$catalog = [ordered]@{ locale = $tag; name = $Name.Trim(); strings = $strings }
$json = ConvertTo-Json -InputObject $catalog -Depth 4
$file = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try {
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes($json + [Environment]::NewLine)
    $file.Write($bytes, 0, $bytes.Length)
}
finally {
    $file.Dispose()
}
Write-Output "Created $path with $($strings.Count) English messages."
