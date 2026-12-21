# Windows fallback for the same installer checks as GitHub Actions.
# Run from a clean checkout with .NET 8 SDK, 7-Zip and Inno Setup 6.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    dotnet build RetroBatMarqueeManager.sln -c Release
    if ($LASTEXITCODE) { throw 'Build failed' }
    foreach ($project in @('MarqueeManager.Tests','MarqueeManager.Characterization.Tests')) {
        dotnet test "tests\$project\$project.csproj" -c Release
        if ($LASTEXITCODE) { throw "Tests failed: $project" }
    }
    & "$PSScriptRoot\build-installer.ps1" -RestoreNativeTools
    & "$PSScriptRoot\test-installer.ps1"
    $exe = Get-Item -LiteralPath 'dist\MarqueeManager-Setup.exe'
    $hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
    Set-Content -LiteralPath ($exe.FullName + '.sha256') -Value "$hash  $($exe.Name)" -Encoding ascii
    Write-Host "Verified $($exe.FullName) ($hash)"
} finally {
    Pop-Location
}
