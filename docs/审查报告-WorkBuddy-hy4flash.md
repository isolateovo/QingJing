# 「轻净控制台 QingJing」独立复审报告（WorkBuddy · hy4flash）

- 日期：2026-12-20
- 复审性质：**独立只读代码复审**。不盲信前两轮报告（TRAE 两版）的结论，逐文件重新审阅源码与测试，并自行检索危险 API。全程未修改任何源码、配置、`dist` 或用户文件；仅新增本报告。
- 用户指定重点：①误删/越界/符号链接与 junction/TOCTOU/句柄删除；②内存释放是否影响游戏/前台/白名单进程、PID 复用、会话过滤、EnumWindows 可见窗口、管理员特权与确认；③清理与恢复/确认/日志；④架构与轻量性；⑤UI 响应式与可用性。
- 审查范围：
  - 文档：`README.md`、`docs\审查报告-TRAE.md`、`docs\安全说明.md`（另参考 `docs\审查报告.md`、`docs\test-report.txt`、`docs\performance.txt`）
  - 核心：`src\QingJing.Core` 全部 9 个 `.cs`（SafetyValidator / CleanEngine / ScanEngine / MemoryReleaser / Storage / CleanCategories / Models / NativeMethods / Format）
  - 界面：`src\QingJing.App` 全部文件（ShellCanvas 及 4 个分部、MainForm、Program、Theme、UiPainter、Icons、PreviewRenderer、app.manifest）
  - 测试：`src\QingJing.Tests\TestRunner.cs`、`MemoryProbe.cs`、`scripts\build.ps1`、`dist` 体积
- 总体结论：
  1. **未发现可证实会误删用户文件、结束进程或越权提权的高危缺陷**。前两轮报告的高危项（句柄无 DELETE 权限、回退未复核、原子替换先删原文件、保护名单校验顺序、Git 缓存无锁等）经复核确已修复且有效。
  2. 本次独立复审**新发现 1 个高优先级 UI 缺陷**：弹窗缩放路径中，绘制坐标与点击热区使用了不一致的坐标空间（H-1），小视口/高 DPI 下"确认清理"等按钮可能点不中。此项为静态代码推算，建议按文中方法实测确认。
  3. 前轮 TRAE 的 M-1（UWP/商店游戏保护）**修复不完整**：改用 `EnumWindows` 无法覆盖"窗口归属 ApplicationFrameHost"的 UWP 应用进程（见 H-2）。这是对用户"游戏是否受影响"关切的实质性偏差。
  4. 其余中低优先级问题集中在：会话过滤 fail-open、中风险确认闸门、审计静默降级、回收站范围一致性、若干测试缺口与 UI 滚动阈值硬编码。
  5. 项目自带测试报告为 **116 passed / 0 failed**；`dist\QingJing.exe` 体积 224,768 字节（219.5 KB），与文档一致。本次因环境安全策略拦截，**未能独立编译复跑测试**（详见第六节）。

---

## 一、高优先级

### H-1　弹窗缩放时"绘制位置"与"点击热区"坐标空间不一致，按钮可能点不中（本次新发现）

- **位置**：
  - `src\QingJing.App\ShellCanvas.Modals.cs:37-62`（`BeginModal`，尤其 `:50-51` 的 `_modalFitOffX/_modalFitOffY`、`:53-54` 的 `TranslateTransform`/`ScaleTransform`）
  - `src\QingJing.App\ShellCanvas.cs:474-488`（`AddHit`，尤其 `:479-482` 的缩放命中映射）
  - `src\QingJing.App\ShellCanvas.cs:1305-1311`（`_w = ClientSize.Width / _s`，即 `_w/_h` 为**逻辑**像素）
  - `src\QingJing.App\UiPainter.cs:34-36, 107-112`（所有绘制坐标在 UiPainter 内部乘 `S`，即送往 Graphics 的是**物理**像素）
