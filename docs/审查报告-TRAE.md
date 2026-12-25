# 「轻净控制台 QingJing」独立全面复审报告（TRAE）

- 日期：2026-12-20
- 审查方式：只读审查源码与文档；未修改任何源码、`dist` 文件或用户文件；仅在 `%TEMP%` 中独立编译并运行测试做复核；最终仅写入本报告。
- 审查范围：
  - 文档：`README.md`、`docs\安全说明.md`、`docs\调研与设计.md`、`docs\审查报告.md`、`docs\test-report.txt`、`docs\performance.txt`
  - 核心：`src\QingJing.Core` 下 `SafetyValidator.cs`、`ScanEngine.cs`、`CleanEngine.cs`、`MemoryReleaser.cs`、`Storage.cs`、`CleanCategories.cs`、`Models.cs`、`NativeMethods.cs`、`Format.cs`
  - 界面：`src\QingJing.App` 下 `ShellCanvas.cs`、`ShellCanvas.CleanPage.cs`、`ShellCanvas.MemoryPage.cs`、`ShellCanvas.Modals.cs`、`ShellCanvas.RecordsPage.cs`、`MainForm.cs`、`Theme.cs`、`UiPainter.cs`、`Program.cs`、`PreviewRenderer.cs`、`app.manifest`
  - 测试：`src\QingJing.Tests\TestRunner.cs`、`docs\test-report.txt`、`dist\QingJing.exe` 体积
- 总体结论：
  1. **未发现可证实会误删用户文件/受保护文件的高危安全缺陷**。上一轮报告中的 H-1（句柄无 DELETE 权限）、H-2（回退前未复核大小/时间）、M-1（回退不区分错误码）、M-2（最终路径复核）、M-3（原子替换先删原文件）、保护名单校验顺序、目录候选、Git 缓存锁等均已落实修复，本次复核确认有效。
  2. **发现 2 项高优先级问题，均在界面布局层**：在常见 16:9 屏幕（含 1920×1080、最大化）和 1366×768 / 高缩放场景下，记录设置页底部按钮被裁出窗口、多个固定高度弹窗上下被裁且确认按钮落在窗口外，属于功能可达性缺陷，建议发布前修复。
  3. **中优先级问题**集中在：内存释放的可见窗口/会话判断仍偏乐观（UWP、其他会话、计划到执行的竞态）、管理员模式能力未显式启用特权且提示与实际结果不完全一致、清理回退路径的残余 TOCTOU、若干 UI 截断与矮视口溢出、测试覆盖缺口。
  4. 自动化测试在临时目录独立编译复跑：**116 passed, 0 failed**；`dist\QingJing.exe` 体积 **224,768 字节（219.5 KB）**，与文档一致。

---

## 一、高优先级（建议发布前修复）

### H-1　记录与设置页右栏底部在 16:9 屏幕上被裁出窗口，「打开数据目录 / 清空历史」不可点击

- **位置**：`src\QingJing.App\ShellCanvas.RecordsPage.cs:17-28`（右栏固定高度堆叠）、`:307-335`（`DrawDataCard` 及底部按钮）；`src\QingJing.App\Theme.cs:204-230`（缩放口径）；`src\QingJing.App\MainForm.cs:64-84`（窗口尺寸）
- **证据/复现（按代码精确推算）**：
  - 右栏固定高度：`whiteH=232`（`:23`）、`prefH=190`（`:25`）、间距各 12，`top=148`；因此 `dataY = 148 + 232 + 12 + 190 + 12 = 594`（`:24-28`）。
  - `DrawDataCard` 高度为 `Math.Max(120, bottom - dataY)`（`:28`），即最小 120，卡片底边至少到逻辑 `714`；「打开数据目录 / 清空历史」按钮 `by = y + h - 44 = 670..702`（`:322-334`）。
  - 1920×1080 @100% DPI 默认窗口：`OnLoad` 计算后窗口约 1769×1008（`MainForm.cs:67-83`），`ComputeScale = max(1.45, 1769/1280, 1008/780) = 1.45`，逻辑视口约 **1220×695**。`bottom = 695 - 24 = 671`，数据卡底 714 被裁 43px；按钮 670..702 几乎完全位于窗口外（仅顶部 1px）。
  - 1920×1040 最大化：`ComputeScale = max(1.45, 1920/1280=1.5, 1040/780=1.33) = 1.5`，逻辑视口约 **1280×693**，`bottom≈669`，按钮 670..702 仍**完全不可见**。
  - 任何 16:9 屏幕最大化时逻辑高度都约 `1280×9/16 - 任务栏 ≈ 693`，低于该页所需最小逻辑高度 `714 + 24 = 738`，属于必现问题。
  - 离屏预览使用固定 1800×1170、`_scaleOverride=1.5`（`PreviewRenderer.cs:407-412`），逻辑视口 1200×780，因此 22 张截图掩盖了该问题。
