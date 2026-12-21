# Automated Windows smoke: clean install and reinstall over a configured cabinet.
# Does not start RetroBat or MarqueeManager and does not touch any real installation.
param([string]$Installer = (Join-Path (Split-Path $PSScriptRoot -Parent) 'dist\MarqueeManager-Setup.exe'))
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('mm-smoke-' + [Guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'plugins\MarqueeManager'
$api = Join-Path $root 'plugins\APIExpose'
$hook = Join-Path $root 'emulationstation\.emulationstation\scripts\start\MarqueeManager-start.bat'
function Install([string]$phase) {
    $log = Join-Path $root "$phase.log"
    $p = Start-Process -FilePath $Installer -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/TASKS=eshook',"/DIR=`"$app`"","/LOG=`"$log`"") -PassThru -Wait
    if ($p.ExitCode -ne 0) { Get-Content $log -Tail 40; throw "$phase installer failed: $($p.ExitCode)" }
}
try {
    New-Item -ItemType Directory -Force $api | Out-Null
    # Marker files only; no actual emulator/API process is launched.
    New-Item -ItemType File -Path (Join-Path $root 'retrobat.exe'), (Join-Path $api 'RetroBat.Api.exe') | Out-Null
    Install 'fresh'
    foreach ($file in @('MarqueeManager.exe','MarqueeManagerSetup.exe','config.ini','tools\dmd\dmdext.exe','tools\dmd\DmdDevice.ini','tools\dmd\DmdDevice64.dll','tools\zedmd\zedmd64.dll','Resources\lighting\bulbs.xml')) {
        if (!(Test-Path (Join-Path $app $file))) { throw "Fresh install missing $file" }
    }
    if (!(Test-Path $hook)) { throw 'ES hook was not installed.' }
    $version = ([xml](Get-Content (Join-Path $PSScriptRoot '..\Directory.Build.props') -Raw)).Project.PropertyGroup.Version
    foreach ($binary in @($Installer, (Join-Path $app 'MarqueeManager.exe'), (Join-Path $app 'MarqueeManagerSetup.exe'))) {
        $info = (Get-Item -LiteralPath $binary).VersionInfo
        if ("$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)" -ne $version) { throw "Version mismatch: $binary" }
    }
    $freshConfig = Get-Content -LiteralPath (Join-Path $app 'config.ini') -Raw
    foreach ($section in @('DMD','DMDAttract')) {
        if ($freshConfig -notmatch "(?im)^\[$section\]\s*Enabled=false\s*$") { throw "Fresh $section must start disabled." }
    }
    # Preserve real per-machine locations, and ensure the hook does not alter APIExpose.
    $scripts = Join-Path $root 'emulationstation\.emulationstation\scripts'
    $marker = Join-Path $scripts 'MarqueeManager.attract'
    & (Join-Path $scripts 'screensaver-start\MarqueeManager-attract-start.bat')
    if (!(Test-Path $marker)) { throw 'Attract hook did not start.' }
    & (Join-Path $scripts 'screensaver-stop\MarqueeManager-attract-stop.bat')
    if (Test-Path $marker) { throw 'Attract hook did not stop.' }
    $protected = @('media\marquees\user\ps3\Game.II [BLES01047].png','media\marquees\user\psvita\Game.png','media\dmd\attract\test.gif','config.ini','state\surfaces.json','media\dmd\user\mame\test.gif','media\dmds\user\mame\legacy.gif','overrides\lighting\test.json','tools\dmd\DmdDevice.ini','Resources\lighting\bulbs.xml')
    $hashes = @{}
    foreach ($file in $protected) {
        $path = Join-Path $app $file
        New-Item -ItemType Directory -Force (Split-Path $path -Parent) | Out-Null
        $value = switch ($file) {
            'config.ini' { "[Settings]`r`nConfigVersion=2`r`nCustomKey=keep`r`n[Screens]`r`nMarqueeScreen=1`r`n[DMD]`r`nEnabled=true`r`nModel=zedmd`r`nZeDmdPort=COM6`r`nActiveSystemsDMD=vpinball" }
            'state\surfaces.json' { '{"surfaces":[{"id":"marquee","screens":[1]}]}' }
            'tools\dmd\DmdDevice.ini' { "[zedmd]`r`nenabled=true`r`nport=COM6" }
            default { "existing-user-data-$file" }
        }
        Set-Content -LiteralPath $path -Value $value
        $hashes[$file] = (Get-FileHash -LiteralPath $path).Hash
    }
    Install 'upgrade'
    foreach ($file in $protected) {
        $path = Join-Path $app $file
        if (!(Test-Path -LiteralPath $path) -or (Get-FileHash -LiteralPath $path).Hash -ne $hashes[$file]) { throw "Upgrade changed $file" }
    }
    if (!(Test-Path $hook)) { throw 'Upgrade lost ES hook.' }
    if ((Get-Item (Join-Path $api 'RetroBat.Api.exe')).Length -ne 0) { throw 'APIExpose was modified.' }
    foreach ($action in @('start','stop')) {
        if (!(Test-Path -LiteralPath (Join-Path $scripts "screensaver-$action\MarqueeManager-attract-$action.bat"))) { throw "Upgrade lost screensaver-$action" }
    }
    Write-Host "PASS: $version, fresh install, hooks, DMD runtime, upgrade: $($protected.Count) protected files unchanged."
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
