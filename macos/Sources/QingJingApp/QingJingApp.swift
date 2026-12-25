import SwiftUI
import AppKit
import QingJingCore

enum Page: String, CaseIterable, Identifiable {
    case clean, memory, settings
    var id: String { rawValue }
    var title: String {
        switch self {
        case .clean: return "垃圾清理"
        case .memory: return "内存释放"
        case .settings: return "记录与设置"
        }
    }
    var icon: String {
        switch self {
        case .clean: return "trash"
        case .memory: return "memorychip"
        case .settings: return "gearshape"
        }
    }
}

func fmtBytes(_ b: Int64) -> String {
    return ByteCountFormatter.string(fromByteCount: b, countStyle: .file)
}

func riskText(_ r: RiskLevel) -> String {
    switch r {
    case .low: return "低风险"
    case .medium: return "中风险"
    case .high: return "高风险"
    }
}

func riskColor(_ r: RiskLevel) -> Color {
    switch r {
    case .low: return .green
    case .medium: return .orange
    case .high: return .red
    }
}

struct ContentView: View {
    @State private var page: Page? = .clean
    @State private var env = SafetyEnvironment.live()
    @State private var whitelist: [URL] = []
    @State private var dryRun = false

    // 清理
    @State private var scan: ScanResult? = nil
    @State private var selection = Set<CategoryKind>()
    @State private var ackTrash = false
    @State private var scanning = false
    @State private var status = "点击「开始扫描」查看可清理的缓存与临时文件。"
    @State private var lastReportText = ""
    @State private var showCleanConfirm = false

    // 内存
    @State private var snapshot = MemoryMonitor.snapshot()
    @State private var memNote = "只读取内存状态；释放不会结束任何程序。"
    @State private var memBusy = false
    @State private var showPurgeConfirm = false