- **影响**：设置页底部两个操作入口在主流 16:9 显示器上不可访问（可用键盘/窗口拖动绕？窗口最大高度已被工作区限制，无法靠拉高解决）。
- **修复建议**：右栏改为按剩余高度弹性分配或整体可滚动（像清理页卡片那样计算 `dataY` 与滚动偏移）；`whiteH/prefH` 至少按 `_h` 缩放或压缩；给 `DrawDataCard` 底部按钮加视口内 clamp；预览渲染同时覆盖 1280×693 与 942×502 两种逻辑视口。

### H-2　固定高度弹窗在逻辑高度不足时上下裁切，确认/知道了按钮落到窗口外

- **位置**：`src\QingJing.App\ShellCanvas.Modals.cs:26-36`（`BeginModal` 居中不 clamp）、`:174`（分类详情 `h=628`）、`:286`（安全说明 `h=528`）、`:330`（管理员说明 `h=524`）、`:381`（内存候选 `h=608`）、`:479`（清理记录 `h=640`）、`:102`（清理确认 `h` 随类别数增长，最高约 598）
- **证据/复现**：
  - 1366×768 @100% DPI：`MinimumSize` 被工作区 clamp 为 1366×728（`MainForm.cs:69-83`），窗口 1366×728，`ScaleForDpi=1.45`，逻辑视口约 **942×502**。
  - 此时各弹窗居中后 `y = (502 - h) / 2`：
    - 分类详情 h=628：`y=-63`，底部按钮位于 `y+h-58 = 507..545`，**完全在窗口 502 之外**；
    - 内存候选 h=608：`y=-53`，「知道了」按钮 `y+h-62+12 = 505..543`，**完全在窗口外**；
    - 清理记录 h=640：`y=-69`，底部按钮 `y+h-64+11 = 518..558`，**完全在窗口外**；
    - 清理确认 7 类 + 高风险 h=598：`y=-48`，确认/返回按钮 `y+h-64+11 = 497..539`，仅顶部 5px 可见；
    - 安全说明/管理员说明顶部被裁，按钮贴底勉强可见。
  - 175% DPI 的 1920×1080 屏幕也会出现逻辑视口约 594 高，同样触发。
- **影响**：弹窗核心按钮不可见或不可点击，只能靠 Esc/点击遮罩关闭；清理确认场景下用户无法正常确认或取消，属于严重交互缺陷。
- **修复建议**：`BeginModal` 计算 `h = Math.Min(h, _h - 32)`；对内容区提供滚动或按视口压缩行高；底部按钮固定在弹窗可视底边内并保证完整可见；`DrawCategoryDetailModal`/`DrawMemoryPlanModal`/`DrawCleanRecordModal` 改为动态高度并在 `_h` 不足时启用滚动。

---

## 二、中优先级

### M-1　内存释放未限制“当前会话”，且仅以 `MainWindowHandle` 判断可见窗口：UWP/商店游戏、其他登录会话的同名用户程序可能被整理

- **位置**：`src\QingJing.Core\MemoryReleaser.cs:200-212`（`SessionId == 0` 过滤、`MainWindowHandle` + `IsWindowVisible` 判断）
- **证据**：
  - 只排除 `session == 0`，未排除“非当前会话”。Fast User Switching / RDP 下，同一账户在另一交互会话运行的游戏/软件有可见窗口，但其窗口不在本会话桌面枚举范围，`Process.MainWindowHandle` 可能为 0、`session != 0`；普通模式同令牌下 `OpenProcess(PROCESS_SET_QUOTA)` 可能成功，从而整理另一个会话里正在运行的游戏工作集（不会结束进程，但会造成卡顿/换页）。
  - UWP / Microsoft Store 游戏窗口通常由 `ApplicationFrameHost.exe`（已被名单保护）持有，实际应用进程可能没有顶层可见主窗口；若其进程名不在关键名单、`MainWindowHandle=0`，会被当作后台进程整理。前台保护也只拿到 `ApplicationFrameHost` 的 PID。
  - `.NET Process.MainWindowHandle` 只启发式返回一个顶层无属主可见窗口；若进程的可见窗口是 owned/tool 窗口或主句柄恰好为 0，仍可能漏判。
- **影响**：不结束进程，但可能对正在运行的游戏/前台无窗口应用造成瞬时卡顿。
- **修复建议**：
  1. 增加 `session == Process.GetCurrentProcess().SessionId` 条件，跨会话一律不整理；
  2. 用 `EnumWindows` 按 PID 检查该进程是否有任何 `IsWindowVisible` 的顶层窗口（而非只查 `MainWindowHandle`）；
  3. 可选：排除常见游戏/反作弊/商店应用宿主进程，或在 UI 明确提示“无可见窗口的后台程序也会被整理，包括部分 UWP 应用的宿主外进程”。

### M-2　内存释放“计划 → 执行”之间只按 PID+进程名校验，且存在保护状态变化窗口

