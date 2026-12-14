import Foundation

package enum AgentSource: String, CaseIterable, Identifiable {
    case codex = "Codex", claude = "Claude Code", antigravity = "Antigravity", dsh = "DSH"
    package var id: String { rawValue }
    package var short: String { self == .claude ? "Claude" : rawValue }
}

package enum Stage: String, Equatable {
    case idle = "待机", working = "运行中", thinking = "思考中", waiting = "待确认"
    case done = "已完成", stopped = "已停止", failed = "出错", quiet = "暂无更新"
    package var live: Bool { self == .working || self == .thinking || self == .waiting }
}

package struct Limit: Equatable {
    package var minutes: Int?
    package var used: Double
    package var resets: Date?
    package var expires: Date? = nil
    package var remaining: Int { Int((100 - used).rounded().clamped(to: 0...100)) }
    package func valid(_ now: Date) -> Bool { (resets ?? expires).map { now < $0 } ?? true }
    package var compactLabel: String {
        guard let m = minutes, m > 0 else { return label }
        if m % 1440 == 0 { return "\(m / 1440)d" }
        if m % 60 == 0 { return "\(m / 60)h" }
        return "\(m)m"
    }
    package var label: String {
        guard let m = minutes, m > 0 else { return "额度" }
        if m == 10080 { return "周额度" }
        if m % 1440 == 0 { return "\(m / 1440) 天" }
        if m % 60 == 0 { return "\(m / 60) 小时" }
        return "\(m) 分钟"
    }
}

package struct Quota: Equatable {
    package var date: Date
    package var limits: [Limit]
    var trend = [Int: [Int: QuotaPoint]]()
    package var plan: String?
    package var credits: String?
}

package struct Usage: Equatable {
    package var total = 0, input = 0, cached = 0, output = 0
    package var written = 0
    package var measure = Measurements()
    package var api = APIAmount()
    package init() {}
    init(_ obj: [String: Any]) {
        input = obj["input_tokens"] as? Int ?? 0
        output = obj["output_tokens"] as? Int ?? 0
        cached = obj["cached_input_tokens"] as? Int ?? 0
        written = obj["cache_write_input_tokens"] as? Int ?? 0
        guard [input,output,cached,written].allSatisfy({ (0...1_000_000_000).contains($0) }) else { self = Usage(); return }
        total = obj["total_tokens"] as? Int ?? input + output
        guard (0...2_000_000_000).contains(total) else { self = Usage(); return }
        measure.count(input: obj["input_tokens"] as? Int, cached: obj["cached_input_tokens"] as? Int,
                      written: obj["cache_write_input_tokens"] as? Int, output: obj["output_tokens"] as? Int,
                      reasoning: obj["reasoning_output_tokens"] as? Int, request: true)
        if !measure.readKnown { cached = 0 }
        if !measure.writeKnown { written = 0 }
    }
    package static func + (a: Usage, b: Usage) -> Usage {
        var v = a
        v.api = a.api + b.api
        v.measure = a.measure + b.measure
        v.written += b.written
        v.total += b.total
        v.input += b.input
        v.cached += b.cached
        v.output += b.output
        return v
    }
    static func delta(_ a: Usage, from b: Usage) -> Usage {
        var v = a
        v.written = max(0, a.written - b.written)
        v.total = max(0, a.total - b.total)
        v.input = max(0, a.input - b.input)
        v.output = max(0, a.output - b.output)
        v.cached = max(0, a.cached - b.cached)
        v.measure = a.measure
        v.measure.coveredInput = a.measure.readKnown ? v.input : 0
        v.measure.reasoning = max(0, a.measure.reasoning - b.measure.reasoning)
        v.measure.requestsKnown = false
        v.measure.requests = 0
        v.measure.measuredReads = 0
        v.measure.hits = 0
        return v
    }
}

package struct Step: Equatable, Identifiable {
    package var id: Int
    package var date: Date
    package var title: String
    package var bad = false
    package var output: String?
}

