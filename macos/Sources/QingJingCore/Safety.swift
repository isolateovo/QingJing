import Foundation

/// 安全校验环境：所有受保护目录、时间规则都从这里取，便于在测试中替换为沙箱路径。
public struct SafetyEnvironment {
    public let home: URL
    public let temporary: URL
    public let now: Date
    public let minAge: TimeInterval

    public init(home: URL, temporary: URL, now: Date = Date(), minAge: TimeInterval = 7 * 24 * 3600) {
        self.home = home.standardizedFileURL
        self.temporary = temporary.standardizedFileURL
        self.now = now
        self.minAge = minAge
    }

    public static func live() -> SafetyEnvironment {
        let home = FileManager.default.homeDirectoryForCurrentUser
        let tmp = URL(fileURLWithPath: NSTemporaryDirectory(), isDirectory: true)
        return SafetyEnvironment(home: home, temporary: tmp)
    }

    private func dir(_ name: String) -> URL {
        return FileManager.default.urls(for: .userDirectory, in: .userDomainMask).first?.appendingPathComponent(name)
            ?? home.appendingPathComponent(name)
    }

    public var desktop: URL { home.appendingPathComponent("Desktop") }
    public var documents: URL { home.appendingPathComponent("Documents") }
    public var downloads: URL { home.appendingPathComponent("Downloads") }
    public var pictures: URL { home.appendingPathComponent("Pictures") }
    public var movies: URL { home.appendingPathComponent("Movies") }
    public var music: URL { home.appendingPathComponent("Music") }
    public var iCloud: URL { home.appendingPathComponent("Library/Mobile Documents") }
    public var applicationSupport: URL { home.appendingPathComponent("Library/Application Support") }
    public var caches: URL { home.appendingPathComponent("Library/Caches") }
    public var logs: URL { home.appendingPathComponent("Library/Logs") }
    public var trash: URL { home.appendingPathComponent(".Trash") }
    public var applications: URL { URL(fileURLWithPath: "/Applications") }
    public var system: URL { URL(fileURLWithPath: "/System") }
    public var library: URL { URL(fileURLWithPath: "/Library") }
    public var usr: URL { URL(fileURLWithPath: "/usr") }
    public var bin: URL { URL(fileURLWithPath: "/bin") }
    public var sbin: URL { URL(fileURLWithPath: "/sbin") }

    /// 不允许删除/清理的目录（用户数据、云同步、程序、系统关键目录、自身数据目录）。
    public var protectedRoots: [URL] {
        return [desktop, documents, downloads, pictures, movies, music, iCloud, applicationSupport,
                applications, system, library, usr, bin, sbin,
                home.appendingPathComponent("Library/Mobile Documents/com~apple~CloudDocs")]
    }
}

public struct ValidationResult {
    public let allowed: Bool
    public let reason: String?
}

public enum SkipReason {
    public static let outsideRoot = "不在允许清理的目录范围内"
    public static let protectedDir = "位于受保护目录（用户文件 / 程序 / 系统 / 云同步）"
    public static let whitelist = "位于排除目录白名单"
    public static let github = "位于 Git 仓库或 node_modules 内"
    public static let appBundle = "位于应用程序包内"
    public static let appleCache = "属于系统自带缓存，交由系统管理"
    public static let symlink = "是符号链接，不跟随清理"
    public static let notRegular = "不是普通文件"
    public static let recent = "最近 7 天内修改过"
    public static let busy = "正在被其它程序占用"
    public static let changed = "扫描后文件发生变化"
}

private func normalized(_ path: String) -> String {
    var p = path
    while p.count > 1 && p.hasSuffix("/") { p.removeLast() }
    return p.lowercased()
}

public func isSameOrUnder(_ path: String, _ root: String) -> Bool {
    let p = normalized(path)
    let r = normalized(root)
    if p == r { return true }
    if r == "/" { return p.hasPrefix("/") }
    return p.hasPrefix(r + "/")
}

public func isStrictlyUnder(_ path: String, _ root: String) -> Bool {
    return normalized(path) != normalized(root) && isSameOrUnder(path, root)
}

private func isInsideGitRepo(_ path: String) -> Bool {
    let fm = FileManager.default
    var current = URL(fileURLWithPath: path).deletingLastPathComponent()
    for _ in 0..<24 {
        let git = current.appendingPathComponent(".git").path
        if fm.fileExists(atPath: git) { return true }
        let parent = current.deletingLastPathComponent()
        if parent.path == current.path { break }
        current = parent
    }
    return false
}

/// 对单个候选文件做安全校验：只允许清理指定根目录下的普通旧文件。
public func validateFile(_ file: URL, under root: URL, env: SafetyEnvironment, whitelist: [URL]) -> ValidationResult {
    let path = file.standardizedFileURL.path
    let rootPath = root.standardizedFileURL.path

    if !isStrictlyUnder(path, rootPath) {
        return ValidationResult(allowed: false, reason: SkipReason.outsideRoot)
    }
    for w in whitelist where isSameOrUnder(path, w.standardizedFileURL.path) {
        return ValidationResult(allowed: false, reason: SkipReason.whitelist)
    }
    for p in env.protectedRoots where isSameOrUnder(path, p.path) {
        return ValidationResult(allowed: false, reason: SkipReason.protectedDir)
    }
    let lower = path.lowercased()
    if lower.contains("/.git/") || lower.hasSuffix("/.git") || lower.contains("/node_modules/") {
        return ValidationResult(allowed: false, reason: SkipReason.github)
    }
    if lower.contains(".app/") || lower.hasSuffix(".app") {
        return ValidationResult(allowed: false, reason: SkipReason.appBundle)
    }
    let cachesPrefix = normalized(env.caches.path) + "/"
    if lower.hasPrefix(cachesPrefix) {
        let rel = String(lower.dropFirst(cachesPrefix.count))
        if rel.hasPrefix("com.apple.") {
            return ValidationResult(allowed: false, reason: SkipReason.appleCache)
        }
    }
    if isInsideGitRepo(path) {
        return ValidationResult(allowed: false, reason: SkipReason.github)
    }

    do {
        let values = try file.resourceValues(forKeys: [.isSymbolicLinkKey, .isRegularFileKey, .isPackageKey, .contentModificationDateKey])
        if values.isSymbolicLink == true {
            return ValidationResult(allowed: false, reason: SkipReason.symlink)
        }
        if values.isRegularFile != true || values.isPackage == true {
            return ValidationResult(allowed: false, reason: SkipReason.notRegular)
        }
        if let modified = values.contentModificationDate {
            if env.now.timeIntervalSince(modified) < env.minAge {
                return ValidationResult(allowed: false, reason: SkipReason.recent)
            }
        } else {
            return ValidationResult(allowed: false, reason: SkipReason.notRegular)
        }
    } catch {
        return ValidationResult(allowed: false, reason: SkipReason.notRegular)
    }
    return ValidationResult(allowed: true, reason: nil)
}