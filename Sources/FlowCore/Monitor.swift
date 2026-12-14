import Foundation
import Darwin

/// Accessed on a single utility queue. Tracks offsets, never writes to the source directory.
package final class Monitor {
    private let root: URL
    private var cursors = [URL: Cursor]()
    private var paths: [URL] = []
    var watchPaths: [URL] {
        [root] + Array(paths.prefix(16)) +
            paths.dropFirst(16).filter { cursors[$0]?.rollout.session.stage(Date()).live == true }.prefix(16)
    }
    private var nextDiscovery = Date.distantPast
    private var detailed = false
    private var previous: Snapshot?
    private var titles = [String: String]()
    private var titleEdit: Date?
    private var titleSize = 0

    // Only explicit display names from the local index. Never use the first prompt as a title.
    private func refreshTitles() -> Bool {
        let file = root.deletingLastPathComponent().appendingPathComponent("session_index.jsonl")
        guard let v = try? file.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .contentModificationDateKey, .fileSizeKey]),
              v.isRegularFile == true, v.isSymbolicLink != true, let size = v.fileSize, size <= 16_777_216 else {
            titleEdit = nil
            titleSize = 0
            guard !titles.isEmpty else { return false }
            titles.removeAll()
            return true
        }
        guard size != titleSize || titleEdit != v.contentModificationDate else { return false }
        guard let data = try? Data(contentsOf: file) else { return false }
        var names = [String: String]()
        for row in data.split(separator: 10) {
            guard let entry = try? JSONSerialization.jsonObject(with: row) as? [String: Any],
                  let id = entry["id"] as? String, let name = entry["thread_name"] as? String else { continue }
            let clean = Privacy.clean(name, cap: 80).split(whereSeparator: \.isWhitespace).joined(separator: " ")
            names[id] = clean.isEmpty ? nil : clean
        }
        titleSize = size
        titleEdit = v.contentModificationDate
        titles = names
        return true
    }

    package init(root: URL) { self.root = root }

    package static var defaultRoot: URL {
        let home = ProcessInfo.processInfo.environment["CODEX_HOME"].flatMap { $0.isEmpty ? nil : $0 }
        let base = home.map { URL(fileURLWithPath: $0) } ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".codex")
        return base.appendingPathComponent("sessions", isDirectory: true)
    }

    package func poll(showOutput: Bool = false, force: Bool = false, written: Set<URL> = [], partial: ((Snapshot) -> Void)? = nil) -> Snapshot {
        let now = Date()
        if detailed != showOutput {
            detailed = showOutput
            cursors.removeAll()
            previous = nil
        }
        var result = Snapshot()
        var changed = false
        let incremental = !force && previous != nil && !written.isEmpty && written.allSatisfy { cursors[$0] != nil }
        if force || (!incremental && now >= nextDiscovery) {
            nextDiscovery = now.addingTimeInterval(3)
            var dates = [URL: Date]()
            let keys: Set<URLResourceKey> = [.isRegularFileKey, .isSymbolicLinkKey, .contentModificationDateKey]
            let enumerator = FileManager.default.enumerator(at: root, includingPropertiesForKeys: Array(keys),
                options: [.skipsHiddenFiles, .skipsPackageDescendants]) { _, _ in
                    result.issue = "部分记录无法读取"
                    return true
                }
            if let enumerator {
                for case let file as URL in enumerator where file.pathExtension == "jsonl" && file.lastPathComponent.hasPrefix("rollout-") {
                    guard let v = try? file.resourceValues(forKeys: keys), v.isRegularFile == true, v.isSymbolicLink != true else { continue }
                    dates[file] = v.contentModificationDate ?? .distantPast
                }
            }
            paths = dates.keys.sorted { dates[$0]! > dates[$1]! }
            let old = cursors.count
            cursors = cursors.filter { dates[$0.key] != nil }
            changed = refreshTitles() || old != cursors.count
            if paths.isEmpty {
                result.issue = FileManager.default.isReadableFile(atPath: root.path) ? "还没有 Codex 会话记录" : "未找到可读的 Codex 会话目录"
            }
        } else {
            result.issue = previous?.issue
        }
        let initial = previous == nil
        var nextUpdate = now
        for path in incremental ? Array(written) : paths {
            let cursor = cursors[path] ?? Cursor(detailed)
            do {
                if try cursor.read(path, showOutput: detailed) {
                    cursors[path] = cursor
                    changed = true
                }
            } catch {
                result.issue = "部分记录无法读取"
            }
            if initial, let partial, Date() >= nextUpdate, !cursors.isEmpty {
                // Keep already indexed live files fresh while older history is still loading.
                for path in paths.prefix(16) {
                    guard let cursor = cursors[path] else { continue }
                    do { _ = try cursor.read(path, showOutput: detailed) }
                    catch { result.issue = "部分记录无法读取" }
                }
                var snapshot = assemble(result)
                snapshot.indexing = true
                partial(snapshot)
                nextUpdate = Date().addingTimeInterval(0.24)
            }
        }
        if !changed, let previous, previous.issue == result.issue { return previous }
        result = assemble(result)
        previous = result
        return result
    }

    private func assemble(_ base: Snapshot) -> Snapshot {
        var result = base
        let parts = paths.compactMap { cursors[$0]?.rollout }.filter { !$0.session.id.isEmpty }
        let grouped = Dictionary(grouping: parts, by: { $0.session.id })
        // A history_base continuation can carry the same thread id in a second file.
        // Keep one live status and sum nonoverlapping segments, ignoring copied rollouts.
        for key in grouped.keys.sorted() {
            guard let items = grouped[key],
                  let latest = items.max(by: { $0.session.updated < $1.session.updated }) else { continue }
            var current = latest.currentSession
            if let title = titles[key] { current.title = title }
            if items.count > 1 {
                current.days.removeAll()
                current.recent = RecentUsage()
                current.hours.removeAll()
                current.models.removeAll()
                current.outcomes.removeAll()
                current.trend.removeAll()
                current.samples.removeAll()
                var ranges: [ClosedRange<Date>] = []
                for item in items.sorted(by: { ($0.lastUsage ?? .distantPast) > ($1.lastUsage ?? .distantPast) }) {
                    guard let start = item.firstUsage, let end = item.lastUsage,
                          !ranges.contains(where: { $0.overlaps(start...end) }) else { continue }
                    ranges.append(start...end)
                    current.recent.merge(item.session.recent)
                    for (date, hours) in item.session.hours {
                        current.hours[date,default:[:]].merge(hours,uniquingKeysWith:+)
                    }
                    for (day, work) in item.session.outcomes {
                        current.outcomes[day] = current.outcomes[day, default: Work()] + work
                    }
                    for (key, data) in item.session.trend {
                        current.trend[key, default: [:]].merge(data) { a, b in a.date > b.date ? a : b }
                    }
                    for (day, usage) in item.session.days {
                        current.days[day] = current.days[day, default: Usage()] + usage
                    }
                    for (key, sample) in item.session.samples {
                        current.samples[key] = current.samples[key, default: Sample()] + sample
                    }
                    for (day, models) in item.session.models {
                        for (model, value) in models {
                            let old = current.models[day]?[model] ?? Usage()
                            current.models[day, default: [:]][model] = old + value
                        }
                    }
                }
            }
            result.sessions.append(current)
        }
        result.quota = parts.compactMap { $0.session.quota }.max { $0.date < $1.date }
        return result
    }
}

