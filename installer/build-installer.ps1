# Build a full installer in an isolated staging directory. Never modify installed user data.
# On a developer PC: .\installer\build-installer.ps1
# Clean checkout / CI: .\installer\build-installer.ps1 -RestoreNativeTools
param([switch]$RestoreNativeTools)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path ([IO.Path]::GetTempPath()) ('mm-setup-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'MarqueeManager'
$apiInstaller = Join-Path $work 'APIExpose\installer'
$compiler = Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'
if (!(Test-Path $compiler)) {
    $command = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if (!$command) { throw 'Inno Setup 6 (ISCC.exe) is required.' }
    $compiler = $command.Source
}
function Assert-Exit([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed (exit $LASTEXITCODE)" }
}
try {
    New-Item -ItemType Directory -Force $stage, $apiInstaller | Out-Null
    foreach ($name in @('Resources','.installer','installer','README.md','LICENSE.md','config.template.ini','install-es-start-hook.bat','uninstall-es-start-hook.bat')) {
        Copy-Item -LiteralPath (Join-Path $root $name) -Destination $stage -Recurse -Force
    }
    # Use the known shared integration code, without cloning or shipping all of APIExpose.
    $apiCommit = 'e89c5a57c776c5eb564fe7fccf8a3b6a0eec10bb'
    foreach ($name in @('apiexpose-bootstrap.iss','retrobat-detect.iss')) {
        $local = Join-Path (Split-Path $root -Parent) "APIExpose\installer\$name"
        $dest = Join-Path $apiInstaller $name
        if (Test-Path $local) { Copy-Item -LiteralPath $local -Destination $dest }
        else { Invoke-WebRequest "https://raw.githubusercontent.com/Nelfe80/RetroBat-APIExpose/$apiCommit/installer/$name" -OutFile $dest }
    }
    $toolSource = Join-Path $root 'tools'
    if ($RestoreNativeTools) {
        # Last official full pack; only restore the native/runtime helper folders,
        # not its program, config.ini, old installer or other data.
        $archive = Join-Path $work 'native-2.10.1.7z'
        Invoke-WebRequest 'https://github.com/Nelfe80/RetroBat-Marquee-Manager/releases/download/v2.10.1/MarqueeManager-2.10.1-full.7z' -OutFile $archive
        $expectedHash = '3c22c5eecee9e537eb128eaa47e087b8a0a93b11a2100d65d0ed19ca6e3ca157'
        if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $expectedHash) { throw 'Native dependency archive SHA256 mismatch.' }
        $sevenZip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
        if (!(Test-Path $sevenZip)) { throw '7-Zip is required to restore the native tools.' }
        & $sevenZip x $archive "-o$work\dependencies" 'MarqueeManager\tools\*' -y -bso0 -bsp0
        Assert-Exit 'Restore native tools'
        $toolSource = Join-Path $work 'dependencies\MarqueeManager\tools'
    }
    New-Item -ItemType Directory -Force (Join-Path $stage 'tools') | Out-Null
    foreach ($name in @('dmd','zedmd','compositing')) {
        Copy-Item -LiteralPath (Join-Path $toolSource $name) -Destination (Join-Path $stage 'tools') -Recurse -Force
    }
    if (Test-Path (Join-Path $toolSource 'README.txt')) { Copy-Item (Join-Path $toolSource 'README.txt') (Join-Path $stage 'tools') }
    foreach ($file in @('dmd\dmdext.exe','dmd\DmdDevice64.dll','dmd\ini-template\DmdDevice.ini','zedmd\zedmd64.dll','zedmd\libserialport64.dll','zedmd\sockpp64.dll','compositing\gradient_black.png','compositing\gradient_white.png')) {
        if (!(Test-Path (Join-Path $stage "tools\$file"))) { throw "Missing runtime dependency: $file" }
    }
    # Identical single-file flags to build.bat and build-Setup.bat.
    $projects = @(
        @{ Path='src\RetroBatMarqueeManager\RetroBatMarqueeManager.csproj'; Exe='MarqueeManager.exe' },
        @{ Path='src\MarqueeManager.Setup\MarqueeManager.Setup.csproj'; Exe='MarqueeManagerSetup.exe' }
    )
    foreach ($project in $projects) {
        $publish = Join-Path $work $project.Exe.Replace('.exe','-publish')
        & dotnet publish (Join-Path $root $project.Path) -c Release -r win-x64 --self-contained false '-p:PublishSingleFile=true' '-p:PublishReadyToRun=true' '-p:IncludeNativeLibrariesForSelfExtract=true' -o $publish
        Assert-Exit "Publish $($project.Exe)"
        $exe = Join-Path $publish $project.Exe
        if (!(Test-Path $exe)) { throw "Missing $($project.Exe)" }
        $version = (Get-Item $exe).VersionInfo.ProductVersion -split '\+' | Select-Object -First 1
        $expectedVersion = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
        if ($version -ne $expectedVersion) { throw "Unexpected version of $($project.Exe): $version" }
        Copy-Item -LiteralPath $exe -Destination $stage
    }
    & $compiler /Qp (Join-Path $stage 'installer\MarqueeManager.iss')
    Assert-Exit 'Compile installer'
    $output = Join-Path $root 'dist'
    New-Item -ItemType Directory -Force $output | Out-Null
    Copy-Item -LiteralPath (Join-Path $stage 'dist\MarqueeManager-Setup.exe') -Destination $output -Force
    Get-FileHash (Join-Path $output 'MarqueeManager-Setup.exe') -Algorithm SHA256 | Format-List
} finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
