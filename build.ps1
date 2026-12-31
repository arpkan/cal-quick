param(
    [ValidateSet("arm64", "x64", "all")]
    [string]$Arch = "all"
)

$ErrorActionPreference = "Stop"

$dotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    $dotnet = "dotnet"
}

$targets = switch ($Arch) {
    "arm64" { @("win-arm64") }
    "x64"   { @("win-x64") }
    "all"   { @("win-arm64", "win-x64") }
}

$csproj = Join-Path $PSScriptRoot "CalQuick.csproj"
$distDir = Join-Path $PSScriptRoot "dist"
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

foreach ($rid in $targets) {
    Write-Host "Publishing native $rid CalQuick.exe using $dotnet ..."
    $publishDir = Join-Path $PSScriptRoot "bin\publish-$rid"

    & $dotnet publish $csproj `
        -c Release `
        -r $rid `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -o $publishDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish ($rid) failed with exit code $LASTEXITCODE"
    }

    $builtExe = Join-Path $publishDir "CalQuick.exe"
    $distExe = Join-Path $distDir "CalQuick-$rid.exe"
    Copy-Item $builtExe $distExe -Force
    Write-Host "Built standalone executable: $distExe"

    $hostRid = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "win-arm64" } else { "win-x64" }
    if ($rid -eq $hostRid) {
        $localExe = Join-Path $PSScriptRoot "CalQuick.exe"
        Copy-Item $builtExe $localExe -Force
        Write-Host "Updated local executable:    $localExe"
    }
}

# Build PopDeck native plugin module (CalQuick.PopDeck.dll)
$moduleProj = Join-Path $PSScriptRoot "CalQuick.Module.csproj"
if (Test-Path $moduleProj) {
    Write-Host "Building PopDeck module CalQuick.PopDeck.dll ..."
    $modOut = Join-Path $PSScriptRoot "bin\module-release"
    & $dotnet build $moduleProj -c Release -o $modOut
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build (CalQuick.Module) failed with exit code $LASTEXITCODE"
    }
    $builtMod = Join-Path $modOut "CalQuick.PopDeck.dll"
    $distMod = Join-Path $distDir "CalQuick.PopDeck.dll"
    Copy-Item $builtMod $distMod -Force
    Write-Host "Built PopDeck module:       $distMod"
}