- **位置**：`src\QingJing.Core\MemoryReleaser.cs:252-306`（`Release` 重新建计划后再次枚举并只比对名称）
- **证据**：`BuildPlan` 得到的 `allowed[pid]=name` 与第二遍 `Process.GetProcesses()` 之间，若进程退出且 PID 被同名新进程复用（如游戏/守护进程重启），仅名称比对会通过；若后台进程在间隙显示窗口或成为前台，也不会再被检查。`EmptyWorkingSet` 只整理工作集，不终止进程，故实际伤害有限。
- **修复建议**：在 `OpenProcess` 成功后、`EmptyWorkingSet` 前再做一次 `GetForegroundWindow` PID 对比、`SessionId` 对比和可见窗口检查；或按“进程启动时间（CreationTime）+ 名称”做 PID 复用校验。

### M-3　管理员模式未显式启用特权，且结果提示不区分是否真正成功；系统级回收缺少单独确认

- **位置**：`src\QingJing.Core\MemoryReleaser.cs:324-340`、`:361-371`；`src\QingJing.App\ShellCanvas.cs:1049-1079`（`RequestAdminMode`）
- **证据**：
  - 未调用 `OpenProcessToken` + `AdjustTokenPrivileges` 启用 `SeProfileSingleProcessPrivilege` / `SeIncreaseQuotaPrivilege`。若提权令牌未默认启用这两项特权，`NtSetSystemInformation(80,4)` 与 `SetSystemFileCacheSize(-1,-1,0)` 会静默失败，`StandbyListPurged`/`FileCacheTrimmed` 为 false。
  - 但 `Note` 无条件写“并请求系统回收文件缓存与备用列表”，UI 只显示“管理员深度模式已启用”，用户无法从界面得知两项系统回收是否成功。
  - 管理员模式下每次点击“释放可回收内存”都会执行系统备用列表清空与文件缓存刷新，影响全机所有运行中的程序，且没有独立的二次确认或开关。
  - `RequestAdminMode` 重启参数只有 `--page memory`（`:1063`），若用户以 `--data-dir` 自定义数据目录启动，管理员实例会改用默认数据目录，记录/设置分叉。
- **修复建议**：显式启用所需特权；`Note` 按 `StandbyListPurged/FileCacheTrimmed` 实际值生成；在管理员模式主按钮前增加单独确认或在确认弹窗注明将清空系统备用列表；重启时透传 `--data-dir`。

### M-4　回退删除路径仍有残余 TOCTOU：关闭句柄后 `File.Delete(path)` 未再次校验最终解析路径

- **位置**：`src\QingJing.Core\CleanEngine.cs:398-418`
- **证据**：仅在 `SetFileInformationByHandle` 返回错误码 1/50/87/124（旧文件系统/不支持）时进入回退。进入前虽已在句柄上做过祖先检查、`GetFinalPathNameByHandle` 最终路径校验、大小/时间校验，但 `using` 结束后句柄已关闭，回退分支仅对路径重新 `new FileInfo(path)` 检查属性/大小/时间，然后 `File.Delete(path)`；若期间祖先目录被替换为 junction，回退删除会跟随到新目标。NTFS 正常路径不会触发回退，风险极低但属于防御链缺口。
- **修复建议**：回退时重新 `CreateFileW`（含 `FILE_FLAG_OPEN_REPARSE_POINT`）再次校验最终路径后再 `File.Delete`，或者直接放弃回退、把不支持句柄删除的文件记录为跳过；补一个覆盖回退分支的测试。

### M-5　清理页主视觉区在矮视口（1366×768，逻辑约 942×502）严重重叠

- **位置**：`src\QingJing.App\ShellCanvas.CleanPage.cs:18-21`、`:44-50`、`:153`、`:180`、`:194-208`
- **证据**：`hy=148`，`hh = _h - 24 - 148 = 330`；`compact=true` 时圆环中心 `cy=hy+172=320`、半径 80（占 y=240..400）；标题 `textTop=cy+r+22=422`；而主按钮 `py = hy + hh - 168 = 310`（310..360）、次按钮 368..404、底部分隔线 420、安全条 436..456，与圆环、标题、副标题（452..494）互相覆盖。1366×768 及窗口拖到最小尺寸（逻辑 1080×660）都会触发。
- **修复建议**：按 `hh` 动态排布（矮视口隐藏圆环装饰/缩小半径、固定底部按钮区、标题区按剩余高度居中或可滚动）；设置 `MainForm` 最小逻辑高度不小于布局所需高度，或在 `ComputeScale` 中保证 `_h ≥ 700`。

### M-6　内存页「上次记录」卡在 16:9 屏幕高度坍塌，内容溢出卡片

