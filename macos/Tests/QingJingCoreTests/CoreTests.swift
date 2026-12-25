import XCTest
@testable import QingJingCore

final class CoreTests: XCTestCase {
    private var sandbox: URL!
    private var env: SafetyEnvironment!
    private let fm = FileManager.default

    override func setUpWithError() throws {
        sandbox = fm.temporaryDirectory.appendingPathComponent("QingJingTests-\(UUID().uuidString)")
        try fm.createDirectory(at: sandbox.appendingPathComponent("home/Documents"), withIntermediateDirectories: true)
        try fm.createDirectory(at: sandbox.appendingPathComponent("home/Library/Caches"), withIntermediateDirectories: true)
        try fm.createDirectory(at: sandbox.appendingPathComponent("home/Library/Caches/com.example.app"), withIntermediateDirectories: true)
        try fm.createDirectory(at: sandbox.appendingPathComponent("home/Library/Caches/com.apple.Safari"), withIntermediateDirectories: true)
        try fm.createDirectory(at: sandbox.appendingPathComponent("tmp"), withIntermediateDirectories: true)
        env = SafetyEnvironment(home: sandbox.appendingPathComponent("home"),
                                temporary: sandbox.appendingPathComponent("tmp"))
    }

    override func tearDownWithError() throws {
        try? fm.removeItem(at: sandbox)
    }

    private func makeFile(_ url: URL, ageDays: Double = 30, contents: String = "x") throws {
        try fm.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try contents.data(using: .utf8)!.write(to: url)
        let date = Date().addingTimeInterval(-ageDays * 24 * 3600)
        try fm.setAttributes([.modificationDate: date], ofItemAtPath: url.path)
    }

    func testRecentFileRejected() throws {
        let f = env.temporary.appendingPathComponent("recent.tmp")
        try makeFile(f, ageDays: 2)
        let r = validateFile(f, under: env.temporary, env: env, whitelist: [])
        XCTAssertFalse(r.allowed)
        XCTAssertEqual(r.reason, SkipReason.recent)
    }

    func testOldTempFileAllowed() throws {
        let f = env.temporary.appendingPathComponent("old.tmp")
        try makeFile(f, ageDays: 30)
        let r = validateFile(f, under: env.temporary, env: env, whitelist: [])
        XCTAssertTrue(r.allowed)
    }

    func testDocumentsProtected() throws {
        let f = env.documents.appendingPathComponent("thesis.docx")
        try makeFile(f, ageDays: 30)
        let r = validateFile(f, under: env.documents, env: env, whitelist: [])
        XCTAssertFalse(r.allowed)
        XCTAssertEqual(r.reason, SkipReason.protectedDir)
    }

    func testWhitelistRejected() throws {
        let f = env.temporary.appendingPathComponent("keep/note.txt")
        try makeFile(f, ageDays: 30)
        let r = validateFile(f, under: env.temporary, env: env,
                             whitelist: [env.temporary.appendingPathComponent("keep")])
        XCTAssertFalse(r.allowed)
        XCTAssertEqual(r.reason, SkipReason.whitelist)
    }

    func testGitRepoRejected() throws {
        let repo = sandbox.appendingPathComponent("project/.git")
        try fm.createDirectory(at: repo, withIntermediateDirectories: true)
        let f = sandbox.appendingPathComponent("project/build/tmp.o")
        try makeFile(f, ageDays: 30)
        let r = validateFile(f, under: sandbox.appendingPathComponent("project"), env: env, whitelist: [])
        XCTAssertFalse(r.allowed)
        XCTAssertEqual(r.reason, SkipReason.github)
    }

    func testSymlinkRejected() throws {
        let target = sandbox.appendingPathComponent("home/Documents/thesis.docx")
        try makeFile(target, ageDays: 30)
        let link = env.temporary.appendingPathComponent("link.tmp")
        try fm.createSymbolicLink(at: link, withDestinationURL: target)
        let r = validateFile(link, under: env.temporary, env: env, whitelist: [])
        XCTAssertFalse(r.allowed)
        XCTAssertEqual(r.reason, SkipReason.symlink)
    }

