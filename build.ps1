param(
    [string]$Registry = '',
    [switch]$Web,
    [switch]$Api,
    [switch]$Playwright,
    [switch]$App,
    # Use only for a registry that is explicitly served over plain HTTP.
    [switch]$RegistryHttp
)

& (Join-Path $PSScriptRoot 'tools/build-images/build.ps1') @PSBoundParameters
