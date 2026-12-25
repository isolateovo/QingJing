# 轻净控制台 · macOS 版（SwiftUI 原生）

> **重要状态说明**：本目录是在 Windows 机器上编写的 macOS 原生 Swift 源码包，**当前环境没有 macOS / Xcode，无法在这里编译、运行或实机测试**。请先在 Mac 上执行 `swift test`（单元测试）并确认全部通过后，再用 `./build-mac.sh` 构建 `.app`。在未实机验证前，请只用于试运行或查看，不要把它当成已验收的清理工具。

## 为什么单独做原生版
- macOS 与 Windows 的内存 / 缓存机制完全不同，直接把 Windows 逻辑搬过来既不安全也不可靠。
- 原生 SwiftUI / AppKit 体积小、启动快、天然符合 macOS 视觉与交互（侧边栏、圆角卡片、系统控件、浅 / 深色自动适配、Retina 高 DPI）。
- 依赖：macOS 13+、Xcode 命令行工具（`xcode-select --install`），无第三方依赖。

## 安全设计（与 Windows 版同等级，甚至更保守）
1. **只清理 4 类可再生位置**：用户临时目录、第三方应用缓存（`~/Library/Caches`，自动跳过 `com.apple.*`）、用户日志（`~/Library/Logs`，默认不勾选）、废纸篓（高风险，默认不勾选且必须单独勾选确认）。
2. **排除规则**：不处理桌面 / 文稿 / 下载 / 图片 / 影片 / 音乐、iCloud 与 CloudDocs、Application Support、`/Applications`、`/System`、`/Library`、`/usr`、`/bin`、`/sbin`；跳过 `.git` 仓库和 `node_modules`、`.app` 应用包、符号链接、非普通文件、最近 7 天内修改的文件、白名单目录。
3. **确认流程**：扫描只读 → 预览（每类显示路径范围、大小、风险、说明）→ 用户确认弹窗（列出将清理的类别与数量）→ 删除前逐文件重新执行全部校验（路径边界、受保护目录、白名单、Git、符号链接、大小与修改时间未变化、`O_EXLOCK` 独占打开检测占用）→ 只删除单个普通文件，从不递归删除目录。
4. **可选试运行**：只报告将删除的文件，不删除。
5. **审计日志**：逐文件写入 `~/Library/Application Support/QingJing/audit.log`（DELETED / WOULD_DELETE）。
6. **内存释放**：只读读取 `host_statistics64` 内存状态；释放时**不结束任何进程、不修改虚拟内存 / swap 设置**，仅在用户点击并确认后由系统弹出管理员授权框调用 macOS 自带的 `/usr/sbin/purge` 回收可回收缓存；取消授权则不做任何更改。
7. **不联网、无遥测、无后台常驻、不写启动项、不清理注册表类数据**。

## 测试用例（`Tests/QingJingCoreTests/CoreTests.swift`，共 14 项）
最近 7 天文件拒绝、旧临时文件放行、文稿目录保护、白名单拒绝、Git 仓库拒绝、符号链接拒绝、Apple 系统缓存跳过、默认只选低风险、未确认直接报错且不删除、高风险（废纸篓）未二次确认拒绝、试运行不删除、真实清理只删清单内文件、扫描后文件变化跳过、内存快照数值合理。

## 在 Mac 上构建与运行
```bash
cd macos
swift test                 # 先跑单元测试
./build-mac.sh             # 测试通过后构建 dist/QingJing.app
open dist/QingJing.app
```
若打开时被 Gatekeeper 拦截：右键 → 打开，或执行 `xattr -dr com.apple.quarantine dist/QingJing.app`（仅本机 ad-hoc 签名，未公证）。

## 目录结构
```
macos/
├─ Package.swift
├─ build-mac.sh
├─ README-MAC.md
├─ Sources/QingJingCore/    Models.swift / Safety.swift / Scanner.swift / Cleaner.swift / Memory.swift
├─ Sources/QingJingApp/     QingJingApp.swift（SwiftUI 三栏侧边栏界面）
└─ Tests/QingJingCoreTests/ CoreTests.swift
```