[CmdletBinding()]
param(
    [string] $Output = 'artifacts/gallery',
    [string] $Pages = 'editor-empty,editor,editor-caption,editor-profile,settings,settings-updates,settings-access,settings-dialog,neural,neural-results,tools,tools-progress,diagnostics,logs',
    [string] $Themes = 'dark,light,tarkov',
    [string] $Size = '1360x870',
    [double] $FontScale = 1,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$number = [Globalization.CultureInfo]::InvariantCulture

Push-Location -LiteralPath $root
try {
    $project = 'ShortsCreator.Wpf/ShortsCreator.Wpf.csproj'
    if (-not $NoBuild) {
        & dotnet build $project
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    & dotnet 'ShortsCreator.Wpf/bin/Debug/net10.0-windows/ShortsCreator.Wpf.dll' --gallery $destination `
        --pages $Pages --themes $Themes --size $Size --font-scale $FontScale.ToString($number)
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