private final class Cursor {
    var rollout: Rollout
    private let file = LineReader()
    init(_ showOutput: Bool) { rollout = Rollout(showOutput: showOutput) }

    func read(_ url: URL, showOutput: Bool) throws -> Bool {
        try file.read(url, reset: { rollout = Rollout(showOutput: showOutput) },
                      oversized: { self.rollout.acceptResultHeader($0) }, accept: { rollout.accept($0) })
    }
}

final class LineReader {
    private var offset: off_t = 0
    private var inode: ino_t?
    private var lastEdit = timespec()
    private var pending = Data()
    private var skipping = false
    @discardableResult
    func read(_ url: URL, reset: () -> Void, oversized: ((Data) -> Void)? = nil,
              accept: (UnsafeRawBufferPointer) -> Void) throws -> Bool {
        var info = stat()
        guard lstat(url.path, &info) == 0, info.st_mode & S_IFMT == S_IFREG else { throw CocoaError(.fileReadUnknown) }
        let size = info.st_size
        if inode == info.st_ino && size == offset &&
            lastEdit.tv_sec == info.st_mtimespec.tv_sec && lastEdit.tv_nsec == info.st_mtimespec.tv_nsec { return false }
        let fd = open(url.path, O_RDONLY | O_NOFOLLOW | O_NONBLOCK)
        guard fd >= 0 else { throw CocoaError(.fileReadNoPermission) }
        defer { close(fd) }
        var check = stat()
        guard fstat(fd, &check) == 0 && check.st_ino == info.st_ino && check.st_mode & S_IFMT == S_IFREG else {
            throw CocoaError(.fileReadUnknown)
        }
        if inode != info.st_ino || size <= offset {
            offset = 0
            pending.removeAll()
            skipping = false
            reset()
            inode = info.st_ino
        }
        var buffer = [UInt8](repeating: 0, count: min(1_048_576, Int(size - offset)))
        while offset < size {
            let n = buffer.withUnsafeMutableBytes { pread(fd, $0.baseAddress, min($0.count, Int(size - offset)), offset) }
            guard n > 0 else { throw CocoaError(.fileReadUnknown) }
            // Release temporary Foundation JSON objects per block even on a cold history scan.
            autoreleasepool {
                buffer.withUnsafeBytes { raw in
                    guard let base = raw.baseAddress else { return }
                    var start = base
                    let end = base.advanced(by: n)
                    while start < end {
                        let nl = memchr(start, 10, end - start)
                        let stop = nl.map(UnsafeRawPointer.init) ?? end
                        let bytes = UnsafeRawBufferPointer(start: start, count: stop - start)
                        if !skipping && pending.count + bytes.count > 2_097_152 {
                            // Blocks are at most 1 MiB, so the line header is already in pending.
                            pending = oversized == nil ? Data() : Data(pending.prefix(1024))
                            skipping = true
                        }
                        if !skipping {
                            if pending.isEmpty && nl != nil {
                                accept(bytes)
                            } else {
                                pending.append(contentsOf: bytes)
                                if nl != nil { pending.withUnsafeBytes(accept) }
                            }
                        }
                        if nl != nil {
                            if skipping { oversized?(pending) }
                            if !pending.isEmpty { pending.removeAll(keepingCapacity: false) }
                            skipping = false
                        }
                        start = stop.advanced(by: 1)
                    }
                }
            }
            offset += off_t(n)
        }
        lastEdit = info.st_mtimespec
        return true
    }
}