- **位置**：`src\QingJing.App\ShellCanvas.MemoryPage.cs:253-280`
- **证据**：右栏 `sh=112`、主卡 `ch=200`、安全说明 `sh2=142`，`lastY = 148+112+14+200+12+142+12 = 640`。16:9 最大化逻辑高度约 693 时 `bottom≈669`，`lastH = bottom - lastY ≈ 29px`；而内部图标块 `tile=38` 居中后超出卡片，标题/说明文字位于 `lastY+26..68`，溢出卡片并压到底部留白；「全部候选 ›」等文本仍画在 29px 卡内。
- **修复建议**：`lastH` 设下限（如 `Math.Max(88, ...)`），不足时把“安全说明”和“上次记录”合并为可滚动区域，或压缩上方卡片高度。

### M-7　确认弹窗与详情弹窗中的路径/范围仍被单行省略号截断，核对信息不完整

- **位置**：`src\QingJing.App\ShellCanvas.CleanPage.cs:510`（卡片路径范围）、`src\QingJing.App\ShellCanvas.Modals.cs:131`（确认清理各类别范围，宽约 296 逻辑像素）、`:218`（分类详情目录列表）、`:263`（文件示例）、`:458`（保护统计）、`:566`（删除记录示例）；`src\QingJing.App\ShellCanvas.RecordsPage.cs:227`（排除目录/保护进程条目）、`:317`（数据目录）；`src\QingJing.App\ShellCanvas.MemoryPage.cs:243`、`:246`
- **证据**：均为 `ellipsis=true, wrap=false` 单行绘制且无悬浮提示/详情展开；典型浏览器缓存路径 `C:\Users\<用户>\AppData\Local\Google\Chrome\User Data\Default\Code Cache` 超过弹窗约 22 个汉字宽度，用户在确认清理前无法看全将被清理的目录范围；内存页候选计数行与受保护统计行在默认 1220 逻辑宽度或数值较大时被截断（`MemoryPage.cs:243` 可用宽度约 `rw-36-56-ew-100 ≈ 276`）。上次审查 M-6 指出后仅部分收紧文案，路径截断未解决。
- **修复建议**：确认弹窗对路径允许两行换行并随行高扩展，或在弹窗内提供“查看完整路径”滚动列表；列表条目加 `ToolTip`/点击展开；内存统计拆成两行避免挤压。

### M-8　极窄窗口（1366×768）下类别卡片标题被硬裁、风险标签溢出卡片

- **位置**：`src\QingJing.App\ShellCanvas.CleanPage.cs:362-365`、`:437-441`、`:440`
- **证据**：逻辑宽 942 时 `rx=556`，`rw=362`，`cardW=(362-12)/2=175`；标题宽度 `Math.Min(titleW+4, w-150)` 只有 25px，且 `ellipsis=false` 直接硬裁；风险标签仍画在 `tx+titleW+12 ≈ x+188`，标签宽度约 56px，右边界约 `x+244 > cardW 175`，溢出到相邻卡片/复选框区域。
- **修复建议**：窄宽度时切换单列布局，或按 `w` 动态缩减标题字号/改为图标+短名、风险标签换行或放到下一行。

---

## 三、低优先级 / 建议改进

### L-1　测试与文档的若干缺口
- `src\QingJing.Tests\TestRunner.cs:423-426`：名称为“回收站：失败时不报成功”的用例实际复用了已清空的 `fake`，没有构造失败返回，也未断言 `Error`/`RecycleFailed`，属于弱测试；建议补一个 `Empty` 返回 false 的 Fake。
- `TestRunner.cs` 未断言清理确实走 `SetFileInformationByHandle` 句柄路径（无 `usedHandle` 标记/审计），也未覆盖“扫描后祖先目录替换为 junction”“回退分支”。建议在审计中记录删除方式并补用例。
- `README.md:165` 提到“导出记录可审计”与“回收站为可逆项”，实际 UI 无导出功能，清空回收站也不可逆（UI 文案本身正确写的是不可恢复）；`docs\安全说明.md:14` 写日志含 `.log / .etl 等`，实现仅 `*.log`（`CleanCategories.cs:135-138`）；`docs\安全说明.md:36` 称每个跳过文件都写入审计，实际扫描阶段跳过仅汇总计数、不逐文件写审计（`CleanEngine.cs:96-98`）；`README.md:60` 默认窗口“逻辑 1220×800”在 1080p 屏被工作区钳制为约 1220×695。
- 建议统一修正上述文档表述，避免验收时与实际不符。