package struct Session: Equatable, Identifiable {
    package var id = ""
    package var source: AgentSource = .codex
    package var historyOnly = false
    package var hasTurnTiming = true
    package var project = "Codex"
    package var title = ""
    package var caption = ""
    package var shortID: String { String(id.suffix(4)).uppercased() }
    package var cardTitle: String {
        if !title.isEmpty { return title }
        if !caption.isEmpty { return caption }
        return "会话 · " + shortID
    }
    package var projectID = "Codex"
    var samples: [Cycle: Sample] = [:]
    package var parent: String?
    package var model = ""
    package var effort = ""
    package var start: Date?
    package var updated = Date.distantPast
    // Foreground model activity can overlap background jobs. A completed item
    // is a point-in-time update, not an open tool execution.
    package internal(set) var resumeThinkingAt: Date?
    package var phase = Stage.idle {
        didSet { resumeThinkingAt = nil }
    }
    package var turn = Turn()
    var recent = RecentUsage()
    var hours = [Date:[Int:Int]]()
    package var outcomes = [Date: Work]()
    var trend = [Int: [Int: QuotaPoint]]()
    package var summary = ""
    package var steps: [Step] = []
    package var usage = Usage()
    package var days: [Date: Usage] = [:]
    package var models: [Date: [String: Usage]] = [:]
    package var quota: Quota?
    package var ended: Bool {
        [.done,.failed,.stopped].contains(phase) || (source == .antigravity && phase == .idle)
    }
    package internal(set) var backgroundCount = 0
    package internal(set) var executionTitle: String?
    // An observed exit or model event does not need the desktop command handoff grace period.
    internal var confirmedReturn = false
    package var action: String { steps.last?.title ?? phase.rawValue }
    package var commands: [Step] { steps.filter { $0.output != nil } }
    package func stage(_ now: Date) -> Stage {
        if phase.live && now.timeIntervalSince(updated) > (phase == .waiting ? 3600 : 600) { return .quiet }
        if phase == .working, let resumeThinkingAt, now >= resumeThinkingAt { return .thinking }
        return phase
    }
    package func duration(_ now: Date) -> Int {
        guard let start else { return 0 }
        return max(0, Int((stage(now).live ? now : updated).timeIntervalSince(start)))
    }
    mutating func record(_ value: Usage, at date: Date, model: String, calendar: Calendar = .current, current: Bool = true) {
        recent.add(value, date:date)
        if current {
            usage = usage + value
            turn.cache.add(value)
        }
        let day = calendar.startOfDay(for: date)
        days[day] = days[day, default: Usage()] + value
        hours[day,default:[:]][calendar.component(.hour,from:date),default:0] += value.total
        let previous = models[day]?[model] ?? Usage()
        models[day, default: [:]][model] = previous + value
    }

    package func outputRate(_ now: Date) -> Double? {
        let seconds = duration(now)
        guard hasTurnTiming, seconds > 0, usage.output > 0 else { return nil }
        return Double(usage.output) / Double(seconds)
    }
}

package struct Snapshot: Equatable {
    package var sessions = [Session]()
    package var quotas: [AgentSource: Quota] = [:]
    package var quota: Quota? {
        get { quotas[.codex] }
        set { quotas[.codex] = newValue }
    }
    package var issues: [AgentSource: String] = [:]
    package var issue: String? {
        get { issues[.codex] }
        set { issues[.codex] = newValue }
    }
    package func scoped(_ source: AgentSource?) -> Snapshot {
        guard let source else { return self }
        var result = self
        result.sessions = sessions.filter { $0.source == source }
        result.quotas = quotas.filter { $0.key == source }
        result.issues = issues.filter { $0.key == source }
        return result
    }
    package var indexing = false
    package init() {}
    package func ranked(_ date: Date) -> [Session] {
        sessions.filter { $0.start != nil || !$0.steps.isEmpty }.sorted {
            func priority(_ s: Session) -> Int {
                let stage = s.stage(date)
                if stage == .waiting { return 3 }
                if stage.live { return s.parent == nil ? 2 : 1 }
                return 0
            }
            let a = priority($0), b = priority($1)
            return a == b ? $0.updated > $1.updated : a > b
        }
    }
    package func aggregate(_ days: Int, ending date: Date, calendar: Calendar = .current) -> Stats {
        var result = Stats()
        let today = calendar.startOfDay(for: date)
        for offset in (0..<days).reversed() {
            if let day = calendar.date(byAdding: .day, value: -offset, to: today) { result.days[day] = Usage() }
        }
        let names = Dictionary(grouping: sessions, by: \.project).mapValues { Set($0.map(\.projectID)) }
        for session in sessions {
            let name = (names[session.project]?.count ?? 0) > 1 ? session.projectID : session.project
            for (date, value) in session.days where result.days[date] != nil {
                result.days[date] = result.days[date]! + value
                result.usage = result.usage + value
                result.projects[name, default: 0] += value.total
                result.projectAPI[name] = result.projectAPI[name, default: APIAmount()] + value.api
                for (model, count) in session.models[date] ?? [:] {
                    result.models[model, default: 0] += count.total
                    result.modelAPI[model] = result.modelAPI[model, default: APIAmount()] + count.api
                }
            }
        }
        return result
    }
}

package struct Stats {
    package var days: [Date: Usage] = [:]
    package var usage = Usage()
    package var projectAPI = [String: APIAmount]()
    package var modelAPI = [String: APIAmount]()
    package var projects = [String: Int]()
    package var models = [String: Int]()
}

extension Comparable {
    package func clamped(to range: ClosedRange<Self>) -> Self {
        Swift.min(range.upperBound, Swift.max(self, range.lowerBound))
    }
}
