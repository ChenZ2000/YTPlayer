# 编译 Debug 版本
# PowerShell 脚本

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$ErrorActionPreference = "Continue"

Write-Host ("─" * 75) -ForegroundColor Cyan
Write-Host "  构建 YTPlayer - Debug 版本" -ForegroundColor Cyan
Write-Host ("─" * 75) -ForegroundColor Cyan
Write-Host ""
Write-Host "正在查找 MSBuild..." -ForegroundColor Yellow

$msbuildPath = & "$PSScriptRoot\scripts\Find-MSBuild.ps1"

if (-not $msbuildPath) {
    Write-Host ""
    Write-Host "× 错误: 未找到 MSBuild" -ForegroundColor Red
    Write-Host ""
    Write-Host "请先安装 Visual Studio Build Tools:" -ForegroundColor Yellow
    Write-Host "  powershell -ExecutionPolicy Bypass -File .\install_build_tools.ps1" -ForegroundColor White
    Write-Host ""
    Write-Host "或访问: https://visualstudio.microsoft.com/downloads/" -ForegroundColor Yellow
    Write-Host "选择 “Build Tools for Visual Studio 2022”" -ForegroundColor Yellow
    exit 1
}

Write-Host "✓ 找到 MSBuild: $msbuildPath" -ForegroundColor Green

# 读取 MSBuild 版本
try {
    $version = & $msbuildPath -version 2>&1 | Select-String "(\d+\.\d+\.\d+)" | ForEach-Object { $_.Matches[0].Value }
    if ($version) {
        Write-Host "  版本: $version" -ForegroundColor Gray
    }
} catch {
    Write-Host "  (无法读取版本)" -ForegroundColor Gray
}

Write-Host ""

# 解决方案文件
$solutionFile = "YTPlayer.sln"

# 还原 NuGet 包（统一 x64）
Write-Host "[1/2] 还原 NuGet 包..." -ForegroundColor Yellow
& $msbuildPath /t:Restore $solutionFile /p:Configuration=Debug /p:Platform="x64" /v:minimal /nologo

if ($LASTEXITCODE -ne 0) {
    Write-Host "      × NuGet 包还原失败" -ForegroundColor Red
    exit 1
}

Write-Host "      ✓ NuGet 包还原成功" -ForegroundColor Green
Write-Host ""

# 构建项目（Debug 配置）
Write-Host "[2/2] 开始编译项目 (Debug 配置, x64)..." -ForegroundColor Yellow
Write-Host ""

$startTime = Get-Date
& $msbuildPath $solutionFile /p:Configuration=Debug /p:Platform="x64" /t:Rebuild /v:minimal /nologo /m
$exitCode = $LASTEXITCODE
$elapsed = (Get-Date) - $startTime

Write-Host ""
Write-Host ("─" * 75) -ForegroundColor Cyan

if ($exitCode -eq 0) {
    Write-Host "  ✓ 编译成功" -ForegroundColor Green
    Write-Host ("─" * 75) -ForegroundColor Cyan
    Write-Host ""
    Write-Host "耗时: $($elapsed.TotalSeconds.ToString('0.0')) 秒" -ForegroundColor Gray
    Write-Host ""

    Write-Host "输出文件:" -ForegroundColor Yellow
    if (Test-Path "bin\Debug\YTPlayer.exe") {
        $fileInfo = Get-Item "bin\Debug\YTPlayer.exe"
        Write-Host "  ✓ bin\Debug\YTPlayer.exe (启动器)" -ForegroundColor Green
        Write-Host "    大小: $([math]::Round($fileInfo.Length / 1KB, 1)) KB" -ForegroundColor Gray
        Write-Host "    修改时间: $($fileInfo.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))" -ForegroundColor Gray
    }
    if (Test-Path "bin\Debug\libs\YTPlayer.Updater.exe") {
        $fileInfo = Get-Item "bin\Debug\libs\YTPlayer.Updater.exe"
        Write-Host "  ✓ bin\Debug\libs\YTPlayer.Updater.exe" -ForegroundColor Green
        Write-Host "    大小: $([math]::Round($fileInfo.Length / 1KB, 1)) KB" -ForegroundColor Gray
        Write-Host "    修改时间: $($fileInfo.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'))" -ForegroundColor Gray
    }

    Write-Host ""
    Write-Host "运行程序:" -ForegroundColor Yellow
    Write-Host "  .\bin\Debug\YTPlayer.exe" -ForegroundColor White
    Write-Host ""
    Write-Host "调试日志位置:" -ForegroundColor Yellow
    Write-Host "  bin\Debug\libs\Debug_YYYYMMDD_HHMMSS.log" -ForegroundColor Gray
    Write-Host ""
} else {
    Write-Host "  × 编译失败 (退出代码: $exitCode)" -ForegroundColor Red
    Write-Host ("─" * 75) -ForegroundColor Cyan
    Write-Host ""
    Write-Host "请向上查看详细错误信息。" -ForegroundColor Yellow
    Write-Host ""
    exit 1
}
