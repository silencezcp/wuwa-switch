#requires -Version 5.1
# 构建与发布 Python 版 WuWa Switch：
#   测试 -> 版本号（源码变化 +0.0.1）-> 提交/打标签/推送到 Gitee -> pyappify 打包 ->
#   部署到 E:\WuWa Switch -> 上传 Setup 与便携包到 Gitee Release。
# 用法：powershell -ExecutionPolicy Bypass -File .\build.ps1 [-Version x.y.z] [-SkipTests] [-SkipDeploy] [-SkipPublish] [-NoBump]
param(
    [string]$Version = '',
    [switch]$SkipTests,
    [switch]$SkipDeploy,
    [switch]$SkipPublish,
    [switch]$NoBump
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$live = 'E:\WuWa Switch'

$python = Join-Path $root '.venv\Scripts\python.exe'
if (-not (Test-Path -LiteralPath $python)) { $python = 'C:\Users\silence\AppData\Local\Programs\Python\Python312\python.exe' }
if (-not (Test-Path -LiteralPath $python)) { throw 'Python 3.12.10 not found' }

$builder = $null
foreach ($candidate in @($env:PYAPPIFY_BUILDER, (Join-Path $root 'tools\bin\pyappify-builder.exe'), 'D:\dsh_workspace\ok_py\pyappify-builder.exe')) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) { $builder = $candidate; break }
}
if (-not $builder) { throw 'pyappify-builder.exe not found (set PYAPPIFY_BUILDER)' }

$launcher = $null
foreach ($candidate in @($env:PYAPPIFY_LAUNCHER, (Join-Path $root 'tools\bin\pyappify.exe'), 'D:\dsh_workspace\ok_py\tools\pyappify.exe')) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) { $launcher = $candidate; break }
}
if (-not $launcher) { throw 'pyappify.exe launcher not found (set PYAPPIFY_LAUNCHER)' }

$rcedit = $null
foreach ($candidate in @($env:RCEDIT, (Join-Path $root 'tools\bin\rcedit-x64.exe'))) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) { $rcedit = $candidate; break }
}
if (-not $rcedit) { throw 'rcedit-x64.exe not found (set RCEDIT)' }

$dist = Join-Path $root 'dist'
$out = Join-Path $dist 'pyappify'

