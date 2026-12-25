import Foundation
import Darwin

public enum CleanError: Error, CustomStringConvertible {
    case notConfirmed
    case highRiskNotAcknowledged
    public var description: String {
        switch self {
        case .notConfirmed: return "清理必须先经过用户确认（userConfirmed=true），已拒绝执行。"
        case .highRiskNotAcknowledged: return "包含高风险项目（废纸篓），必须单独确认后才能清理。"
        }
    }
}

public enum Cleaner {
    /// 尝试以独占方式打开文件，判断是否被其它程序占用（不读取内容）。
    private static func isBusy(_ path: String) -> Bool {
        let fd = open(path, O_RDONLY | O_EXLOCK | O_NONBLOCK)
        if fd < 0 { return true }
        close(fd)
        return false
    }

    /// 清理入口：未确认直接报错；每个文件在删除前重新执行全部安全校验。
    public static func execute(scan: ScanResult, request: CleanRequest, env: SafetyEnvironment,
                               whitelist: [URL] = [], auditLog: URL? = nil) throws -> CleanReport {
        if !request.userConfirmed { throw CleanError.notConfirmed }
        let chosen = scan.categories.filter { request.selectedKinds.contains($0.kind) }
        if chosen.contains(where: { $0.isTrash }) && !request.acknowledgedHighRisk {
            throw CleanError.highRiskNotAcknowledged
        }
        let fm = FileManager.default
        var report = CleanReport()
        report.dryRun = request.dryRun
        var auditLines: [String] = []

        for cat in chosen {
            for file in cat.files {
                let url = URL(fileURLWithPath: file.path)
                // 找到它所属的允许根目录
                let root = cat.rootPaths.map { URL(fileURLWithPath: $0, isDirectory: true) }
                    .first { isStrictlyUnder(url.path, $0.path) }
                guard let validRoot = root else {
                    report.skipped.append((file.path, SkipReason.outsideRoot)); continue
                }
                let v = validateFile(url, under: validRoot, env: env, whitelist: whitelist)
                if !v.allowed {
                    report.skipped.append((file.path, v.reason ?? "安全校验未通过")); continue
                }
                guard let values = try? url.resourceValues(forKeys: [.fileSizeKey, .contentModificationDateKey]),
                      let size = values.fileSize.map({ Int64($0) }),
                      let modified = values.contentModificationDate else {
                    report.skipped.append((file.path, SkipReason.changed)); continue
                }
                if size != file.size || abs(modified.timeIntervalSince(file.modified)) > 1.0 {
                    report.skipped.append((file.path, SkipReason.changed)); continue
                }
                if isBusy(file.path) {
                    report.skipped.append((file.path, SkipReason.busy)); continue
                }
                if request.dryRun {
                    report.wouldDeleteCount += 1
                    report.wouldDeleteBytes += size
                    auditLines.append("WOULD_DELETE\t\(file.path)\t\(size)")
                    continue
                }
                do {
                    // 只删除经过复核的单个普通文件，从不递归删除目录
                    try fm.removeItem(at: url)
                    report.deletedCount += 1
                    report.deletedBytes += size
                    auditLines.append("DELETED\t\(file.path)\t\(size)")
                } catch {
                    report.skipped.append((file.path, "删除失败：\(error.localizedDescription)"))
                }
            }
        }
        if let auditLog = auditLog {
            try? fm.createDirectory(at: auditLog.deletingLastPathComponent(), withIntermediateDirectories: true)
            let stamp = ISO8601DateFormatter().string(from: Date())
            let lines = auditLines.map { "\(stamp)\t\($0)" }.joined(separator: "\n") + (auditLines.isEmpty ? "" : "\n")
            if let data = lines.data(using: .utf8) {
                if let h = try? FileHandle(forWritingTo: auditLog) {
                    h.seekToEndOfFile(); h.write(data); try? h.close()
                } else {
                    try? data.write(to: auditLog)
                }
            }
        }
        return report
    }
}