### L-2　UI 绘制与细节
- `src\QingJing.App\UiPainter.cs:50` 注释写“约 8%”但代码与文档是 `1.15`（+15%）；更新注释。
- `src\QingJing.App\ShellCanvas.cs:1434-1442`：`DrawToast` 用 `using (Font f = ui.Font(...))` 释放了 `UiPainter` 字体缓存中的 Font（`UiPainter.cs:44-54` 直接返回缓存实例）。当前每帧新建 `UiPainter` 且 Toast 最后绘制，暂未出错，但属于潜在“使用已释放 Font”隐患；建议改为不释放或克隆。
- `src\QingJing.App\Theme.cs:235-262`：“跟随系统”只在启动/切换时读取注册表，系统主题运行中变化不会自动跟随；可监听 `WM_SETTINGCHANGE`。
- `src\QingJing.App\ShellCanvas.cs:1091`、`:1130`：目录选择与进程名输入使用系统旧式 `FolderBrowserDialog` / `Interaction.InputBox`，与整体 Fluent 自绘风格不一致；可接受但可优化。
- `src\QingJing.App\ShellCanvas.cs:1063` 管理员重启未透传 `--data-dir`（见 M-3）。
- 记录详情弹窗在 7 个类别时第 4 条示例路径末行与底部分隔线有约 1px 重叠（`ShellCanvas.Modals.cs:532-576`）；`DrawSafetyInfoModal` 第 5 条正文在 630 宽下可能被单行省略（`:317`）；`DrawAdminInfoModal` 底部“不会做什么”一行画在浅色块之外（`:360-367`），属观感小问题。

### L-3　清理 / 扫描路径与统计细节
- `src\QingJing.Core\ScanEngine.cs:176-207`：根目录只校验了重解析点，未对根调用 `CheckDirectory`（白名单/厂商/系统属性/Git 检查仍会在逐文件 `CheckFile` 时生效，因此不会误删，但对整个根加入白名单时仍会逐文件遍历后才跳过，效率略低且原因文案可能被 `CheckFile` 覆盖为白名单是正确的）。
- `src\QingJing.Core\SafetyValidator.cs:247-251`：`CheckDirectory` 用 `IsSameOrUnder(w, full)` 会把“白名单目录的祖先目录”整支跳过（例如白名单 `C:\Windows\Temp\a\b` 会跳过整个 `C:\Windows\Temp\a`）。这是保守安全行为，但会少扫其他可清理项；可按需调整为仅跳过白名单自身及子树，或保留并说明。
- `src\QingJing.Core\CleanEngine.cs:256-283`：清空回收站前不重新查询数量，扫描后新放入回收站的文件也会一并清空（确认文案已说明清空回收站，风险可接受）；`_recycle.Query()` 在清空后失败时按清空前总量记账，高估释放量（与旧报告一致，未改）。
- `src\QingJing.App\ShellCanvas.cs:927`（调用 `CleanEngine.Execute` 处）：清理阶段传入 `CancellationToken.None`，UI 也没有停止按钮；清理大目录时无法中途停止，关闭窗口会直接中断后台删除。建议提供取消能力或至少在 UI 注明清理不可中断。
- `src\QingJing.Core\Storage.cs:85-92`：两个候选数据目录都不可写时仍返回首选目录，后续保存会抛异常（Program 中 `Directory.CreateDirectory` 失败会被 `ShowFatal` 兜底，但配置保存会持续失败）；建议返回可诊断结果或明确提示。
- `src\QingJing.Core\Storage.cs:20-31`：`FileAuditSink` 打开失败静默降级为不写审计，清理照常执行，事后无法追溯；建议至少 Toast/记录一次“审计不可写”。
- `src\QingJing.Core\Storage.cs:158-186`：`LoadHistory` 对超过 100 条的手工编辑/旧文件不做截断（保存时才截断）；可在加载时也截断到 100 条。
- `src\QingJing.Core\MemoryReleaser.cs:355`：`Thread.Sleep(180)` 无取消检查；`Release` 无 CancellationToken，关闭窗口后后台整理仍会跑完（无害但不够克制）。
- `src\QingJing.App\ShellCanvas.cs:411-437`、`:1161-1164`：候选计划构建中（`_memPlanBusy`）修改保护进程名单时刷新请求被直接丢弃，界面需等下一个 12 秒周期才更新（实际释放会重新 `BuildPlan`，不影响安全）。
- `src\QingJing.Core\SafetyEnvironment.cs`（`SafetyValidator.cs:65-82`）：云目录识别依赖 OneDrive 环境变量与固定名称/关键词；使用自定义名称的同步目录（如某些网盘自定义文件夹）不会被识别为云目录。由于扫描根固定，仅当 `%TEMP%` 被重定向到这类目录时才可能清理其中 7 天以上旧文件，建议文档说明或支持用户自行加入排除目录。

---

## 四、已确认没有问题的部分（复核通过）

