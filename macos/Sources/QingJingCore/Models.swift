import Foundation

public enum RiskLevel: Int, Codable, Comparable {
    case low = 0, medium = 1, high = 2
    public static func < (a: RiskLevel, b: RiskLevel) -> Bool { a.rawValue < b.rawValue }
}

public enum CategoryKind: String, Codable, CaseIterable {
    case userTemp, appCache, logs, trash
}

public struct CandidateFile: Codable, Hashable {
    public let path: String
    public let size: Int64
    public let modified: Date
    public init(path: String, size: Int64, modified: Date) {
        self.path = path; self.size = size; self.modified = modified
    }
}

public struct ScanCategory: Codable, Identifiable {
    public var id: String { kind.rawValue }
    public let kind: CategoryKind
    public let title: String
    public let explanation: String
    public let rootPaths: [String]
    public let risk: RiskLevel
    public let defaultSelected: Bool
    public let isTrash: Bool
    public var files: [CandidateFile]
    public var totalBytes: Int64 { files.reduce(0) { $0 + $1.size } }
    public var skippedCount: Int
}

public struct CleanRequest {
    public let selectedKinds: Set<CategoryKind>
    public let userConfirmed: Bool
    public let acknowledgedHighRisk: Bool
    public let dryRun: Bool
    public init(selectedKinds: Set<CategoryKind>, userConfirmed: Bool, acknowledgedHighRisk: Bool, dryRun: Bool) {
        self.selectedKinds = selectedKinds
        self.userConfirmed = userConfirmed
        self.acknowledgedHighRisk = acknowledgedHighRisk
        self.dryRun = dryRun
    }
}

public struct CleanReport {
    public var deletedCount: Int = 0
    public var deletedBytes: Int64 = 0
    public var wouldDeleteCount: Int = 0
    public var wouldDeleteBytes: Int64 = 0
    public var skipped: [(path: String, reason: String)] = []
    public var dryRun: Bool = false
}

public struct AppSettings: Codable {
    public var whitelist: [String] = []
    public var dryRun: Bool = false
    public init() {}
}