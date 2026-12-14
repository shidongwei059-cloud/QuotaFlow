import Foundation

private typealias Object = [String: Any]

enum Privacy {
    private static let patterns = [
        #"(?i)(?:bearer\s+|sk-|gh[pousr]_|github_pat_|eyJ)[\w./+=-]{6,}"#,
        #"(?i)(?:password|passwd|authorization|api[_-]?key|token|secret|cookie|密码)\s*["']?\s*[:=]\s*[^\n]+"#,
        #"(?:/Users/|/home/)[^/\s]+"#,
        #"[A-Za-z0-9_+/\-]{40,}={0,2}"#
    ].map { try! NSRegularExpression(pattern: $0) }

    static func clean(_ text: String, cap: Int = 1200) -> String {
        var result = String(text.prefix(cap)).trimmingCharacters(in: .whitespacesAndNewlines)
        for pattern in patterns {
            result = pattern.stringByReplacingMatches(in: result, range: NSRange(result.startIndex..., in: result), withTemplate: "•••")
        }
        return result
    }
}

/// One reducer per file. Only the latest turn's public messages are kept in memory.
final class Rollout {
    private(set) var session = Session()
    private(set) var firstUsage: Date?
    private(set) var lastUsage: Date?
    private var turn: String?
    private var number = 0
    private var waitID: String?
    private enum Execution: Int, Comparable {
        case tool, edit, command
        static func < (lhs: Self, rhs: Self) -> Bool { lhs.rawValue < rhs.rawValue }
        var title: String {
            switch self {
            case .command: "正在运行命令"
            case .edit: "正在修改文件"
            case .tool: "正在调用工具"
            }
        }
    }
    private var runningTools = [String: Execution]()
    private var startedItems = [String: Execution]()

    var currentSession: Session {
        var current = session
        let execution = (Array(runningTools.values) + startedItems.values).max()
        current.backgroundCount = backgroundCommands.count
        current.executionTitle = execution?.title ?? (hasBackgroundCommand ? "后台命令运行中" : nil)
        return current
    }
    private var backgroundCommands = Set<String>()
    private var hasBackgroundCommand: Bool { !backgroundCommands.isEmpty }
    private var foregroundBusy: Bool { !runningTools.isEmpty || !startedItems.isEmpty }
    private var reasoningFinished = false
    private var parallelCalls = false
    private var executing: Bool { hasBackgroundCommand || foregroundBusy }

    private func resetExecution() {
        session.confirmedReturn = false
        runningTools.removeAll()
        startedItems.removeAll()
        backgroundCommands.removeAll()
        reasoningFinished = false
        parallelCalls = false
    }

    // Decode only lifecycle metadata. Reasoning and tool result bodies never become display strings.
    private struct Activity: Decodable {
        struct Payload: Decodable {
            struct Item: Decodable { let type: String? }
            let type: String
            let call_id: String?
            let turn_id: String?
            let item: Item?
            let completed_at_ms: Double?
            let status: String?
        }
        let type: String
        let timestamp: String
        let payload: Payload
    }
    private let decoder = JSONDecoder()
    private var legacy = Usage()
    private var pending = [(date: Date, value: APIAmount)]()
    private var hasRecords = false
    private var forkDate: Date?
    private var recordIDs = Set<String>()
    private let calendar: Calendar
    private let showOutput: Bool
    private var lastMessage = ""

    init(calendar: Calendar = .current, showOutput: Bool = false) {
        self.calendar = calendar
        self.showOutput = showOutput
    }