1. **路径归一化与边界**
   - 临时探针复核：相对路径拒绝；UNC/`//server/share` 拒绝；`\\?\` 与 `\\.\` 设备路径拒绝；ADS（`file:stream`、`foo::$DATA`）拒绝；`..` 正确消解后重新判界（`C:\Windows\Temp\..\System32\evil.dll` → 越界拒绝）；`C:/Windows/Temp/../System32/x` 同样拒绝；尾随点/空格被 `Path.GetFullPath` 归一化（`foo.`、`foo ` → `foo`），未发现绕过；8.3 短名（`C:\WINDOW~1\Temp\x`）不匹配允许根，安全拒绝；大小写不敏感；`C:\` 根边界与跨盘符比较正确。
   - `SafetyValidator.cs:168-204` 的 `NormalizePath`、`IsSameOrUnder`、`IsStrictlyUnder` 逻辑正确。
2. **7 天规则**
   - `SafetyValidator.cs:227-228` 统一转 UTC 后与 `Now.ToUniversalTime().Subtract(window)` 比较，先转 UTC 再减 7 天，跨 DST 无 1 小时误差；恰好 7 天放行、6 天 23 小时跳过（测试已覆盖并通过）。
3. **目录 / 重解析点 / junction / 硬链接 / ADS**
   - 扫描：根目录校验重解析点（`ScanEngine.cs:179-186`），子目录 `CheckDirectory` 拒绝 ReparsePoint/System（`SafetyValidator.cs:235-255`），文件 `CheckFile` 拒绝目录/ReparsePoint/System（`:215-218`）。
   - 清理：`CheckAncestors` 逐级检查祖先目录至根（`CleanEngine.cs:421-444`）；`CreateFileW` 带 `FILE_FLAG_OPEN_REPARSE_POINT`、独占、`DELETE|GENERIC_READ`（`:361`）；`GetFinalPathNameByHandleW` 复核最终路径仍在允许根内（`:369-372`）；`GetFileInformationByHandle` 再次核对目录/重解析/系统属性及大小、修改时间（`:374-384`）；`SetFileInformationByHandle(FileDispositionInfo=4)` 标记删除，关闭句柄由内核删除（`:386-396`）。即使 `_verifiedAncestors` 缓存期间祖先被换成 junction，最终路径校验仍会拦下指向根外的目标。
   - 硬链接删除只解除临时目录下的链接名，不影响其他路径的内容（旧测试与规则一致）；ADS 候选被 `NormalizePath` 直接拒绝；从不递归删除目录，只删单个文件。
4. **句柄删除与回退**
   - 主路径已使用 `CreateFileW` 含 `DELETE` 权限（旧 H-1 已修复）；只有错误码 1/50/87/124 才回退，访问拒绝/占用分别映射 `NoPermission`/`InUse`（旧 M-1 已修复）；回退前重新比对大小/修改时间与属性（旧 H-2 已修复，残余问题见 M-4）。
5. **确认与白名单 / 排除规则**
   - `CleanEngine.cs:50-51` 未确认直接抛异常；高风险类别需 `HighRiskAcknowledged`（`:236-242`，UI 有额外勾选 `ShellCanvas.Modals.cs:136-164`、`ShellCanvas.cs:881-889`）；中风险（日志/更新残留）与回收站默认不勾选（`Models.cs:198-216` 测试已验）；默认仅 4 个低风险类；试运行不删除且审计 `WOULD_DELETE`。
   - 白名单规范化、大小写不敏感、按路径边界比较不误伤 `keep2`；`CheckFile` 与 `CheckDirectory` 均生效；清理时用新 `SafetyValidator` 重新加载请求白名单，扫描后新增白名单也能拦截（测试通过）。
   - 个人目录（桌面/文档/下载/图片/视频/音乐及公共目录）、云目录、程序目录、自身数据目录、系统关键目录、Windows 目录除显式允许区域外、Git（`.git` 目录与 `.git` 文件，逐级向上）、联想/PCManager/MSPCManager/联想关键词目录均有结构化保护；`IsInsideGitRepo` 已加锁并 3 秒 TTL（旧低优先级已修复）；`CheckFile` 已拒绝目录属性候选（旧低优先级已修复）。
6. **配置 / 历史 / 审计写入与损坏恢复**
   - `Storage.cs:219-241` 使用临时文件 + `File.Replace(tmp, path, bak, true)` 原子替换，替换失败原始文件保持不动，不再先删原文件（旧 M-3 已修复）；`.tmp` 在 finally 清理；设置损坏隔离为 `.corrupt-*` 后回落默认；白名单与保护进程加载时清洗；历史保存截断到 100 条；审计写入与 UI 清理线程顺序正确（`FileAuditSink` 在清理完成后释放，再 `AppendAudit`），换行被替换防止日志注入。
7. **内存释放安全**
   - 全代码检索确认无 `TerminateProcess`、无 `PROCESS_TERMINATE`、无 `Process.Kill`/`CloseMainWindow`（仅测试代码关闭自身子进程）；`OpenProcess` 只申请 `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA`（`MemoryReleaser.cs:292`），仅调用 `EmptyWorkingSet`；自身进程只调用 `TrimSelfWorkingSet()` 对自身工作集整理。
   - PID≤4、自身 PID、Session 0、系统关键进程名单（csrss/wininit/winlogon/smss/services/lsass/dwm/fontdrvhost/Defender/spoolsv/audiodg/svchost/conhost/sihost/taskhostw/ctfmon/explorer/ShellExperienceHost/StartMenuExperienceHost/SearchHost/TextInputHost/ApplicationFrameHost 等）、联想/PCManager/MSPC/QingJing 名称特征、用户保护名单、前台 PID、带可见窗口进程均被排除并计数；保护名单先校验原始输入再规范化（拒绝冒号洗白/通配符/控制字符，旧修复有效）。
   - 普通模式不触碰备用列表/文件缓存；`manifest` 为 `asInvoker`，不静默提权；管理员模式只能由用户点击说明弹窗后通过 UAC 重启触发。
8. **界面与 DPI 架构（除布局溢出外）**
   - Windows 11 Fluent 配色（系统蓝 `#0067C0`、浅/深色调色板、8px 圆角、卡片细边框、左侧导航指示条、右上角最小化/最大化/关闭按钮与关闭悬停红色）、DWM 圆角、`PerMonitorV2` manifest、`AutoScaleMode.None`、`DeviceDpi` 计算与 `GraphicsUnit.Pixel` 字体链路正确；浅/深色文本对比度良好（三级灰已调整为 `#6F6F6F` / `#B0B0B0`）；字体随 DPI 与窗口尺寸自适应放大的核心公式 `ComputeScale` 符合文档（100% DPI 基线 1.45，最大化按 1280×780 逻辑视口继续放大，上限 3.2）。
   - 深色主题、Toast、弹窗遮罩层级与命中区域屏蔽（`PaintAll` 中弹窗时清空页面 hits）、Escape/F5 快捷键、托盘默认关闭且退出释放托盘/定时器、关闭窗口无残留（与 performance.txt 记录一致）逻辑正确。
