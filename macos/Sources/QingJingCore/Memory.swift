import Foundation
import Darwin

public struct MemorySnapshot {
    public let total: Int64
    public let available: Int64
    public let active: Int64
    public let wired: Int64
    public let compressed: Int64
    public var used: Int64 { max(0, total - available) }
    public var usedPercent: Double { total > 0 ? Double(used) * 100.0 / Double(total) : 0 }
}

public struct MemoryReleaseResult {
    public let before: MemorySnapshot
    public let after: MemorySnapshot
    public let purged: Bool
    public let note: String
    public var freedBytes: Int64 { after.available - before.available }
}

public enum MemoryMonitor {
    /// 通过 Mach host_statistics64 只读读取内存状态，不修改任何系统设置。
    public static func snapshot() -> MemorySnapshot {
        let total = Int64(ProcessInfo.processInfo.physicalMemory)
        var stats = vm_statistics64()
        var count = mach_msg_type_number_t(MemoryLayout<vm_statistics64_data_t>.stride / MemoryLayout<integer_t>.stride)
        let kr: kern_return_t = withUnsafeMutablePointer(to: &stats) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                host_statistics64(mach_host_self(), HOST_VM_INFO64, $0, &count)
            }
        }
        if kr != KERN_SUCCESS {
            return MemorySnapshot(total: total, available: 0, active: 0, wired: 0, compressed: 0)
        }
        let page = Int64(vm_kernel_page_size)
        let free = Int64(stats.free_count) * page
        let inactive = Int64(stats.inactive_count) * page
        let active = Int64(stats.active_count) * page
        let wired = Int64(stats.wire_count) * page
        let compressed = Int64(stats.compressor_page_count) * page
        // 可用 = 空闲 + 非活跃（非活跃页可被系统立即回收，口径与活动监视器相近且偏保守）
        let available = min(total, free + inactive)
        return MemorySnapshot(total: total, available: available, active: active, wired: wired, compressed: compressed)
    }

    /// 释放可回收内存：不结束任何进程、不修改 swap / 虚拟内存设置。
    /// 可选调用 macOS 自带的 /usr/sbin/purge（需用户明确确认后由系统弹出管理员授权框）。
    public static func release(purge: Bool) -> MemoryReleaseResult {
        let before = snapshot()
        var purged = false
        var note = "仅查看了内存状态，没有修改系统。"
        if purge {
            // 用户主动确认后才会走到这里；授权框由 osascript 弹出，绝不静默提权。
            let script = "do shell script \"/usr/sbin/purge\" with administrator privileges"
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/usr/bin/osascript")
            process.arguments = ["-e", script]
            let pipe = Pipe()
            process.standardOutput = pipe
            process.standardError = pipe
            do {
                try process.run()
                process.waitUntilExit()
                if process.terminationStatus == 0 {
                    purged = true
                    note = "已请求系统回收可回收缓存（purge）。没有结束任何进程，也没有修改虚拟内存设置。"
                } else {
                    note = "未获得管理员授权或系统未执行 purge，本次没有做任何更改。"
                }
            } catch {
                note = "无法发起管理员授权（\(error.localizedDescription)），本次没有做任何更改。"
            }
            Thread.sleep(forTimeInterval: 0.3)
        }
        let after = snapshot()
        return MemoryReleaseResult(before: before, after: after, purged: purged, note: note)
    }
}