    var body: some View {
        NavigationSplitView {
            List(Page.allCases, selection: $page) { p in
                Label(p.title, systemImage: p.icon).tag(p)
            }
            .listStyle(.sidebar)
            .navigationSplitViewColumnWidth(min: 190, ideal: 200, max: 240)
        } detail: {
            Group {
                switch page ?? .clean {
                case .clean: cleanView
                case .memory: memoryView
                case .settings: settingsView
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .topLeading)
            .background(Color(nsColor: .windowBackgroundColor))
        }
        .frame(minWidth: 920, minHeight: 620)
    }

    // MARK: - 垃圾清理

    private var cleanView: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                HStack {
                    VStack(alignment: .leading, spacing: 4) {
                        Text("垃圾清理").font(.largeTitle.bold())
                        Text("只处理明确可再生的缓存与临时文件；默认只勾选低风险项。")
                            .foregroundColor(.secondary)
                    }
                    Spacer()
                    Button(scanning ? "正在扫描…" : "开始扫描") { startScan() }
                        .buttonStyle(.borderedProminent)
                        .disabled(scanning)
                }
                HStack(spacing: 12) {
                    Toggle("试运行（只报告，不删除）", isOn: $dryRun)
                    Spacer()
                    if let s = scan {
                        Text("共 \(s.totalFiles) 个文件 · 约 \(fmtBytes(s.totalBytes))").foregroundColor(.secondary)
                    }
                }
                Text(status).font(.callout).foregroundColor(.secondary)

                if let s = scan {
                    ForEach(s.categories) { cat in
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                Toggle(isOn: binding(for: cat.kind)) {
                                    Text(cat.title).font(.headline)
                                }
                                .toggleStyle(.checkbox)
                                Spacer()
                                Text(riskText(cat.risk))
                                    .font(.caption.bold())
                                    .padding(.horizontal, 8).padding(.vertical, 3)
                                    .background(riskColor(cat.risk).opacity(0.15))
                                    .foregroundColor(riskColor(cat.risk))
                                    .clipShape(Capsule())
                                Text(fmtBytes(cat.totalBytes)).font(.callout.monospacedDigit())
                                Text("\(cat.files.count) 个").font(.caption).foregroundColor(.secondary)
                            }
                            Text(cat.explanation).font(.callout).foregroundColor(.secondary)
                            Text("路径范围：" + cat.rootPaths.joined(separator: "，"))
                                .font(.caption).foregroundColor(.secondary)
                            if cat.skippedCount > 0 {
                                Text("已自动跳过 \(cat.skippedCount) 个不允许清理的文件（受保护目录 / 7 天内修改 / 符号链接等）")
                                    .font(.caption).foregroundColor(.secondary)
                            }
                            if cat.isTrash {
                                Toggle("我确认清空废纸篓（删除后不可恢复）", isOn: $ackTrash)
                                    .font(.callout)
                            }
                        }
                        .padding(14)
                        .background(Color(nsColor: .controlBackgroundColor))
                        .clipShape(RoundedRectangle(cornerRadius: 12))
                    }
                    HStack {
                        Spacer()
                        Button(dryRun ? "试运行所选" : "清理所选") { showCleanConfirm = true }
                            .buttonStyle(.borderedProminent)
                            .disabled(selection.isEmpty || (selection.contains(.trash) && !ackTrash))
                    }
                }
                if !lastReportText.isEmpty {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("上次结果").font(.headline)
                        Text(lastReportText).font(.callout)
                    }
                    .padding(14)
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .background(Color(nsColor: .controlBackgroundColor))
                    .clipShape(RoundedRectangle(cornerRadius: 12))
                }
            }
            .padding(24)
        }
        .alert("确认清理", isPresented: $showCleanConfirm) {
            Button("取消", role: .cancel) {}
            Button(dryRun ? "开始试运行" : "确认清理", role: .destructive) { runClean() }
        } message: {
            Text(confirmMessage())
        }
    }

    private func binding(for kind: CategoryKind) -> Binding<Bool> {
        return Binding(get: { selection.contains(kind) }, set: { on in
            if on { selection.insert(kind) } else { selection.remove(kind) }
        })
    }

    private func confirmMessage() -> String {
        guard let s = scan else { return "" }
        let chosen = s.categories.filter { selection.contains($0.kind) }
        let files = chosen.reduce(0) { $0 + $1.files.count }
        let bytes = chosen.reduce(Int64(0)) { $0 + $1.totalBytes }
        let names = chosen.map { "\($0.title)（\(riskText($0.risk))，\(fmtBytes($0.totalBytes))）" }.joined(separator: "、")
        let mode = dryRun ? "本次为试运行，不会删除任何文件。" : "将永久删除以下缓存/临时文件（不删除任何目录，逐个文件复核后删除）："
        return mode + "\n" + names + "\n合计 \(files) 个文件，约 \(fmtBytes(bytes))。"
    }

    private func startScan() {
        scanning = true
        status = "正在扫描…"
        lastReportText = ""
        let envCopy = env
        let wl = whitelist
        DispatchQueue.global(qos: .userInitiated).async {
            let r = Scanner.scan(env: envCopy, whitelist: wl, progress: { msg in
                DispatchQueue.main.async { status = msg }
            })
            DispatchQueue.main.async {
                scan = r
                selection = r.defaultSelected
                ackTrash = false
                scanning = false
                status = "扫描完成：共 \(r.totalFiles) 个文件，约 \(fmtBytes(r.totalBytes))。请确认后清理。"
            }
        }
    }

    private func runClean() {
        guard let s = scan else { return }
        let request = CleanRequest(selectedKinds: selection, userConfirmed: true,
                                   acknowledgedHighRisk: ackTrash && selection.contains(.trash), dryRun: dryRun)
        let envCopy = env
        let wl = whitelist
        status = "正在处理…"
        DispatchQueue.global(qos: .userInitiated).async {
            do {
                let audit = envCopy.home.appendingPathComponent("Library/Application Support/QingJing/audit.log")
                let rep = try Cleaner.execute(scan: s, request: request, env: envCopy, whitelist: wl, auditLog: audit)
                DispatchQueue.main.async {
                    let count = rep.dryRun ? rep.wouldDeleteCount : rep.deletedCount
                    let bytes = rep.dryRun ? rep.wouldDeleteBytes : rep.deletedBytes
                    lastReportText = (rep.dryRun ? "试运行：可清理" : "已清理") + " \(count) 个文件，释放 \(fmtBytes(bytes))；跳过 \(rep.skipped.count) 个（\(skipSummary(rep)))"
                    status = "完成。"
                    scan = nil
                    selection = []
                }
            } catch {
                DispatchQueue.main.async { status = "清理被拒绝：\(error)" }
            }
        }
    }

    private func skipSummary(_ rep: CleanReport) -> String {
        var counts: [String: Int] = [:]
        for item in rep.skipped { counts[item.reason, default: 0] += 1 }
        return counts.map { "\($0.key) ×\($0.value)" }.sorted().joined(separator: "，")
    }

    // MARK: - 内存释放

    private var memoryView: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                Text("内存释放").font(.largeTitle.bold())
                Text("只请求系统回收可回收缓存，绝不结束正在运行的程序或游戏，不修改虚拟内存设置。")
                    .foregroundColor(.secondary)
                HStack(spacing: 14) {
                    metricCard("总内存", fmtBytes(snapshot.total))
                    metricCard("已用", fmtBytes(snapshot.used) + "（\(String(format: "%.1f", snapshot.usedPercent))%）")
                    metricCard("可用", fmtBytes(snapshot.available))
                }
                ProgressView(value: snapshot.usedPercent, total: 100).tint(.blue)
                HStack(spacing: 12) {
                    Button("刷新") { snapshot = MemoryMonitor.snapshot() }
                    Button("安全释放内存…") { showPurgeConfirm = true }
                        .buttonStyle(.borderedProminent)
                        .disabled(memBusy)
                }
                Text(memNote).font(.callout).foregroundColor(.secondary)
            }
            .padding(24)
        }
        .alert("确认释放内存", isPresented: $showPurgeConfirm) {
            Button("取消", role: .cancel) {}
            Button("继续", role: .destructive) { runPurge() }
        } message: {
            Text("将请求 macOS 自带的 purge 工具回收系统可回收缓存，系统会弹出管理员授权框（不静默提权）。不会结束任何程序，也不会修改虚拟内存设置。")
        }
    }

    private func metricCard(_ title: String, _ value: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title).font(.caption).foregroundColor(.secondary)
            Text(value).font(.title2.bold().monospacedDigit())
        }
        .padding(14)
        .frame(maxWidth: .infinity, alignment: .leading)
        .background(Color(nsColor: .controlBackgroundColor))
        .clipShape(RoundedRectangle(cornerRadius: 12))
    }

    private func runPurge() {
        memBusy = true
        memNote = "等待系统授权并回收中…"
        DispatchQueue.global(qos: .userInitiated).async {
            let res = MemoryMonitor.release(purge: true)
            DispatchQueue.main.async {
                snapshot = res.after
                memBusy = false
                let delta = res.freedBytes
                let sign = delta >= 0 ? "+" : ""
                memNote = "\(res.note) 可用内存变化：\(sign)\(fmtBytes(abs(delta)))。"
            }
        }
    }

    // MARK: - 记录与设置

    private var settingsView: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                Text("记录与设置").font(.largeTitle.bold())
                VStack(alignment: .leading, spacing: 10) {
                    Text("排除目录（白名单）").font(.headline)
                    Text("列表中的目录及其子目录永远不会被扫描或清理。").font(.callout).foregroundColor(.secondary)
                    ForEach(whitelist, id: \.self) { w in
                        HStack {
                            Text(w.path).font(.callout)
                            Spacer()
                            Button("移除") { whitelist.removeAll { $0 == w } }
                        }
                    }
                    Button("添加排除目录…") { chooseWhitelistFolder() }
                }
                .padding(14)
                .frame(maxWidth: .infinity, alignment: .leading)
                .background(Color(nsColor: .controlBackgroundColor))
                .clipShape(RoundedRectangle(cornerRadius: 12))
                Text("清理记录与逐文件审计日志保存在 ~/Library/Application Support/QingJing/audit.log。")
                    .font(.callout).foregroundColor(.secondary)
            }
            .padding(24)
        }
    }

    private func chooseWhitelistFolder() {
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.allowsMultipleSelection = true
        panel.prompt = "排除此目录"
        if panel.runModal() == .OK {
            for url in panel.urls where !whitelist.contains(url) {
                whitelist.append(url)
            }
        }
    }
}

@main
struct QingJingMacApp: App {
    var body: some Scene {
        WindowGroup("轻净控制台") {
            ContentView()
        }
    }
}