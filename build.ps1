$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "Cannot find the built-in C# compiler: $csc" }
$python = 'D:\Program Files\Python38\python.exe'
if (-not (Test-Path -LiteralPath $python)) { $python = 'python' }
$build = Join-Path $root 'build'
$dist = Join-Path $root 'dist'
$live = 'E:\WuWa Switch'
New-Item -ItemType Directory -Path $build, $dist -Force | Out-Null

$processNames = @(
    'WuWa Switch', 'WuWaSwitch', 'WuWaCli', 'WuWaSwitch.Tests',
    'Wuthering Waves', 'Client-Win64-Shipping', 'KRSDKExternal', 'KRWebClient', 'KRWebRender',
    'launcher', 'launcher_main', 'launcher_updater', 'KRInstallExternal', 'KRLauncherUpdater', 'uninst'
)
function Stop-AllRelatedProcesses {
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        $alive = Get-Process -Name $processNames -ErrorAction SilentlyContinue
        if (-not $alive) { return }
        foreach ($p in $alive) {
            try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
        Start-Sleep -Milliseconds 500
    }
}

Push-Location $root
try {
    Stop-AllRelatedProcesses

    # Bump patch version by 0.0.1 whenever source assets changed since the last build.
    $stamp = Join-Path $root '.build-stamp'
    $sourceFiles = @()
    $sourceFiles += Get-ChildItem -LiteralPath (Join-Path $root 'src') -File | Where-Object { $_.Name -ne 'AssemblyInfo.cs' }
    $sourceFiles += Get-ChildItem -LiteralPath (Join-Path $root 'assets') -File | Where-Object { $_.Name -in @('wuwa-logo.png', 'app.ico', 'app-icon.png') }
    $sourceFiles += Get-Item -LiteralPath (Join-Path $root 'tools\make_icon.py')
    $hashText = ($sourceFiles | Sort-Object FullName | ForEach-Object {
        $_.FullName.ToLowerInvariant() + ':' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }) -join "`n"
    $hash = (Get-FileHash -InputStream ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($hashText))) -Algorithm SHA256).Hash
    if (Test-Path -LiteralPath $stamp) {
        $previous = (Get-Content -LiteralPath $stamp -Raw).Trim()
        if ($previous -ne $hash) { & $python tools\bump_version.py }
        else { & $python tools\bump_version.py --sync-only }
    }
    else { & $python tools\bump_version.py --sync-only }
    if ($LASTEXITCODE -ne 0) { throw 'Version bump failed' }
    [IO.File]::WriteAllText($stamp, $hash)
    $version = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
    Write-Host "Version: $version"

    & $python tools\make_icon.py
    if ($LASTEXITCODE -ne 0) { throw 'Icon generation failed' }

    $common = @('/nologo', '/optimize+', '/platform:x64', '/codepage:65001')
    & $csc @common /target:exe /out:build\WuWaCli.exe /r:System.Core.dll /r:System.Security.dll /r:System.Web.Extensions.dll src\Core.cs src\Gacha.cs src\GachaAssets.cs src\Account.cs src\Settings.cs src\ResourcePacks.cs src\TierCleanup.cs src\IncrementalApply.cs src\WebDav.cs src\RedeemCodes.cs src\Cli.cs
    if ($LASTEXITCODE -ne 0) { throw 'CLI compilation failed' }

    & $csc @common /target:exe /out:build\WuWaSwitch.Tests.exe /r:System.Core.dll /r:System.Security.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll /resource:assets\gacha\gacha-icons.bin,WuWaSwitch.gacha.icons src\Core.cs src\Gacha.cs src\GachaAssets.cs src\Account.cs src\Settings.cs src\ResourcePacks.cs src\TierCleanup.cs src\IncrementalApply.cs src\WebDav.cs src\RedeemCodes.cs src\BackgroundAnimation.cs src\BackgroundMedia.cs tests\Tests.cs tests\GachaTests.cs tests\AccountTests.cs tests\SettingsTests.cs tests\ResourcePackTests.cs tests\IncrementalApplyTests.cs tests\TierCleanupTests.cs tests\WebDavTests.cs tests\BackgroundTests.cs tests\RedeemCodesTests.cs
    if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }

    & $csc @common /target:winexe /win32icon:assets\app.ico /win32manifest:src\app.manifest `
        /resource:assets\app.ico,WuWaSwitch.app.ico /resource:assets\app-icon.png,WuWaSwitch.app-icon.png `
        /resource:assets\account-icons\energy.png,WuWaSwitch.account.energy.png `
        /resource:assets\account-icons\liveness.png,WuWaSwitch.account.liveness.png `
        /resource:assets\account-icons\stored.png,WuWaSwitch.account.stored.png `
        /resource:assets\account-icons\battlepass.png,WuWaSwitch.account.battlepass.png `
        /resource:assets\bg\official-bg.bin,WuWaSwitch.bg.frames `
        /resource:assets\gacha\gacha-icons.bin,WuWaSwitch.gacha.icons `
        /out:build\WuWaSwitch.exe /r:System.dll /r:System.Core.dll /r:System.Security.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll `
        src\AssemblyInfo.cs src\Core.cs src\Gacha.cs src\GachaAssets.cs src\Account.cs src\Settings.cs src\ResourcePacks.cs src\TierCleanup.cs src\IncrementalApply.cs src\WebDav.cs src\RedeemCodes.cs src\Program.cs src\ModernDialog.cs src\BackgroundAnimation.cs src\BackgroundMedia.cs src\PredownloadUi.cs src\GameUpdate.cs src\GachaUi.cs src\WebDavUi.cs src\AccountUi.cs src\SettingsUi.cs src\TierCleanupUi.cs src\DockUi.cs
    if ($LASTEXITCODE -ne 0) { throw 'UI compilation failed' }

    & build\WuWaSwitch.Tests.exe
    if ($LASTEXITCODE -ne 0) { throw 'Automated tests failed' }

    Copy-Item -LiteralPath build\WuWaSwitch.exe, build\WuWaCli.exe -Destination $dist -Force
    if (Test-Path -LiteralPath (Join-Path $root 'README.md')) {
        Copy-Item -LiteralPath README.md -Destination (Join-Path $dist 'README.md') -Force
    }
    if (-not (Test-Path -LiteralPath (Join-Path $dist 'tools\hpatchz.exe'))) {
        Write-Host 'Note: dist\tools\hpatchz.exe is missing; incremental apply will fall back to the launcher directory.'
    }

    # Deploy: kill any running processes again, then replace the installed executables.
    if (Test-Path -LiteralPath $live) {
        Stop-AllRelatedProcesses
        Copy-Item -LiteralPath (Join-Path $dist 'WuWaSwitch.exe') -Destination (Join-Path $live 'WuWa Switch.exe') -Force
        Copy-Item -LiteralPath (Join-Path $dist 'WuWaCli.exe') -Destination (Join-Path $live 'WuWaCli.exe') -Force
        $staged = Join-Path $live 'WuWa Switch.exe.new'
        if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Force }
        Write-Host "Deployed to $live"
    }
    Write-Host "Build complete: dist\WuWaSwitch.exe ($version)"
}
finally {
    Pop-Location
}