9. **隐私 / 轻量**
   - 无网络库调用、无写注册表（仅读取 `AppsUseLightTheme` 用于跟随系统主题）、无开机自启/服务/后台常驻；数据只写便携目录或 `%LOCALAPPDATA%\QingJing\data`。

---

## 五、验证记录

- **独立编译与测试**：将 `src\QingJing.Core\*.cs` 与 `src\QingJing.Tests\TestRunner.cs` 用系统自带 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译到 `%TEMP%\qj-review-*`，运行测试报告输出到临时目录：`RESULT: 116 passed, 0 failed`，退出码 0；未改写 `docs\test-report.txt`，未触碰用户目录清理，仅测试中按原有逻辑调用 `Release(false, ...)` 做工作集整理，结束后临时目录已删除。
- **路径归一化探针**：临时编译小程序对 14 组路径边界做只读验证，结果见第四节第 1 条；临时目录已删除。
- **交付物体积**：`dist\QingJing.exe` = 224,768 字节 = 219.5 KB；与 `docs\performance.txt`（219.5 KB）及 README“约 216/220 KB”描述相符。
- **文档测试/性能数据一致性**：`docs\test-report.txt` 为 116 passed / 0 failed，与 README 描述一致；`docs\performance.txt` 记录 219.5 KB、启动 541/415 ms、空闲 CPU 0~0.03%、内存释放实测 111 MB 等，无法在不实际运行 GUI 的情况下独立复测启动/空闲数据，本次未重新跑 `measure.ps1`。
- **未修改任何源码、`dist` 或用户文件**；只新增本报告文件 `docs\审查报告-TRAE.md`。

---

## 六、修复优先级建议

1. 先修 **H-1、H-2**（纯 UI 布局，改动集中且风险低），顺带处理 M-5/M-6/M-8，并让离屏预览覆盖 1280×693、942×502 两种逻辑视口做回归截图。
2. 再处理 **M-1、M-2、M-3**（内存释放的会话过滤/全窗口枚举/管理员特权与确认透传），不改“不结束进程”的边界。
3. 补 **M-4** 回退路径校验与测试，补清理确认弹窗的完整路径展示（M-7）。
4. 最后统一修正 L-1 文档与低优先级测试/健壮性项后重新运行 `scripts\build.ps1 -WithTests` 并更新截图与实测数据。

---

## 附：TRAE 复审问题的修复记录（2026-12-20）

- H-1 / M-5 / M-6 / M-8：矮视口（如 1366×768@100% 逻辑 942×502）下清理/内存主卡自动切换紧凑布局并隐藏装饰圆环；清理类别卡片在窄宽度自动单列；内存右栏与记录页右栏可独立滚动；内存指标卡与底栏在窄宽度紧凑排版。已用 942×502@1.45 重渲染 22 张离屏预览逐张核对。
- H-2：弹窗在逻辑高度不足时整体等比缩放居中并映射点击区域，文字改走 GDI+ 绘制，底部确认按钮始终可见。
- M-1 / M-2：内存候选仅限当前登录会话；用 EnumWindows 枚举所有可见顶层窗口；执行前复核 PID+进程名+创建时间+会话+前台+可见窗口。
- M-3：管理员模式启用 SeProfileSingleProcessPrivilege / SeIncreaseQuotaPrivilege；Note 按实际回收结果生成；管理员系统级回收增加独立确认弹窗；重启透传 --data-dir。
- M-4：移除了按路径 File.Delete 回退，文件系统不支持句柄标记删除时直接跳过并记录原因。
- L-1 / L-2：修正 README 与安全说明中不准确表述；UiPainter 字号注释与 Toast 字体释放问题修复；像素字号取整避免非整数缩放挤压。
- 复测：116/116 自动化测试通过；性能实测见 docs\performance.txt；最新单文件 exe 约 226 KB。

