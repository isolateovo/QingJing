# WARNING: 本脚本用于真实内存释放压测，会触发 MemoryReleaser.Release 整理工作集！日常安全验证请改用 run-safe-tests.ps1。
# 轻净控制台 · 轻量性实测脚本（建议用 pwsh 7 运行）
# 测量：程序体积、启动耗时、空闲工作集/私有内存、空闲 CPU%、关闭后是否残留进程，以及一次普通模式内存释放。
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'dist\QingJing.exe'
if (-not (Test-Path $exe)) { throw "请先运行 scripts\build.ps1" }
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$bin = Join-Path $root 'src\QingJing.Tests\bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null
# 每次实测都用最新源码重新编译核心库，避免使用过期 DLL
$core = (Get-ChildItem (Join-Path $root 'src\QingJing.Core\*.cs')).FullName
& $csc /nologo /target:library /platform:anycpu /optimize+ /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /out:"$bin\QingJing.Core.dll" $core 2>&1 | Out-Null
if ($LASTEXITCODE -ne 0) { throw "核心库编译失败" }
$report = New-Object System.Collections.Generic.List[string]
function Line($s) { $report.Add($s); Write-Output $s }
$known = @(Get-Process -Name 'QingJing' -ErrorAction SilentlyContinue | ForEach-Object { $_.Id })
$cores = [System.Environment]::ProcessorCount

function Measure-Page([string]$page, [int]$steadySeconds) {
  $dataDir = Join-Path $env:TEMP ('QingJingMeasure-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
  New-Item -ItemType Directory -Force -Path $dataDir | Out-Null
  $sw = [System.Diagnostics.Stopwatch]::StartNew()
  $p = Start-Process -FilePath $exe -ArgumentList '--page', $page, '--data-dir', "`"$dataDir`"" -PassThru
  $handle = [IntPtr]::Zero
  while ($sw.ElapsedMilliseconds -lt 8000) {
    $p.Refresh()
    if ($p.MainWindowHandle -ne [IntPtr]::Zero -and $p.Responding) { $handle = $p.MainWindowHandle; break }
    Start-Sleep -Milliseconds 10
  }
  $sw.Stop()
  if ($handle -eq [IntPtr]::Zero) { throw "窗口未在 8 秒内出现（$page）" }
  $startMs = $sw.ElapsedMilliseconds
  Start-Sleep -Seconds 3
  $p.Refresh()
  $ws3 = [math]::Round($p.WorkingSet64 / 1MB, 1)
  $priv3 = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
  $cpu1 = $p.TotalProcessorTime.TotalMilliseconds
  Start-Sleep -Seconds 5
  $p.Refresh()
  $ws8 = [math]::Round($p.WorkingSet64 / 1MB, 1)
  $priv8 = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
  $cpu2 = $p.TotalProcessorTime.TotalMilliseconds
  $cpuPct = [math]::Round((($cpu2 - $cpu1) / 5000.0) / $cores * 100.0, 3)
  Line ("  [" + $page + "] 启动到可交互 " + $startMs + " ms；空闲 3s：工作集 " + $ws3 + " MB / 私有 " + $priv3 + " MB；空闲 8s：工作集 " + $ws8 + " MB / 私有 " + $priv8 + " MB；空闲 CPU（5s 平均，" + $cores + " 核）：" + $cpuPct + " %")
  if ($steadySeconds -gt 8) {
    Start-Sleep -Seconds ($steadySeconds - 8)
    $p.Refresh()
    $wsS = [math]::Round($p.WorkingSet64 / 1MB, 1)
    $privS = [math]::Round($p.PrivateMemorySize64 / 1MB, 1)
    Line ("  [" + $page + "] 持续空闲 " + $steadySeconds + "s 后：工作集 " + $wsS + " MB，私有 " + $privS + " MB")
  }
  $ok = $p.CloseMainWindow()
  $ex = $p.WaitForExit(5000)
  Start-Sleep -Milliseconds 800
  $left = @(Get-Process -Name 'QingJing' -ErrorAction SilentlyContinue | Where-Object { $known -notcontains $_.Id })
  Line ("  [" + $page + "] 关闭窗口：CloseMainWindow=" + $ok + "，5 秒内退出=" + $ex + "，残留进程数=" + $left.Count)
  if (-not $ex) { try { $p.Kill() } catch { } }
  foreach ($l in $left) { try { $l.Kill() } catch { } }
  try { Remove-Item -Recurse -Force -ErrorAction SilentlyContinue $dataDir } catch { }
}

Line ("轻净控制台 轻量性实测  " + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
Line ("系统：" + [System.Environment]::OSVersion.VersionString + " / .NET " + [System.Environment]::Version.ToString())
Line ("程序体积：" + [math]::Round((Get-Item $exe).Length / 1KB, 1) + " KB（单文件，无额外 DLL）")
Measure-Page 'clean' 8
Measure-Page 'memory' 12

# 一次普通模式内存释放实测（独立小工具，不经过界面）
$probeExe = Join-Path $bin 'QingJing.MemoryProbe.exe'
$probeOutFile = Join-Path $bin 'probe.out.txt'
& $csc /nologo /target:exe /platform:anycpu /optimize+ /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:"$bin\QingJing.Core.dll" /out:"$probeExe" "$root\src\QingJing.Tests\MemoryProbe.cs" 2>&1 | Out-Null
if ($LASTEXITCODE -eq 0) {
  & $probeExe > $probeOutFile 2>&1
  $probeOut = @(Get-Content -LiteralPath $probeOutFile -ErrorAction SilentlyContinue)
  Line ("内存释放实测（普通模式）：" + (($probeOut | ForEach-Object { "$_" }) -join "  "))
} else { Line "内存释放实测工具编译失败，已跳过" }

$text = ($report -join "`r`n") + "`r`n"
$outDir = Join-Path $root 'docs'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
[System.IO.File]::WriteAllText((Join-Path $outDir 'performance.txt'), $text, (New-Object System.Text.UTF8Encoding $false))