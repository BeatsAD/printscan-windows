param(
    [string]$AppPath,
    [string]$OutputDirectory = (Join-Path ([Environment]::GetFolderPath('Desktop')) ('打印机界面检查_' + (Get-Date -Format 'yyyyMMdd_HHmmss')))
)
$ErrorActionPreference = 'Stop'
if (-not $AppPath) {
    $installed = Get-ItemProperty -LiteralPath 'HKCU:\Software\PrintScan' -ErrorAction SilentlyContinue
    if ($installed.InstallDirectory) { $AppPath = Join-Path $installed.InstallDirectory 'PrintScan.exe' }
}
if (-not $AppPath -or -not (Test-Path -LiteralPath $AppPath -PathType Leaf)) { throw '请先安装新版，或通过 -AppPath 指定 PrintScan.exe。' }
if (Test-Path -LiteralPath $OutputDirectory) { throw '请选择尚不存在的输出目录，以保留每次验收证据。' }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$process = Start-Process -FilePath $AppPath -ArgumentList @('--ui-smoke', ('"{0}"' -f $OutputDirectory)) -Wait -PassThru
if ($process.ExitCode -ne 0) { throw ('界面检查失败，请查看：' + $OutputDirectory) }
$reportPath = Join-Path $OutputDirectory 'ui-report.json'
if (-not (Test-Path -LiteralPath $reportPath)) { throw '没有生成界面报告，请检查程序版本。' }
$report = Get-Content -LiteralPath $reportPath -Raw -Encoding UTF8 | ConvertFrom-Json
$issues = @($report | Where-Object { $_.layoutViolations.Count -gt 0 })
Write-Output ('已生成真实 Windows 控件截图和报告：' + $OutputDirectory)
if ($issues.Count -gt 0) { Write-Warning ('有 ' + $issues.Count + ' 个页面尺寸存在控件边界问题，请连同截图反馈。') }
else { Write-Output '控件边界检查通过。请继续检查实际文字、间距和可读性。' }