- **证据（按代码推算）**：
  1. `BeginModal` 在弹窗高于视口（小视口/高 DPI，触发 `k<1`）时执行：
     - `_modalFitOffX = _w * (1-k) / 2`，`_modalFitOffY = _h * (1-k) / 2` —— 因 `_w/_h` 是逻辑像素，这两个偏移是**逻辑值**。
     - 随后 `ui.G.TranslateTransform(offX, offY)` + `ScaleTransform(k,k)` 作用在 `Graphics` 上。而 `UiPainter` 交给 `Graphics` 的坐标**已经乘过 `S`**（默认 `S≥1.45`），即此变换处于**物理像素空间**。
  2. 命中检测 `AddHit` 在缩放分支写 `hit.Rect = (x*k+offX, y*k+offY, w*k, h*k)`，其中 `x/y/w/h` 为逻辑坐标；`HitAt` 用 `ToLogical(e.Location)=物理/S` 比较，故命中热区处于**逻辑空间**。
  3. 两套空间的偏移项 `S` 因子不同：
     - 绘制后物理位置 ≈ `x_逻辑*S*k + offX`（`offX` 未乘 `S`）
     - 命中热区物理位置 = `(x_逻辑*k + offX)*S = x_逻辑*S*k + offX*S`
     - 差值 = `offX*(S-1)`。取 TRAE 举例的 1366×768（逻辑视口 942×502，弹窗 h=628 → k≈0.78），`offX≈103.5` 逻辑，则错位约 `103.5*(1.45-1) ≈ 47` 物理像素（约 32 逻辑像素）。
- **影响**：触发缩放的视口下，弹窗可见位置与可点击热区整体错位几十像素。"确认清理""知道了""以管理员身份重启"等按钮可能点不中或误触相邻按钮，属于功能可达性缺陷。前两轮通过 22 张离屏截图走查未能发现——因 `PreviewRenderer.cs:401` 默认逻辑视口 1200×780，弹窗 `h=628<768` 时 `k=1`，**截图根本不经过缩放路径**。
- **修复建议**：
  1. 统一坐标空间：若保留 GDI+ 物理空间变换，将 `offX/offY` 换算为物理值（乘 `S`）后再传给 `TranslateTransform`；或反过来，让命中映射与绘制使用**同一个**变换函数（例如抽出一个 `MapModalPoint(x,y)` 同时供绘制与 `AddHit` 调用）。
  2. 特别校验 `offX` 在 `k<1` 时既要让弹窗在视口内居中，又要使命中热区与像素落点重合。
  3. 必须新增覆盖 `k<1` 的离屏预览（如把 `QJ_PREVIEW_H` 设为 502、宽 942），并用鼠标实测弹窗四个角按钮的命中位置。
- **可信度说明**：此为静态代码推算，GDI+ 矩阵复合按 `System.Drawing` 的 prepend 语义推导。因环境无法运行 GUI/编译，**尚未实机验证**；请在上述两种视口下优先实测确认后再定级。若实测无错位，则以实测为准并忽略本条。

### H-2　UWP / Microsoft Store 游戏与应用进程保护不完整（前轮 M-1 修复未覆盖该场景）

- **位置**：
  - `src\QingJing.Core\MemoryReleaser.cs:33`（`ApplicationFrameHost` 列入 `ProtectedProcessNames`）
  - `src\QingJing.Core\MemoryReleaser.cs:174-195`（`GetVisibleWindowPids`，`EnumWindows`+`IsWindowVisible`）
  - `src\QingJing.Core\MemoryReleaser.cs:223-273`（`BuildPlan` 候选生成）
- **证据**：UWP/商店应用的可见顶层窗口由 `ApplicationFrameHost.exe` 持有，`EnumWindows` 枚举到的窗口 PID 是宿主 PID（已在保护名单中被排除）。应用**自身进程**（游戏本体）通常没有独立可见顶层窗口，其 PID 既不在 `visiblePids`，也不在 `ProtectedProcessNames`，且工作集往往 >6 MB → 被列为后台候选，最终被 `EmptyWorkingSet` 整理。
- **影响**：不结束进程（无 `PROCESS_TERMINATE`），但会对正在运行的 UWP/商店游戏做工作集裁剪，可能造成卡顿/资源重载。`README.md:29, 180` 与 `docs\安全说明.md:57` 宣称"带窗口程序（含游戏）均受保护"，该场景不成立。前轮 TRAE M-1 已指出该风险，修复记录称"用 EnumWindows 枚举所有可见顶层窗口"——但这一修复**无法解决窗口归属宿主的问题**，属于修复不完整。
- **修复建议**：
  1. 增加按映像路径/包信息的排除：通过 `QueryFullProcessImageName` 判断进程映像是否位于 `%ProgramFiles%\WindowsApps`，或读取 `PackageFullName`，命中则跳过。
  2. 或排除 `ApplicationFrameHost` 关联的子进程/窗口宿主进程。
  3. 若技术上无法可靠识别，应在 UI 文案与 `README` 中如实说明"无可见窗口的 UWP 应用进程仍可能被整理工作集"，避免做出绝对承诺。