---

## 七、后续复审与优化（2026-12-21，对应第六轮进度）

在第五/六轮改动（三档字号、弹窗缩放、会话/UWP 保护、右栏滚动、自回收阈值、可见性暂停刷新）基础上继续复审，发现并完成以下修复：

1. **构建脚本的界面自测实际未生效（中）——`scripts\build.ps1:42`**
   - 证据：`dist\QingJing.exe` 是 GUI 子系统（winexe），PowerShell 直接 `& $exe --ui-self-test` 不会等待进程结束，`$LASTEXITCODE` 也取不到真实退出码；因此 `docs\ui-test.txt` 长时间停留在旧时间戳，新增的界面用例从未在构建中真正跑过，属于“假通过”。
   - 修复：改为 `Start-Process -Wait -PassThru` 获取真实退出码；修复后首次完整跑通最新界面自测并刷新报告。
2. **可滚动区域“滚出视口的按钮仍可点击”（中）——`ShellCanvas.cs` 命中层、`RecordsPage.cs`、`MemoryPage.cs`、`CleanPage.cs`**
   - 证据：右侧设置栏、白名单/保护名单列表、清理卡片、内存右栏滚动后，绘制使用了裁剪，但 `AddHit` 仍按未裁剪的逻辑矩形登记热区；例如 942×502 下记录页底部“打开数据目录/清空历史”不可见，热区却仍覆盖在下方区域，滚出的“移除/添加”按钮也可能被误点。
   - 修复：新增 `PushHitClip/PopHitClip`，`AddHit` 与当前裁剪区域求交，交集为空则不登记；对所有滚动区域（含内层列表）统一包裹；自测新增“滚出视口的底部按钮不可误点”“滚动后按钮进入可视区域”两项断言。
3. **矮视口下清理结果页分类行溢出并被裁切（中）——`ShellCanvas.CleanPage.cs:659-737`**
   - 证据：逻辑 942×502 时右侧可用高度仅约 76px，7 个分类按最小行高 33 排列到 y≈557，越过底部栏 420 与窗口下沿 478；且结果页此前不支持滚动。窄视口摘要卡标题/数值也被截断。
   - 修复：结果分类区在空间不足时切换为独立滚动列表（带滚动条、允许滚轮），进入/离开清理阶段重置滚动位置；窄宽度结果摘要卡隐藏图标并缩小数值字号，避免标题被裁。已用 942×502 离屏预览核对结果页无重叠。
4. **滚轮区域边界与页面滚动残留（低）——`ShellCanvas.cs:641-711`、`:383-411`**
   - 修复：记录页滚轮不再在左侧导航栏空白处误滚列表；右栏以实际布局宽度判定；切页与开始扫描/完成清理时重置相关滚动量。
5. **内存释放的冗余开销与计划查询顺序（低）——`ShellCanvas.cs:1072`、`MemoryReleaser.cs:291-305`**
   - 修复：`Release` 内部已完成 GC 与自身工作集归还，移除调用方重复的一次全量 GC；`BuildPlan` 把会话过滤提前到 `QueryFullProcessImageNameW` 之前，减少对其它会话/系统服务进程的无意义 `OpenProcess`，保护语义不变（UWP 检查仍在可见窗口检查之后执行，所有排除逻辑保留）。
6. **自测补盲（低）——`src\QingJing.App\UiSelfTest.cs`**
   - 新增：缩放弹窗按钮中心必须落在逻辑视口内；记录页小视口初始不可误点底部按钮；右栏滚动后底部按钮进入可视范围。界面自测由 25 项增至 **28 项全部通过**。

**本轮验证**：
- `scripts\build.ps1 -WithTests` 成功；核心测试 **122 passed, 0 failed**；界面自测 **28 项 PASS**（`docs\ui-test.txt` 已更新为本次真实运行结果）。
- 单文件 `dist\QingJing.exe` = **241,664 字节（236.0 KB）**，无新增依赖。
- 942×502@1.45 离屏预览 22 张在临时目录重渲染核对，清理结果页悬浮层/滚动条/底部栏无重叠；安全核心逻辑本轮未放宽任何规则，仍保持“无 TerminateProcess、无按路径回退删除、无静默提权、无网络/注册表写”。
- 未重新运行 `scripts\measure.ps1`，性能数据仍以 `docs\performance.txt` 上一轮实测为准；建议最终发版前补跑一次并更新实测表。
