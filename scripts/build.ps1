# 轻净控制台 · 构建脚本
# 仅依赖系统自带的 .NET Framework 4.8 与 C# 5 编译器，无需 Visual Studio / SDK / Node。
# 用法： powershell -ExecutionPolicy Bypass -File scripts\build.ps1 [-WithTests]
param([switch]$WithTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "未找到 .NET Framework 4.x 编译器：$csc" }
$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$icon = Join-Path $root 'assets\qingjing.ico'
if (-not (Test-Path $icon)) { & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'make-icon.ps1') }

$core = (Get-ChildItem (Join-Path $root 'src\QingJing.Core\*.cs')).FullName
$app = (Get-ChildItem (Join-Path $root 'src\QingJing.App\*.cs')).FullName
$exe = Join-Path $dist 'QingJing.exe'
$tmp = Join-Path $dist ('QingJing.build.' + (Get-Random) + '.exe')

# 单文件便携版：Core 与 App 源码一起编译，不依赖额外 DLL
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /debug- `
  /win32manifest:"$root\src\QingJing.App\app.manifest" /win32icon:"$icon" `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
  /r:System.Web.Extensions.dll /r:Microsoft.VisualBasic.dll `
  /out:"$tmp" $core $app
if ($LASTEXITCODE -ne 0) { throw "应用编译失败 ($LASTEXITCODE)" }
Move-Item -Force -LiteralPath $tmp -Destination $exe
$size = (Get-Item $exe).Length
Write-Output ("已生成单文件程序：" + $exe + "  (" + [math]::Round($size / 1KB, 1) + " KB)")

if ($WithTests) {
  $bin = Join-Path $root 'src\QingJing.Tests\bin'
  New-Item -ItemType Directory -Force -Path $bin | Out-Null
  & $csc /nologo /target:library /platform:anycpu /optimize+ /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /out:"$bin\QingJing.Core.dll" $core
  if ($LASTEXITCODE -ne 0) { throw "核心库编译失败" }
  & $csc /nologo /target:exe /platform:anycpu /optimize+ /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:"$bin\QingJing.Core.dll" /out:"$bin\QingJing.Tests.exe" "$root\src\QingJing.Tests\TestRunner.cs"
  if ($LASTEXITCODE -ne 0) { throw "测试程序编译失败" }
  & "$bin\QingJing.Tests.exe" "$root\docs\test-report.txt"
  Write-Output ("测试退出码：" + $LASTEXITCODE)
  if ($LASTEXITCODE -ne 0) { throw "核心测试未通过" }

  # 界面冒烟：离屏绘制 + 侧边栏/弹窗命中回归（不扫描、不删除、不释放内存）
  # 注意：QingJing.exe 是 winexe（GUI 子系统），PowerShell 直接调用不会等待其结束，必须用 Start-Process -Wait 获取真实退出码。
  $uiReport = Join-Path $root 'docs\ui-test.txt'
  $uiProc = Start-Process -FilePath $exe -ArgumentList @('--ui-self-test', ('"' + $uiReport + '"')) -Wait -PassThru
  $uiCode = $uiProc.ExitCode
  Write-Output ("界面自测退出码：" + $uiCode)
  if ($uiCode -ne 0) { throw "界面自测未通过，详情见 docs\ui-test.txt" }
}