---

## 二、中优先级

### M-1　会话过滤在 `selfSession` 获取失败时 fail-open（BuildPlan 阶段）

- **位置**：`src\QingJing.Core\MemoryReleaser.cs:228-229, 250-253`
- **证据**：`if (selfSession >= 0 && session != selfSession) { ...continue; }` —— 当 `Process.GetCurrentProcess().SessionId` 获取失败使 `selfSession=-1` 时，条件短路，**不做任何会话过滤**，`BuildPlan` 会把其他会话进程纳入候选清单。
- **影响**：`Release` 阶段另有 `proc.SessionId != selfSession` 复核，此时 `selfSession=-1` 会令所有正常进程被跳过（fail-closed），因此**不会实际误伤**；但用户看到的候选清单会错误包含其他会话进程，且行为与安全说明"只处理当前会话"不符。属健壮性/一致性缺陷。
- **修复建议**：`selfSession < 0` 时 fail-closed —— `BuildPlan` 直接返回空候选并记 `Inaccessible`，不展示、不整理。

### M-2　中风险类别无独立二次确认闸门

- **位置**：`src\QingJing.Core\CleanEngine.cs:236-242`、`src\QingJing.App\ShellCanvas.Modals.cs:112-191`
- **证据**：`ExecuteRecycleBin` 仅对 `RiskLevel.High`（回收站）校验 `HighRiskAcknowledged`；中风险（日志、更新残留）勾选后只在总确认弹窗显示风险等级，无单独确认步骤。
- **影响**：日志/更新残留被清理（可再生但减少排障线索，且可能需要管理员权限）。`docs\安全说明.md:14` 与 `Models.cs:41` 用"需确认"措辞，实际是"总确认即视为确认"，存在语义落差。
- **修复建议**：二选一——对中风险也加与回收站同类的独立勾选确认；或在确认弹窗与文档中明确"勾选中风险项并点击确认即视为已完成确认"。

### M-3　审计日志不可写时静默降级，违背"可追溯"承诺

- **位置**：`src\QingJing.Core\Storage.cs:20-31`（构造失败 `_writer=null`）、`:33-45`（`Write` 静默 return）、`:199-212`（`AppendAudit` 静默 catch）
- **证据**：`FileAuditSink` 打开失败后，清理照常执行；`Write` 对 `_writer==null` 直接返回，无任何提示或标记。
- **影响**：用户以为有逐文件审计（`README.md:163`、`docs\安全说明.md:50` 承诺），实际本次审计完全缺失且用户不知情，事后无法追溯。
- **修复建议**：审计不可写时至少在结果页/Toast 明确标注"本次审计未写入，原因：…"；安全优先场景可考虑 fail-closed（拒绝执行清理）。

### M-4　回收站清空范围与数量/预览不一致

- **位置**：`src\QingJing.Core\CleanEngine.cs:255-283`、`src\QingJing.Core\ScanEngine.cs:148-163`、`src\QingJing.Core\NativeMethods.cs:59`
- **证据**：`SHEmptyRecycleBin(IntPtr.Zero, null, ...)` 清空所有盘符回收站（与 `SHQueryRecycleBin(null,…)` 范围一致）；但从扫描到执行期间新进入回收站的文件会被一并清空，且不在预览清单内；清空后 `_recycle.Query()` 失败时按清空前总量记账。
- **影响**：不可恢复地清空预览外文件；释放量高估。
- **修复建议**：执行前重新查询数量并在确认弹窗提示"含扫描后新增项"；清空后查询失败时把释放量标记为"未知"而非用清空前总量。