# 定位 git（某些 PowerShell 环境的 PATH 不含 Git for Windows）
$git = $null
$gitCommand = Get-Command git -ErrorAction SilentlyContinue
if ($gitCommand) { $git = $gitCommand.Source }
if (-not $git) {
    $gitCandidates = @('C:\Program Files\Git\bin\git.exe', 'C:\Program Files\Git\cmd\git.exe')
    $gitGlobRoots = @(
        'D:\Program Files\WorkBuddy\versions\*\resources\vendor\PortableGit\mingw64\bin\git.exe',
        'C:\Users\silence\.workbuddy\binaries\PortableGit\versions\*\mingw64\bin\git.exe',
        'C:\Users\silence\.workbuddy\binaries\PortableGit\versions\*\bin\git.exe'
    )
    foreach ($pattern in $gitGlobRoots) {
        $gitCandidates += @(Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
    }
    foreach ($candidate in $gitCandidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { $git = $candidate; break }
    }
}
if ($git) { $env:PATH = (Split-Path -Parent $git) + ';' + $env:PATH }

function Stop-SwitchProcesses {
    # 只结束后台切换台自身，不结束游戏、官方启动器或更新器。
    $names = @('WuWa-Switch', 'WuWaSwitch', 'WuWa Switch', 'WuWaCli')
    for ($attempt = 0; $attempt -lt 2; $attempt++) {
        $alive = Get-Process -Name $names -ErrorAction SilentlyContinue
        if (-not $alive) { return }
        foreach ($p in $alive) {
            try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch { }
        }
        Start-Sleep -Milliseconds 400
    }
}

Push-Location $root
try {
    Stop-SwitchProcesses

    # ---- 源码哈希与版本号
    $sourceFiles = @()
    $sourceFiles += Get-ChildItem -LiteralPath (Join-Path $root 'wuwa_switch') -Recurse -File -Filter *.py
    $sourceFiles += Get-Item -LiteralPath (Join-Path $root 'main.py'), (Join-Path $root 'requirements.txt'), (Join-Path $root 'pyappify.yml'), (Join-Path $root 'tools\slim_package.py'), (Join-Path $root 'tools\patch_launcher.py')
    $sourceFiles += Get-Item -LiteralPath (Join-Path $root 'assets\app-icon.png'), (Join-Path $root 'assets\app.ico'), (Join-Path $root 'assets\wuwa-logo.png')
    $sourceFiles += Get-Item -LiteralPath (Join-Path $root 'assets\bg\official-bg.mp4') -ErrorAction SilentlyContinue
    $sourceFiles += Get-Item -LiteralPath (Join-Path $root 'tools\bin\rcedit-x64.exe') -ErrorAction SilentlyContinue
    $hashText = ($sourceFiles | Sort-Object FullName | ForEach-Object {
        $_.FullName.ToLowerInvariant() + ':' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }) -join "`n"
    $sourceHash = (Get-FileHash -InputStream ([IO.MemoryStream]::new([Text.Encoding]::UTF8.GetBytes($hashText))) -Algorithm SHA256).Hash
    $stamp = Join-Path $root '.build-stamp'
    $hasStamp = Test-Path -LiteralPath $stamp
    if ($Version) {
        [IO.File]::WriteAllText((Join-Path $root 'VERSION'), $Version + "`n", $utf8NoBom)
        Write-Host "Version set to $Version"
    } elseif (-not $NoBump) {
        if ($hasStamp -and ((Get-Content -LiteralPath $stamp -Raw).Trim() -eq $sourceHash)) {
            & $python tools\bump_version.py --sync-only | Out-Null
        } elseif ($hasStamp) {
            & $python tools\bump_version.py | Out-Null
        } else {
            & $python tools\bump_version.py --sync-only | Out-Null
        }
        if ($LASTEXITCODE -ne 0) { throw 'Version bump failed' }
    }
    [IO.File]::WriteAllText($stamp, $sourceHash)
    $currentVersion = (Get-Content -LiteralPath (Join-Path $root 'VERSION') -Raw).Trim()
    $tag = "v$currentVersion"
    Write-Host "Version: $currentVersion ($tag)"

    # ---- 自动化测试
    if (-not $SkipTests) {
        & $python -m pytest -q
        if ($LASTEXITCODE -ne 0) { throw 'Automated tests failed' }
    }

    # ---- 提交、打标签并推送到 Gitee（更新源就是仓库标签）
    if (Test-Path -LiteralPath (Join-Path $root '.git')) {
        if (-not $git) { throw 'git not found; cannot commit/tag/push the update source' }
        # 构建期间临时停用 post-commit 钩子（避免重复推送），统一由下面显式提交/推送
        $hookPath = Join-Path $root '.git\hooks\post-commit'
        $hookBackup = $hookPath + '.build-tmp'
        if (Test-Path -LiteralPath $hookPath) { Move-Item -LiteralPath $hookPath -Destination $hookBackup -Force }
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $changes = & $git status --porcelain
            if ($changes) {
                & $git add -A
                & $git commit -m "Python 版发布 $currentVersion"
                if ($LASTEXITCODE -ne 0) { throw 'git commit failed' }
            }
            $existingTag = & $git tag --list $tag
            if (-not $existingTag) {
                & $git tag $tag
                if ($LASTEXITCODE -ne 0) { throw 'git tag failed' }
            } else {
                $tagCommit = (& $git rev-list -n 1 $tag).Trim()
                $headCommit = (& $git rev-parse HEAD).Trim()
                if ($tagCommit -ne $headCommit) {
                    Write-Host "Retag $tag -> $headCommit"
                    & $git tag -f $tag | Out-Null
                }
            }
            & $git push origin HEAD
            if ($LASTEXITCODE -ne 0) { throw 'git push failed' }
            & $git push -f origin $tag
            if ($LASTEXITCODE -ne 0) { throw 'git push tag failed' }
        }
        finally {
            $ErrorActionPreference = $prevEap
            if (Test-Path -LiteralPath $hookBackup) { Move-Item -LiteralPath $hookBackup -Destination $hookPath -Force }
        }
    }

    # ---- pyappify 打包（从 Gitee 仓库的版本标签取代码，内置 Python 3.12.10 与依赖；复用 pip 缓存）
    $pipCache = Join-Path $dist 'pyappify-pip-cache'
    if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    if (Test-Path -LiteralPath $pipCache) {
        New-Item -ItemType Directory -Force -Path (Join-Path $out 'cache') | Out-Null
        Move-Item -Path (Join-Path $pipCache '*') -Destination (Join-Path $out 'cache') -Force
        Remove-Item -LiteralPath $pipCache -Force
    }
    $env:PIP_INDEX_URL = 'https://mirrors.aliyun.com/pypi/simple/'
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $builder -c setup -p release --app-root $root --output-dir $out --setup-version $tag
        if ($LASTEXITCODE -ne 0) { throw "pyappify-builder failed with exit code $LASTEXITCODE" }
    }
    finally {
        $ErrorActionPreference = $prevEap
        Remove-Item Env:PIP_INDEX_URL -ErrorAction SilentlyContinue
    }
    $appDir = Join-Path $out 'data\apps\WuWa-Switch'
    if (-not (Test-Path -LiteralPath (Join-Path $appDir 'working\main.py'))) { throw 'packaged app is missing working\main.py' }

    # pip 缓存移出输出目录：不进便携包，供下次构建复用
    if (Test-Path -LiteralPath (Join-Path $out 'cache')) {
        Move-Item -LiteralPath (Join-Path $out 'cache') -Destination $pipCache
    }

    # 启动器（pyappify.exe 改名）与配置放到发布目录根部
    Copy-Item -LiteralPath $launcher -Destination (Join-Path $out 'WuWa-Switch.exe') -Force
    # 将启动器图标从 pyappify 默认图标替换为鸣潮图标（资源管理器、任务栏与安装器内嵌 exe 同步生效）
    & $rcedit (Join-Path $out 'WuWa-Switch.exe') --set-icon (Join-Path $root 'assets\app.ico') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "rcedit failed with exit code $LASTEXITCODE" }
    # 启动器自动启动应用前默认固定等待 10 秒，缩短为 1 秒
    & $python tools\patch_launcher.py (Join-Path $out 'WuWa-Switch.exe') 1
    if ($LASTEXITCODE -ne 0) { throw 'launcher delay patch failed' }
    Copy-Item -LiteralPath (Join-Path $root 'pyappify.yml') -Destination (Join-Path $out 'pyappify.yml') -Force
    foreach ($extra in @('logs', 'EBWebView')) {
        $extraPath = Join-Path $out $extra
        if (Test-Path -LiteralPath $extraPath) { Remove-Item -LiteralPath $extraPath -Recurse -Force }
    }

    # 精简运行时：裁剪未使用的 Qt 模块/标准库，写入内置 pip 镜像与启动器默认配置
    & $python tools\slim_package.py $out
    if ($LASTEXITCODE -ne 0) { throw 'Package slimming failed' }

    # 打包内置 Python 自检（无窗口）
    Push-Location (Join-Path $appDir 'working')
    try {
        & (Join-Path $appDir 'python\python.exe') 'main.py' '--selftest'
        if ($LASTEXITCODE -ne 0) { throw 'Packaged selftest failed' }
    }
    finally { Pop-Location }

    # ---- 导出自解压 Setup exe 与便携包（不单独上传 launcher exe）
    Copy-Item -LiteralPath (Join-Path $out 'WuWa-Switch.exe') -Destination (Join-Path $dist 'WuWa-Switch.exe') -Force
    & $python tools\make_setup_exe.py
    if ($LASTEXITCODE -ne 0) { throw 'Self-extracting setup build failed' }
    $zip = Join-Path $dist ("WuWa-Switch-{0}-portable.zip" -f $currentVersion)
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -CompressionLevel Optimal

    # ---- 部署到本机数据目录（与现有 E:\WuWa Switch 数据共存）
    if (-not $SkipDeploy -and (Test-Path -LiteralPath $live)) {
        Stop-SwitchProcesses
        foreach ($item in @('WuWa-Switch.exe', 'pyappify.yml')) {
            Copy-Item -LiteralPath (Join-Path $out $item) -Destination (Join-Path $live $item) -Force
        }
        $srcData = Join-Path $out 'data'
        if (Test-Path -LiteralPath $srcData) {
            # 保留用户现有的启动器偏好（自动启动 / 更新方式 / 配置档位），避免部署覆盖 app.json 后开关被重置
            $liveAppJson = Join-Path $live 'data\apps\WuWa-Switch\app.json'
            $savedPrefs = $null
            if (Test-Path -LiteralPath $liveAppJson) {
                try {
                    $oldApp = [IO.File]::ReadAllText($liveAppJson, [Text.Encoding]::UTF8) | ConvertFrom-Json
                    $savedPrefs = [ordered]@{
                        auto_start = $oldApp.auto_start
                        update_method = $oldApp.update_method
                        current_profile = $oldApp.current_profile
                    }
                } catch { $savedPrefs = $null }
            }
            & robocopy $srcData (Join-Path $live 'data') /E /NFL /NDL /NJH /NJS /NP /R:1 /W:1 | Out-Null
            if ($LASTEXITCODE -ge 8) { throw "robocopy data failed with exit code $LASTEXITCODE" }
            $global:LASTEXITCODE = 0
            if ($savedPrefs -and (Test-Path -LiteralPath $liveAppJson)) {
                try {
                    $newApp = [IO.File]::ReadAllText($liveAppJson, [Text.Encoding]::UTF8) | ConvertFrom-Json
                    foreach ($key in $savedPrefs.Keys) {
                        if ($null -ne $savedPrefs[$key]) { $newApp.$key = $savedPrefs[$key] }
                    }
                    [IO.File]::WriteAllText($liveAppJson, ($newApp | ConvertTo-Json -Depth 10), $utf8NoBom)
                } catch { Write-Host "Warning: failed to preserve app.json preferences: $_" }
            }
        }
        Write-Host "Deployed to $live"
    }

    # ---- 上传 Setup exe 与便携包到 Gitee Release
    if (-not $SkipPublish) {
        & $python tools\publish_release.py
        if ($LASTEXITCODE -ne 0) { throw 'Publish to Gitee Release failed' }
    }
    Write-Host "Build complete: $tag -> $zip"
}
finally {
    Pop-Location
}
