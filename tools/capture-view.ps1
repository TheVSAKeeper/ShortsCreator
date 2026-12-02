[CmdletBinding()]
param(
    [string] $Output = 'artifacts/gallery',
    [string] $Pages = '',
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
    $galleryArgs = @('--gallery', $destination, '--themes', $Themes, '--size', $Size, '--font-scale', $FontScale.ToString($number))
    if ($Pages) { $galleryArgs += @('--pages', $Pages) }
    & dotnet 'ShortsCreator.Wpf/bin/Debug/net10.0-windows/ShortsCreator.Wpf.dll' @galleryArgs
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
