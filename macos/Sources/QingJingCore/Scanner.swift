import Foundation

public struct ScanResult {
    public let categories: [ScanCategory]
    public var totalBytes: Int64 { categories.reduce(0) { $0 + $1.totalBytes } }
    public var totalFiles: Int { categories.reduce(0) { $0 + $1.files.count } }
    public var defaultSelected: Set<CategoryKind> {
        Set(categories.filter { $0.defaultSelected && !$0.files.isEmpty }.map { $0.kind })
    }
}

public enum Scanner {
    public static let maxFilesPerCategory = 5000

    public static func definitions(env: SafetyEnvironment) -> [ScanCategory] {
        return [
            ScanCategory(kind: .userTemp, title: "用户临时文件",
                          explanation: "当前用户的临时目录，程序退出后通常不再需要；最近 7 天修改的文件会保留",
                          rootPaths: [env.temporary.path], risk: .low, defaultSelected: true, isTrash: false, files: [], skippedCount: 0),
            ScanCategory(kind: .appCache, title: "应用缓存",
                          explanation: "第三方应用在 ~/Library/Caches 下的缓存（跳过 Apple 系统缓存与应用支持数据）",
                          rootPaths: [env.caches.path], risk: .low, defaultSelected: true, isTrash: false, files: [], skippedCount: 0),
            ScanCategory(kind: .logs, title: "日志文件",
                          explanation: "用户级日志 ~/Library/Logs，删掉不影响程序运行，但保留有助于排查问题",
                          rootPaths: [env.logs.path], risk: .medium, defaultSelected: false, isTrash: false, files: [], skippedCount: 0),
            ScanCategory(kind: .trash, title: "废纸篓",
                          explanation: "废纸篓中的文件（删除后不可恢复，默认不勾选，需单独确认）",
                          rootPaths: [env.trash.path], risk: .high, defaultSelected: false, isTrash: true, files: [], skippedCount: 0)
        ]
    }

    public static func scan(env: SafetyEnvironment, whitelist: [URL] = [], progress: ((String) -> Void)? = nil) -> ScanResult {
        let fm = FileManager.default
        var result: [ScanCategory] = []
        for var cat in definitions(env: env) {
            var found: [CandidateFile] = []
            var skipped = 0
            for rootPath in cat.rootPaths {
                progress?("正在扫描：\(cat.title)")
                let rootURL = URL(fileURLWithPath: rootPath, isDirectory: true)
                guard fm.fileExists(atPath: rootURL.path) else { continue }
                let keys: [URLResourceKey] = [.isRegularFileKey, .isSymbolicLinkKey, .isPackageKey, .fileSizeKey, .contentModificationDateKey]
                guard let enumerator = fm.enumerator(at: rootURL, includingPropertiesForKeys: keys,
                                                     options: [.skipsPackageDescendants], errorHandler: { _, _ in true }) else { continue }
                var count = 0
                while let item = enumerator.nextObject() as? URL {
                    if count >= maxFilesPerCategory { break }
                    // 对目录只做保护性跳过（符号链接目录、Git 仓库、应用包不进入）
                    var isDir: ObjCBool = false
                    if fm.fileExists(atPath: item.path, isDirectory: &isDir), isDir.boolValue {
                        let lower = item.path.lowercased()
                        if lower.hasSuffix("/.git") || lower.hasSuffix(".app") || lower.contains("/.git/") {
                            enumerator.skipDescendants()
                        }
                        continue
                    }
                    let check = validateFile(item, under: rootURL, env: env, whitelist: whitelist)
                    if !check.allowed {
                        skipped += 1
                        continue
                    }
                    do {
                        let v = try item.resourceValues(forKeys: Set(keys))
                        let size = Int64(v.fileSize ?? 0)
                        let modified = v.contentModificationDate ?? Date.distantPast
                        found.append(CandidateFile(path: item.path, size: size, modified: modified))
                        count += 1
                    } catch {
                        skipped += 1
                    }
                }
            }
            // 废纸篓中的文件由“废纸篓”类别统一处理，不与其它类别交叉；按路径去重
            var seen = Set<String>()
            found = found.filter { seen.insert($0.path).inserted }
            cat.files = found
            cat.skippedCount = skipped
            result.append(cat)
        }
        return ScanResult(categories: result)
    }
}