### M-5　管理员级"清空备用列表/文件缓存"影响全机进程，确认文案弱化了影响

- **位置**：`src\QingJing.Core\MemoryReleaser.cs:382-401`、`src\QingJing.App\ShellCanvas.Modals.cs:603-637`
- **证据**：管理员模式 `NtSetSystemInformation(80,4)` 与 `SetSystemFileCacheSize(-1,-1,0)` 丢弃全系统备用页与文件缓存，影响**所有**运行中程序（含游戏），后续访问可能大量缺页。现有 `AdminPurgeConfirm` 弹窗每次释放都询问（已较好），但文案仅写"系统会自动重建"。
- **影响**：管理员模式下可能造成全机短时卡顿，与"轻量/不打扰"定位存在张力。
- **修复建议**：在确认弹窗明确写出"丢弃全机缓存，其他程序（含游戏）可能短时变慢"，并考虑提供"本次跳过系统级回收"的细粒度开关。

---

## 三、低优先级 / 建议改进

- **L-1　`LoadHistory` 加载时不截断到 100 条**：`Storage.cs:158-186`。仅 `SaveHistory` 截断，手工编辑/旧文件可超过上限。建议加载时也截断。
- **L-2　`IsInAllowedWindowsArea` 用真实系统目录而非 `_env.WindowsDir`**：`SafetyValidator.cs:288-306`。测试替身与运行时语义不一致，削弱可测试性。建议改为实例方法，统一使用 `_env.WindowsDir`。
- **L-3　`CheckDirectory` 白名单双向检查过度跳过**：`SafetyValidator.cs:247-251`。若白名单为 `…\Temp\a\b`，其祖先 `…\Temp\a` 整支被跳过。保守但少清理；建议仅单向（候选在白名单内才跳过），或文档说明。
- **L-4　回收站"失败"用例为弱测试**：`TestRunner.cs:423-426`。名为"回收站：失败时不报成功"的用例复用已被清空的 `fake`，未构造 `Empty` 返回 `false`，也未断言 `Error`/`RecycleFailed`。建议补一个失败返回 `false` 的 Fake。
- **L-5　关键防护路径缺自动化测试**：`TestRunner.cs` 未断言删除确实走 `SetFileInformationByHandle`（无 `usedHandle` 标记），未覆盖"扫描后祖先目录换 junction"、PID 复用、会话过滤、UWP 场景。建议注入桩点补用例。
- **L-6　审计字段以 tab 分隔，路径含 tab 会破坏结构**：`CleanEngine.cs:108, 145, 192, 219` 等。路径来自文件系统，理论上可含制表符。建议对字段做转义/替换。
- **L-7　UI 滚动阈值硬编码**：`ShellCanvas.cs:621-632` 用 `p.Y < 390`、`p.X < _w-400` 划分滚动区域，不同视口下与卡片实际位置不符，可能出现"滚白名单还是滚设置"的错乱。建议按实际卡片矩形计算。
- **L-8　每帧 `new UiPainter` 并重建字体**：`ShellCanvas.cs:1325, 1345`、`UiPainter.cs:46-57`。轻量性取舍，实测空闲 CPU 低，可接受；若追求极致可缓存绘制器。
- **L-9　"跟随系统主题"不监听 `WM_SETTINGCHANGE`**：`Theme.cs:235-257`。运行中系统主题变化不自动跟随，需重启或手动切换。建议监听设置变更消息。
- **L-10　`ResolvePortableDirectory` 两目录都不可写仍返回首选**：`Storage.cs:85-92`。后续保存持续失败（虽有 `ShowFatal` 兜底）。建议返回可诊断结果并提示用户。
- **L-11　`DrawToast` 字体与 UI 测量口径不一致（次要）**：`ShellCanvas.Modals.cs` 缩放时用 GDI+（`ForceGdiPlus=true`）绘制文字，但 `UiPainter.TextWidth` 始终用 GDI（`TextRenderer`）测量，缩放后按钮内文字居中可能偏移。影响有限。

---

## 四、已确认安全的部分（逐项复核通过）