    // Codex writes the call ID before the (sometimes multi-megabyte) output.
    // Only accept a complete result header, after LineReader has seen its newline.
    func acceptResultHeader(_ prefix: Data) {
        guard let key = prefix.range(of: Data(#""output""#.utf8)) else { return }
        var header = Data(prefix[..<key.upperBound])
        header.append(contentsOf: ":null}}".utf8)
        guard let row = try? decoder.decode(Activity.self, from: header),
              row.type == "response_item", row.payload.call_id != nil,
              ["custom_tool_call_output", "function_call_output"].contains(row.payload.type) else { return }
        _ = activity(row)
    }

    func accept(_ bytes: UnsafeRawBufferPointer) {
        // Reject large tool payloads, prompts and reasoning before decoding their bodies.
        guard !bytes.isEmpty, bytes.count <= 2_097_152 else { return }
        func contains(_ key: StaticString) -> Bool {
            memmem(bytes.baseAddress, min(420, bytes.count), key.utf8Start, key.utf8CodeUnitCount) != nil
        }
        if contains(#""custom_tool_call_output""#) || contains(#""function_call_output""#)
            || contains(#""reasoning""#) || contains(#""Reasoning""#) || contains(#""agent_reasoning""#) {
            if let row = try? decoder.decode(Activity.self, from: Data(bytes)), activity(row) { return }
        }
        guard contains(#""session_meta""#) || contains(#""turn_context""#)
              || contains(#""token_usage_record""#) || contains(#""event_msg""#)
              || (contains(#""response_item""#) && (contains(#""assistant""#) || contains("<command_sessions>")
                  || contains(#""function_call""#)
                  || contains(#""custom_tool_call""#))) else { return }
        if contains(#""item_completed""#) && !contains("CommandExecution") && !contains("FileChange")
            && !contains("ImageView") && !contains("McpToolCall") && !contains("Extension")
            && !contains("ContextCompaction") { return }
        guard let row = try? JSONSerialization.jsonObject(with: Data(bytes)) as? Object,
              let type = row["type"] as? String, let payload = row["payload"] as? Object,
              let stamp = row["timestamp"] as? String,
              let date = timestamp(stamp) else { return }
        process(type, payload, date)
    }

    private func timestamp(_ stamp: String) -> Date? {
        (try? Date.ISO8601FormatStyle(includingFractionalSeconds: true).parse(stamp))
            ?? (try? Date.ISO8601FormatStyle().parse(stamp))
    }

    private func activity(_ row: Activity) -> Bool {
        let p = row.payload
        let result = row.type == "response_item" && ["custom_tool_call_output", "function_call_output"].contains(p.type)
        let thinking = (row.type == "response_item" && p.type == "reasoning") ||
            (row.type == "event_msg" && (p.type == "agent_reasoning" ||
                (["item_started", "item_completed"].contains(p.type) && p.item?.type == "Reasoning")))
        guard result || thinking else { return false }
        guard session.phase.live, let date = timestamp(row.timestamp),
              forkDate.map({ date >= $0 }) ?? true,
              p.turn_id == nil || turn == nil || p.turn_id == turn else { return true }
        guard date >= session.updated else { return true }
        if result {
            if let id = p.call_id {
                if waitID == id {
                    waitID = nil
                    session.turn.returned(date, approval: true)
                    step("已收到回复", date)
                    resumeAfterOutput(date)
                    return true
                }
                guard let finished = runningTools.removeValue(forKey: id) else { return true }
                if runningTools.isEmpty && finished != .command { session.confirmedReturn = true }
            }
            if runningTools.isEmpty {
                parallelCalls = false
                session.turn.returned(date)
            }
            reasoningFinished = false
        }
        guard session.phase != .waiting else { return true }
        if thinking {
            if !foregroundBusy { session.confirmedReturn = true }
            if p.type == "item_completed" && p.completed_at_ms != nil || p.status == "completed" {
                // A completed reasoning item means the model has moved on to generating output.
                reasoningFinished = true
            } else if p.type != "reasoning" || p.status == "in_progress" {
                reasoningFinished = false
            }
            // Legacy standalone model records can follow a skipped, oversized result.
            // Never infer a return for concurrent calls or an explicit execution item.
            if p.type == "reasoning", p.status == nil, !reasoningFinished, !parallelCalls,
               !runningTools.isEmpty, startedItems.isEmpty, !hasBackgroundCommand {
                runningTools.removeAll()
                session.turn.returned(date)
            }
        }
        session.phase = executing || reasoningFinished ? .working : .thinking
        if !foregroundBusy && session.phase == .working {
            // A detached command can coexist with the next foreground model request.
            if reasoningFinished && !hasBackgroundCommand {
                resumeAfterOutput(date)
            } else {
                session.resumeThinkingAt = .distantPast
            }
        }
        session.updated = date
        return true
    }

    // Codex can emit only completed reasoning/message records. Stop showing a
    // transient output as ongoing execution unless an actual job owns the stage.
    private func resumeAfterOutput(_ date: Date) {
        if session.phase == .working && !foregroundBusy {
            session.resumeThinkingAt = date.addingTimeInterval(0.12)
        }
    }

    private func process(_ type: String, _ p: Object, _ date: Date) {
        if let forkDate, date < forkDate { return }
        let kind = p["type"] as? String ?? ""
        if type == "event_msg" || type == "response_item" {
            if !["task_started","turn_started","token_count"].contains(kind) {
                if let id = p["turn_id"] as? String, let turn, id != turn { return }
                if session.ended { return }
            }
        }
        switch type {
        case "session_meta":
            guard session.id.isEmpty else { return }
            if p["forked_from_id"] is String { forkDate = date }
            session.id = p["id"] as? String ?? p["session_id"] as? String ?? ""
            project(p)
            if let name = p["thread_name"] as? String ?? p["agent_nickname"] as? String {
                session.title = Privacy.clean(name, cap: 80)
            }
            let sub = (p["source"] as? Object)?["subagent"] as? Object
            session.parent = (sub?["thread_spawn"] as? Object)?["parent_thread_id"] as? String
        case "turn_context":
            project(p)
            session.model = p["model"] as? String ?? session.model
            session.effort = p["effort"] as? String ?? ""
        case "token_usage_record":
            guard let value = p["usage"] as? Object else { return }
            if let id = p["response_id"] as? String, !recordIDs.insert(id).inserted { return }
            hasRecords = true
            let current = turn == nil || p["turn_id"] == nil || p["turn_id"] as? String == turn
            let model = p["model"] as? String
            let usage = Usage(value)
            if current {
                if let model { session.model = model }
                session.turn.measure(output: usage.output, at: date)
            }
            add(usage, date, current: current, model: model)
        case "event_msg":
            switch kind {
            case "task_started", "turn_started":
                let id = p["turn_id"] as? String
                if id != nil && turn == id { return }
                turn = id
                session.start = date
                session.turn = Turn(start: date)
                session.turn.capacity = p["model_context_window"] as? Int
                session.steps.removeAll(keepingCapacity: true)
                session.caption = ""
                session.summary = ""
                lastMessage = ""
                session.usage = Usage()
                waitID = nil
                resetExecution()
                step("开始处理任务", date, .thinking)
            case "task_complete", "turn_complete", "turn_aborted", "error":
                if let id = p["turn_id"] as? String, let turn, id != turn { return }
                waitID = nil
                resetExecution()
                let stage: Stage = kind == "error" ? .failed : (kind == "turn_aborted" ? .stopped : .done)
                if stage == .done, let message = p["last_agent_message"] as? String, !message.isEmpty {
                    session.summary = Privacy.clean(message, cap: 5000)
                }
                session.closeTurn(stage, at: date)
                step(stage == .done ? "任务已完成" : stage.rawValue, date, stage, bad: stage == .failed)
            case "context_compacted":
                session.turn.work.compactions += 1
                session.turn.cache.compact(date)
                session.turn.context = nil
            case "plan_update", "plan_updated":
                plan(p)
            case "token_count":
                if let info = p["info"] as? Object {
                    session.turn.capacity = info["model_context_window"] as? Int ?? session.turn.capacity
                    if let last = info["last_token_usage"] as? Object {
                        session.turn.context = last["total_tokens"] as? Int
                    }
                }
                if !hasRecords, let counts = (p["info"] as? Object)?["total_token_usage"] as? Object {
                    let current = Usage(counts)
                    add(.delta(current, from: legacy), date)
                    legacy = current
                }
                if let limits = p["rate_limits"] as? Object { quota(limits, date) }
            case "agent_message":
                if let text = p["message"] as? String { message(text, date) }
            case "item_started":
                guard session.phase.live, let item = p["item"] as? Object,
                      let kind = item["type"] as? String else { return }
                if ["CommandExecution","McpToolCall","FileChange","Extension","ImageView","AgentMessage"].contains(kind) {
                    if kind != "AgentMessage", let id = item["id"] as? String {
                        session.confirmedReturn = false
                        startedItems[id] = kind == "CommandExecution" ? .command : (kind == "FileChange" ? .edit : .tool)
                    }
                    if session.phase != .waiting { session.phase = .working }
                    session.updated = date
                }
            case "item_completed":
                if let item = p["item"] as? Object {
                    var foregroundEnded = false
                    if let id = item["id"] as? String {
                        foregroundEnded = startedItems.removeValue(forKey: id) != nil
                    }
                    let wasThinking = session.stage(date) == .thinking
                    var backgroundEnded = false
                    if item["type"] as? String == "CommandExecution", let id = item["process_id"] as? String {
                        backgroundEnded = backgroundCommands.remove(id) != nil
                        // An exit of an unrelated background job cannot confirm a foreground return.
                        if !backgroundEnded && !parallelCalls && item["exit_code"] is Int {
                            session.confirmedReturn = true
                        }
                    }
                    completed(item, date)
                    if !foregroundBusy && session.phase == .working {
                        if foregroundEnded || (backgroundEnded && (wasThinking || !hasBackgroundCommand)) {
                            session.confirmedReturn = true
                            session.resumeThinkingAt = .distantPast
                        } else if !hasBackgroundCommand {
                            resumeAfterOutput(date)
                        }
                    }
                }
            case "request_user_input", "exec_approval_request", "apply_patch_approval_request":
                waitID = p["call_id"] as? String
                session.turn.startTool(at: date, approval: true)
                step("请在 Codex 中确认", date, .waiting)
            default: break
            }
        case "response_item":
            switch kind {
            case "message":
                if p["role"] as? String == "developer" {
                    commandStatus(p, date)
                    return
                }
                guard p["role"] as? String == "assistant",
                      ["commentary", "partial_answer", "final_answer"].contains(p["phase"] as? String ?? ""),
                      let content = p["content"] as? [Object] else { return }
                let visible = content.filter { $0["type"] as? String == "output_text" }
                message(visible.compactMap { $0["text"] as? String }.joined(separator: " "), date)
            case "custom_tool_call", "function_call":
                let name = p["name"] as? String ?? ""
                if name == "update_plan", let raw = p["arguments"] as? String,
                   let data = try? JSONSerialization.jsonObject(with: Data(raw.utf8)) as? Object { plan(data) }
                if name.contains("request_user_input") {
                    session.turn.startTool(at: date, approval: true)
                    waitID = p["call_id"] as? String
                    step("等待你的回复", date, .waiting)
                } else {
                    reasoningFinished = false
                    session.confirmedReturn = false
                    session.turn.startTool(at: date)
                    if let id = p["call_id"] as? String {
                        runningTools[id] = switch name {
                        case "exec", "exec_command": .command
                        case "apply_patch": .edit
                        default: .tool
                        }
                        if runningTools.count > 1 { parallelCalls = true }
                    }
                    let title = switch name {
                    case "exec", "exec_command": "正在执行工具"
                    case "apply_patch": "正在修改文件"
                    case "wait", "wait_agent": "等待执行结果"
                    case "spawn_agent": "正在启动子任务"
                    case "send_message", "followup_task": "正在协调子任务"
                    default: "正在调用工具"
                    }
                    step(title, date)
                }
            default: break
            }
        default: break
        }
    }

    // Only the client's standalone status envelope is authoritative. Keep only live IDs in this turn.
    private func commandStatus(_ p: Object, _ date: Date) {
        guard session.phase.live, date >= session.updated,
              let parts = p["content"] as? [Object], parts.count == 1,
              parts[0]["type"] as? String == "input_text", let raw = parts[0]["text"] as? String,
              raw.hasPrefix("<command_sessions>"), raw.hasSuffix("</command_sessions>") else { return }
        let value = raw.dropFirst("<command_sessions>".count).dropLast("</command_sessions>".count)
        let active = value.hasPrefix("running ") && value.dropFirst(8).first?.isNumber == true
        guard active || value == "none" || value.hasPrefix("exited; poll to collect ") else { return }
        let previouslyActive = hasBackgroundCommand
        backgroundCommands.removeAll()
        if active {
            for part in value.dropFirst(8).split(separator: " ") {
                if part == "|" || part == "exited;" { break }
                if part.allSatisfy({ $0.isNumber }) { backgroundCommands.insert(String(part)) }
            }
        }
        guard session.phase != .waiting else { return }
        if active {
            if !previouslyActive {
                session.confirmedReturn = false
                step("后台命令运行中", date)
            }
        } else if !executing {
            // A poll can return after the process has already reported its exit.
            // An explicit empty list also resolves an outstanding handoff in that case.
            session.confirmedReturn = true
            if previouslyActive { step("后台命令已结束", date, .thinking) }
        }
        if active || previouslyActive { session.updated = date }
    }

    private func plan(_ p: Object) {
        guard let steps = p["plan"] as? [Object], !steps.isEmpty else { return }
        session.turn.plannedSteps = steps.count
        session.turn.completedSteps = steps.filter { $0["status"] as? String == "completed" }.count
        let current = steps.first { $0["status"] as? String == "in_progress" }
        session.turn.activeStep = Privacy.clean(current?["step"] as? String ?? "", cap: 100)
    }

    private func project(_ p: Object) {
        if let cwd = p["cwd"] as? String, !cwd.isEmpty {
            let root = URL(fileURLWithPath: cwd).standardizedFileURL
            session.project = root.lastPathComponent
            session.projectID = root.path
        }
    }

    private func add(_ raw: Usage, _ date: Date, current: Bool = true, model supplied: String? = nil) {
        guard raw.total > 0 else { return }
        var usage = raw
        let model = supplied ?? (current && !session.model.isEmpty ? session.model : "未知")
        usage.api = APIAmount(usage, model: model)
        pending.removeAll { date.timeIntervalSince($0.date) > 120 }
        pending.append((date, usage.api))
        firstUsage = min(firstUsage ?? date, date)
        lastUsage = max(lastUsage ?? date, date)
        session.record(usage, at: date, model: model, calendar: calendar, current: current)
        if current && session.phase.live { session.updated = max(session.updated, date) }
    }

    private func quota(_ p: Object, _ date: Date) {
        defer { pending.removeAll(keepingCapacity: true) }
        if let bucket = p["limit_id"] as? String, bucket.lowercased() != "codex" { return }
        let windows = ["primary", "secondary"].compactMap { name -> Limit? in
            guard let r = p[name] as? Object, let used = r["used_percent"] as? Double, used.isFinite else { return nil }
            return Limit(minutes: r["window_minutes"] as? Int, used: used,
                         resets: (r["resets_at"] as? Double).map(Date.init(timeIntervalSince1970:)))
        }
        for window in windows {
            session.track(window, date: date)
            guard let cycle = Cycle(window), date < cycle.reset else { continue }
            var sample = Sample(lowest: window.used, highest: window.used)
            let start = cycle.reset.addingTimeInterval(-Double(cycle.minutes) * 60 - 60)
            for entry in pending where entry.date >= start && entry.date < cycle.reset &&
                abs(date.timeIntervalSince(entry.date)) <= 120 {
                sample.amount = sample.amount + entry.value
            }
            session.samples[cycle] = session.samples[cycle, default: Sample()] + sample
        }
        let c = p["credits"] as? Object
        var credits: String?
        if c?["unlimited"] as? Bool == true { credits = "不限" }
        else if let balance = c?["balance"], let amount = Double("\(balance)") {
            credits = amount.formatted(.number.precision(.fractionLength(0...2)))
        }
        guard !windows.isEmpty || credits != nil else { return }
        if let last = session.quota?.date, last > date { return }
        session.quota = Quota(date: date, limits: windows, plan: p["plan_type"] as? String, credits: credits)
    }

    private func message(_ text: String, _ date: Date) {
        let value = Privacy.clean(text, cap: 5000)
        guard !value.isEmpty, value != lastMessage else { return }
        if session.caption.isEmpty {
            let first = value.prefix(while: { !"。！？；\n".contains($0) })
            let words = first.trimmingCharacters(in: CharacterSet(charactersIn: "#* -\t"))
            if words.count >= 4 { session.caption = String(words.prefix(30)) }
        }
        lastMessage = value
        session.summary = value
        step("更新了任务进展", date)
        resumeAfterOutput(date)
    }

    private func completed(_ item: Object, _ date: Date) {
        let bad = ["failed", "declined", "error"].contains((item["status"] as? String ?? "").lowercased())
        switch item["type"] as? String {
        case "CommandExecution":
            let code = item["exit_code"] as? Int
            let failed = bad || (code != nil && code != 0)
            let secs = item["duration"] as? Object
            let elapsed = (secs?["secs"] as? Double ?? 0) + (secs?["nanos"] as? Double ?? 0) * 1e-9
            let status = code.map { "退出码 \($0)" } ?? "无退出码"
            let result = "\(status) · \(String(format: "%.2f", elapsed)) 秒"
            var output = result
            if showOutput, let raw = item["aggregated_output"] as? String, !raw.isEmpty {
                output += "\n" + Privacy.clean(raw, cap: 600)
            }
            step(failed ? "命令未通过 · \(status)" : "命令执行结束", date, bad: failed, output: output)
        case "ImageView": step("查看了图片", date)
        case "FileChange":
            let count = (item["changes"] as? Object)?.count ?? 0
            step(bad ? "文件修改未完成" : "修改了 \(count) 个文件", date, bad: bad)
        case "Extension": step("扩展调用结束", date)
        case "McpToolCall": step(bad ? "工具返回错误" : "工具调用完成", date, bad: bad)
        case "ContextCompaction":
            session.turn.work.compactions += 1
            session.turn.cache.compact(date)
            session.turn.context = nil
            step("整理了上下文", date)
        default: break
        }
    }

    private func step(_ title: String, _ date: Date, _ phase: Stage = .working, bad: Bool = false, output: String? = nil) {
        session.updated = date
        session.phase = waitID == nil ? phase : .waiting
        number += 1
        session.steps.append(Step(id: number, date: date, title: title, bad: bad, output: output))
        if session.steps.count > 120 { session.steps.removeFirst() }
    }
}
