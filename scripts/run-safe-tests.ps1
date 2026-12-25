param(
    [string]$ReportPath = (Join-Path $PSScriptRoot "..\docs\safe-test-report.txt")
)

# 安全测试脚本：只编译 Core 与 SafeAuditTests（不编译、不运行含真实删除/真实内存释放的旧 TestRunner）。
# SafeAuditTests 内所有真实清理路径验证均为非删除负向断言（预期全部保护保留），回收站使用 Mock，内存只读 BuildPlan。
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$work = Join-Path $env:TEMP ("QingJing-safe-testbuild-" + [Guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Force -Path $work | Out-Null

$scriptExitCode = 0
try {
    $coreFiles = Get-ChildItem (Join-Path $root "src\QingJing.Core") -Filter *.cs | ForEach-Object { $_.FullName }
    $coreDll = Join-Path $work "QingJing.Core.dll"
    & $csc /nologo /target:library /optimize+ /out:$coreDll `
        /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll `
        /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll $coreFiles
    if ($LASTEXITCODE -ne 0) { throw "Core 编译失败" }

    $testExe = Join-Path $work "SafeAuditTests.exe"
    & $csc /nologo /target:exe /optimize+ /out:$testExe `
        /reference:System.dll /reference:System.Core.dll /reference:System.Web.Extensions.dll `
        /reference:$coreDll (Join-Path $PSScriptRoot "SafeAuditTests.cs")
    if ($LASTEXITCODE -ne 0) { throw "SafeAuditTests 编译失败" }

    & $testExe $ReportPath
    $scriptExitCode = $LASTEXITCODE
    Write-Output "SafeAuditTests exit code: $scriptExitCode"
}
catch {
    Write-Output ("SafeAuditTests script error: " + $_.Exception.Message)
    $scriptExitCode = 1
}
finally {
    # 只清理本次脚本刚创建的临时编译目录（校验名称前缀）
    if (![string]::IsNullOrEmpty($work)) {
        $fullWork = [System.IO.Path]::GetFullPath($work)
        $tempFull = [System.IO.Path]::GetFullPath($env:TEMP)
        if ($fullWork.StartsWith($tempFull, [System.StringComparison]::OrdinalIgnoreCase) -and
            (Split-Path $fullWork -Leaf).StartsWith("QingJing-safe-testbuild-") -and
            (Test-Path -LiteralPath $fullWork)) {
            Remove-Item -LiteralPath $fullWork -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
exit $scriptExitCode