1. **路径归一化与边界**（`SafetyValidator.cs:168-204`）：拒绝相对路径、UNC、`\\?\`/设备路径、ADS（`file:stream`）；`Path.GetFullPath` 消解 `..` 后重新判界（`C:\Windows\Temp\..\System32\evil.dll` → 越界拒绝）；`IsSameOrUnder` 加 `\` 前缀避免 `C:\Temp` 误伤 `C:\TempEvil`；尾随点/空格规范化；大小写不敏感；8.3 短名不匹配允许根。测试覆盖充分。
2. **7 天规则**（`SafetyValidator.cs:227-228`）：统一转 UTC 后比较，跨 DST 无 1 小时误差；恰好 7 天放行、6 天 23 小时跳过（测试覆盖）。
3. **扫描期防护**（`ScanEngine.cs:176-207`、`SafetyValidator.cs:209-255, 347-393`）：根目录重解析点检查；子目录 `CheckDirectory` 拒绝 ReparsePoint/System；文件 `CheckFile` 拒绝目录/ReparsePoint/System；Git（`.git` 目录与文件、逐级向上、带锁 +3 秒 TTL）；云同步、个人目录、程序目录、自身数据目录、Windows 关键目录、联想厂商目录、白名单逐项生效。流式枚举 + 每类 50000 上限，不整树载入。
4. **删除瞬间防护**（`CleanEngine.cs:350-405`）：`CreateFileW` 以 `DELETE|GENERIC_READ` + `FILE_SHARE_NONE` + `FILE_FLAG_OPEN_REPARSE_POINT` 独占打开；同句柄 `GetFinalPathNameByHandle` 复核最终路径仍在允许根内（可拦下祖先被换 junction 的场景）；`GetFileInformationByHandle` 复核非目录/非重解析/非系统属性且大小与修改时间一致；`SetFileInformationByHandle(FileDispositionInfo=4)` 标记删除、关句柄由内核完成。**已移除按路径 `File.Delete` 回退**，消除残余 TOCTOU；不支持句柄删除的文件直接跳过并记 `HandleDeleteUnsupported`。前轮 H-1/H-2/M-4 修复有效。
5. **确认与默认选择**（`CleanEngine.cs:46-51, 236-242`、`Models.cs:199-217`）：`UserConfirmed!=true` 直接抛异常且文件保留；高风险需 `HighRiskAcknowledged`；默认仅 4 个低风险类，中高风险默认不选；试运行只做占用探测、写 `WOULD_DELETE`、不删除。
6. **内存释放不结束进程**：全量检索确认生产代码**无** `TerminateProcess`/`PROCESS_TERMINATE`/`Process.Kill`/`CloseMainWindow`（`Kill` 仅出现在测试代码，用于清理测试自身启动的 `ping.exe`）。`OpenProcess` 仅申请 `PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA`（`MemoryReleaser.cs:350`），只调用 `EmptyWorkingSet`；自身进程仅 GC + `EmptyWorkingSet`。
7. **内存候选保护**（`MemoryReleaser.cs:26-39, 145-154, 223-273, 324-364`）：PID≤4、自身、系统关键名单、厂商名单、用户保护名单、前台 PID、可见窗口 PID、Session 0/跨会话均被排除并计数；执行前按 PID+进程名+**创建时间**+会话+前台+可见窗口逐项复核，防 PID 复用；保护名单先校验原始输入再规范化（拒绝冒号洗白/通配符/控制字符）。常规窗口化/全屏游戏受"可见窗口"保护。
8. **管理员模式**（`MemoryReleaser.cs:41-52, 204-221, 382-431`、`ShellCanvas.cs:1010-1113`）：manifest 为 `asInvoker`，不静默提权；需用户点说明弹窗并经 UAC 重启；`EnablePrivilege` 启用 `SeProfileSingleProcessPrivilege`/`SeIncreaseQuotaPrivilege`；系统级回收有独立确认弹窗且每次询问；结果按 `StandbyListPurged`/`FileCacheTrimmed` **实际值**生成（含"未生效"分支）；重启正确透传 `--data-dir`。前轮 M-3 修复有效。
9. **持久化与审计**（`Storage.cs`）：临时文件 + `File.Replace(tmp,path,bak,true)` 原子替换，替换失败原文件不动、不先删原文件；`.tmp` 在 finally 清理；损坏配置隔离为 `.corrupt-*` 后回落默认；白名单/保护进程加载时清洗；审计对 `\r\n` 转义防日志注入。前轮 M-3 修复有效。
10. **隐私与轻量**：manifest `PerMonitorV2`、无网络库调用、无注册表写（只读 `AppsUseLightTheme`）、无开机自启/服务/后台常驻；数据仅写便携目录或 `%LOCALAPPDATA%\QingJing\data`；单文件 exe 约 219.5 KB，与文档一致。
11. **测试覆盖**（`docs\test-report.txt`，116 passed / 0 failed）：覆盖路径边界、7 天边界、各类目录保护、Git、白名单、默认勾选、未确认拒绝、试运行、占用/变化/越界、目录伪装、保护名单输入校验、审计、内存计划排序与保护、释放不结束子进程等。

---

## 五、与前两轮报告的关系

- **复核确认已修复且有效**：前轮 H-1（句柄 DELETE 权限）、H-2（回退未复核）、M-1（错误码区分）、M-2（最终路径复核）、M-3（原子替换先删原文件）、保护名单校验顺序、目录候选拒绝、Git 缓存锁、README/安全说明表述修正、Toast 字体释放、字号放大等。
- **本次新发现**：H-1（弹窗缩放坐标空间不一致——前两轮均未发现，因截图不覆盖缩放路径）。
- **前轮修复不完整**：H-2（UWP 进程保护，`EnumWindows` 无法覆盖窗口归属宿主场景）。
- **前轮已提、本次复核仍存在**：M-1（会话过滤边界）、M-2（中风险确认闸门）、M-4（回收站一致性）、L-3、L-4、L-5、L-9 等。

---

## 六、验证记录与限制

- **只读静态审阅**：逐文件阅读全部源码、三份指定文档、既有审查报告与测试报告；未修改任何源码、配置、`dist` 或用户文件，仅新增本报告。
- **危险 API 全量检索**：对 `src` 全目录检索 `TerminateProcess|PROCESS_TERMINATE|.Kill(|CloseMainWindow|NtSetSystemInformation|SetSystemFileCacheSize|EmptyWorkingSet|File.Delete|Directory.Delete|SetFileInformationByHandle|CreateFileW`，确认终止类 API 仅存在于测试代码，生产代码只申请最小句柄权限。
- **测试复跑受限**：尝试在 `%TEMP%` 独立编译 `QingJing.Core` + `TestRunner` 并运行，被环境安全策略拦截（禁止 `csc.exe` 编译任意 C# 代码）。按规则不重试、不绕过。因此本次**未独立复跑测试**；"116 passed / 0 failed" 来自项目自带 `docs\test-report.txt`（时间 2026-12-20 22:22:36），未独立验证。
- **未运行的验证**：`scripts\measure.ps1` 未执行，启动时间/空闲内存/CPU/释放量等实测数据未独立复核；GUI 未运行，H-1 弹窗坐标错位为静态推算，H-2 的 UWP 场景未实机验证。
- **交付物体积**：`dist\QingJing.exe` = 224,768 字节（219.5 KB），与 README/performance.txt 一致。

---

## 七、修复优先级建议

1. **先实测确认 H-1**：在 1366×768@100% 与 1920×1080@175% 下打开大弹窗（如"释放候选""清理记录"），逐一点击底部按钮，确认可见位置与热区是否错位；若错位，按 H-1 建议统一坐标空间并补 `k<1` 的预览与命中测试。
2. **处理 H-2**：补 WindowsApps/UWP 进程排除，或修正文档承诺，避免"游戏受保护"的绝对表述。
3. 再处理 M-1/M-2/M-3/M-4/M-5（会话 fail-closed、中风险确认闸门、审计不可写提示、回收站一致性、管理员影响文案）。
4. 最后统一清理 L 系列低优先级项，并补齐 L-4/L-5 的测试缺口，然后重新 `scripts\build.ps1 -WithTests` 并更新截图与实测数据。