    func testAppleCachesSkipped() throws {
        let f = env.caches.appendingPathComponent("com.apple.Safari/cache.db")
        try makeFile(f, ageDays: 30)
        let r = validateFile(f, under: env.caches, env: env, whitelist: [])
        XCTAssertFalse(r.allowed)
        XCTAssertEqual(r.reason, SkipReason.appleCache)
    }

    func testDefaultSelectionOnlyLowRisk() throws {
        let t = env.temporary.appendingPathComponent("old.tmp")
        let c = env.caches.appendingPathComponent("com.example.app/cache.bin")
        let l = env.logs.appendingPathComponent("app.log")
        try makeFile(t, ageDays: 30)
        try makeFile(c, ageDays: 30)
        try makeFile(l, ageDays: 30)
        let result = Scanner.scan(env: env)
        XCTAssertTrue(result.defaultSelected.contains(.userTemp))
        XCTAssertTrue(result.defaultSelected.contains(.appCache))
        XCTAssertFalse(result.defaultSelected.contains(.logs))
        XCTAssertFalse(result.defaultSelected.contains(.trash))
    }

    func testCleanerRequiresConfirmation() throws {
        let f = env.temporary.appendingPathComponent("old.tmp")
        try makeFile(f, ageDays: 30)
        let result = Scanner.scan(env: env)
        let request = CleanRequest(selectedKinds: [.userTemp], userConfirmed: false, acknowledgedHighRisk: false, dryRun: false)
        XCTAssertThrowsError(try Cleaner.execute(scan: result, request: request, env: env))
        XCTAssertTrue(fm.fileExists(atPath: f.path))
    }

    func testHighRiskRequiresAck() throws {
        let f = env.trash.appendingPathComponent("old.txt")
        try makeFile(f, ageDays: 30)
        let result = Scanner.scan(env: env)
        let request = CleanRequest(selectedKinds: [.trash], userConfirmed: true, acknowledgedHighRisk: false, dryRun: false)
        XCTAssertThrowsError(try Cleaner.execute(scan: result, request: request, env: env))
        XCTAssertTrue(fm.fileExists(atPath: f.path))
    }

    func testDryRunDoesNotDelete() throws {
        let f = env.temporary.appendingPathComponent("old.tmp")
        try makeFile(f, ageDays: 30)
        let result = Scanner.scan(env: env)
        let request = CleanRequest(selectedKinds: [.userTemp], userConfirmed: true, acknowledgedHighRisk: false, dryRun: true)
        let report = try Cleaner.execute(scan: result, request: request, env: env)
        XCTAssertTrue(fm.fileExists(atPath: f.path))
        XCTAssertEqual(report.deletedCount, 0)
        XCTAssertGreaterThan(report.wouldDeleteCount, 0)
    }

    func testRealCleanDeletesOnlyListedFile() throws {
        let f = env.temporary.appendingPathComponent("old.tmp")
        let keep = env.temporary.appendingPathComponent("recent.tmp")
        try makeFile(f, ageDays: 30)
        try makeFile(keep, ageDays: 1)
        let result = Scanner.scan(env: env)
        let request = CleanRequest(selectedKinds: [.userTemp], userConfirmed: true, acknowledgedHighRisk: false, dryRun: false)
        let report = try Cleaner.execute(scan: result, request: request, env: env)
        XCTAssertFalse(fm.fileExists(atPath: f.path))
        XCTAssertTrue(fm.fileExists(atPath: keep.path))
        XCTAssertEqual(report.deletedCount, 1)
    }

    func testChangedAfterScanSkipped() throws {
        let f = env.temporary.appendingPathComponent("old.tmp")
        try makeFile(f, ageDays: 30)
        let result = Scanner.scan(env: env)
        try "changed".data(using: .utf8)!.write(to: f)
        let request = CleanRequest(selectedKinds: [.userTemp], userConfirmed: true, acknowledgedHighRisk: false, dryRun: false)
        let report = try Cleaner.execute(scan: result, request: request, env: env)
        XCTAssertTrue(fm.fileExists(atPath: f.path))
        XCTAssertEqual(report.deletedCount, 0)
    }

    func testMemorySnapshotSane() {
        let s = MemoryMonitor.snapshot()
        XCTAssertGreaterThan(s.total, 0)
        XCTAssertGreaterThanOrEqual(s.usedPercent, 0)
        XCTAssertLessThanOrEqual(s.usedPercent, 100)
    }
}