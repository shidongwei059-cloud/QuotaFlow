import XCTest
import Foundation
@testable import FlowCore

final class MonitorTests: XCTestCase {
    private var root: URL!
    private var file: URL!
    private var monitor: Monitor!
    private var stamp = "2026-12-11T11:00:00.000Z"
    override func setUpWithError() throws {
        root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: false)
        file = root.appendingPathComponent("rollout-test.jsonl")
        monitor = Monitor(root: root)
        try Data().write(to: file)
        try append("session_meta", ["id": "one", "cwd": "/Users/person/Orbit"])
        try event("task_started")
    }
    override func tearDownWithError() throws { try FileManager.default.removeItem(at: root) }

    private func write(_ data: Data) throws {
        let stream = try FileHandle(forWritingTo: file)
        defer { try? stream.close() }
        try stream.seekToEnd()
        try stream.write(contentsOf: data)
    }
    private func append(_ type: String, _ payload: [String: Any]) throws {
        var data = try JSONSerialization.data(withJSONObject: ["timestamp":stamp,"type":type,"payload":payload])
        data.append(10)
        try write(data)
    }
    private func event(_ type: String, _ extra: [String: Any] = [:]) throws {
        try append("event_msg", extra.merging(["type":type]) { _, new in new })
    }

    func testPartialRecordReplacementAndRemoval() throws {
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .thinking)
        try write(Data(#"{"type":"event_msg","timestamp":"2026-12-11T11:02:30Z","payload":{"type":"task_complete"}}"#.utf8))
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .thinking)
        try write(Data([10]))
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .done)
        XCTAssertEqual(monitor.poll().sessions.first?.duration(Date()), 150)
        try Data().write(to: file, options: .atomic)
        try append("session_meta", ["id":"two"])
        XCTAssertEqual(monitor.poll().sessions.first?.id, "two")
        try FileManager.default.removeItem(at: file)
        XCTAssertTrue(monitor.poll(force: true).sessions.isEmpty)
    }

    func testUsageAndWindows() throws {
        let limit: [String: Any] = ["limit_id":"codex","primary":["used_percent":22.0,"window_minutes":10080,"resets_at":1800000000],"credits":["balance":"12.50"]]
        let record: [String: Any] = ["usage":["total_tokens":20,"input_tokens":16,"cached_input_tokens":4,"output_tokens":4],"response_id":"r","model":"test"]
        try append("token_usage_record", record)
        try append("token_usage_record", record)
        try event("token_count", ["info":["total_token_usage":["total_tokens":20]],"rate_limits":limit])
        try event("token_count", ["rate_limits":["limit_id":"other","primary":["used_percent":99.0]]])
        let r = monitor.poll()
        let q = try XCTUnwrap(r.quota)
        XCTAssertEqual(q.limits.count, 1)
        XCTAssertEqual(q.limits.first?.label, "周额度")
        XCTAssertEqual(q.limits.first?.remaining, 78)
        XCTAssertEqual(q.limits.first?.valid(Date(timeIntervalSince1970: 1800000001)), false)
        let stats = r.aggregate(1, ending: q.date)
        XCTAssertEqual(stats.usage.total, 20)
        XCTAssertEqual(stats.usage.cached, 4)
        XCTAssertEqual(stats.models["test"], 20)
        XCTAssertEqual(stats.projects["Orbit"], 20)
    }

    func testCumulativeAcrossDays() throws {
        func emit(_ value: Int) throws { try event("token_count", ["info":["total_token_usage":["total_tokens":value]]]) }
        try emit(500)
        try emit(500)
        stamp = "2026-12-12T11:00:00.000Z"
        try event("task_started", ["turn_id":"new"])
        try emit(703)
        let r = monitor.poll()
        let end = try Date.ISO8601FormatStyle(includingFractionalSeconds:true).parse(stamp)
        XCTAssertEqual(r.aggregate(1,ending:end).usage.total, 203)
        XCTAssertEqual(r.aggregate(7,ending:end).usage.total, 703)
        XCTAssertEqual(r.sessions.first?.usage.total, 203)
    }

    func testVisibilityAndCommandOptIn() throws {
        try append("response_item", ["type":"reasoning","content":[["text":"hidden"]]])
        try append("response_item", ["type":"message","role":"user","content":[["type":"input_text","text":"private"]]])
        XCTAssertEqual(monitor.poll().sessions.first?.summary, "")
        try append("response_item", ["type":"message","role":"assistant","phase":"commentary","content":[["type":"output_text","text":"正在检查 token=exampleValue"]]])
        try event("item_completed", ["item":["type":"CommandExecution","exit_code":1,"aggregated_output":"sample /Users/person/Some"]])
        let r = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(r.summary, "正在检查 •••")
        XCTAssertEqual(r.commands.last?.bad, true)
        XCTAssertFalse(r.commands.last!.output!.contains("sample"))
        let cmd = try XCTUnwrap(monitor.poll(showOutput:true).sessions.first?.commands.last?.output)
        XCTAssertTrue(cmd.contains("sample"))
        XCTAssertFalse(cmd.contains("person"))
    }

    func testToolReturnAndReasoningSwitchPhaseWithoutReplacingPublicText() throws {
        try event("agent_message", ["message":"正在核对布局"])
        try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":"a"])
        try append("response_item", ["type":"function_call", "name":"exec_command", "call_id":"b"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .working)
        try append("response_item", ["type":"custom_tool_call_output", "call_id":"a", "output":"private"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .working)
        try append("response_item", ["type":"function_call_output", "call_id":"b", "output":"private"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .thinking)
        try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":"c"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .working)
        try append("response_item", ["type":"custom_tool_call_output", "call_id":"c", "output":"private"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .thinking)
        try event("agent_message", ["message":"正在核对图标"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .working)
        try event("item_completed", ["item":["type":"Reasoning", "raw_content":"private"]])
        let next = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(next.phase, .thinking)
        XCTAssertEqual(next.summary, "正在核对图标")
        XCTAssertFalse(next.steps.contains { $0.title.contains("private") || $0.output != nil })
        try event("request_user_input")
        try append("response_item", ["type":"reasoning","content":[["text":"private"]]])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .waiting)
        try event("task_complete")
        try event("agent_reasoning", ["text":"private"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .done)
    }

    func testThinkingMetadataIsBoundToTurn() throws {
        try event("task_started", ["turn_id":"current"])
        try event("agent_message", ["message":"progress"])
        try event("item_started", ["turn_id":"old", "item":["type":"Reasoning"]])
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .working)
        try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":"missing"])
        try append("response_item", ["type":"reasoning", "summary":[["text":"private"]]])
        let current = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(current.phase, .thinking)
        XCTAssertEqual(current.summary, "progress")
    }

    func testPlanLateRecordAndTerminalState() throws {
        try event("task_started", ["turn_id":"focused"])
        try event("plan_updated", ["plan":[["step":"first","status":"completed"],["step":"second","status":"in_progress"]]])
        try event("item_started",["item":["type":"CommandExecution"]])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        try append("token_usage_record",["model":"gpt-6.2-sol","turn_id":"focused","usage":["input_tokens":200,"output_tokens":14]])
        try append("token_usage_record",["model":"other","turn_id":"old","usage":["input_tokens":500,"output_tokens":20]])
        try event("token_count",["info":["model_context_window":1000,"last_token_usage":["total_tokens":214]]])
        try event("task_complete")
        try event("item_completed",["item":["type":"CommandExecution","exit_code":0]])
        let s = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(s.phase,.done)
        XCTAssertEqual(s.usage.total,214)
        XCTAssertEqual(s.lifetime.total,734)
        XCTAssertEqual(s.turn.occupancy,0.214)
        XCTAssertEqual(s.turn.completedSteps,1)
        XCTAssertEqual(s.turn.plannedSteps,2)
        XCTAssertEqual(s.turn.activeStep,"second")
        XCTAssertEqual(s.model,"gpt-6.2-sol")
    }

    func testFileEventsObserveAppendAndReplacement() throws {
        let changed = expectation(description:"append wakes reader")
        let replaced = expectation(description:"directory observes replacement")
        let fileURL = try XCTUnwrap(file)
        let parent = fileURL.deletingLastPathComponent()
        let events = SourceEvents { batch in
            if batch.contains(fileURL) { changed.fulfill() }
        }
        events.watch([fileURL])
        try event("item_started", ["item":["type":"CommandExecution"]])
        wait(for:[changed], timeout:2)
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        events.watch([])
        let directoryEvents = SourceEvents { batch in
            if batch.contains(parent) { replaced.fulfill() }
        }
        directoryEvents.watch([parent])
        try Data().write(to:fileURL,options:.atomic)
        wait(for:[replaced],timeout:2)
        XCTAssertTrue(monitor.poll().sessions.isEmpty)
        directoryEvents.watch([])
    }

    func testLiveWriteBurstDeliversCompleteLinesAcrossSessions() throws {
        let first = try XCTUnwrap(file)
        let second = root.appendingPathComponent("rollout-other.jsonl")
        try Data().write(to: second)
        let a = DispatchSemaphore(value: 0)
        let b = DispatchSemaphore(value: 0)
        let events = SourceEvents { paths in
            if paths.contains(first) { a.signal() }
            if paths.contains(second) { b.signal() }
        }
        events.watch([first, second])
        defer { events.watch([]) }
        XCTAssertEqual(monitor.poll().sessions.first?.phase, .thinking)
        let call = Data(#"{"type":"response_item","timestamp":"2026-12-11T11:00:01Z","payload":{"type":"custom_tool_call","name":"exec","call_id":"burst"}}"#.utf8)
        try write(call)
        XCTAssertEqual(a.wait(timeout: .now() + 2), .success)
        XCTAssertEqual(monitor.poll(written: [first]).sessions.first?.phase, .thinking)
        try write(Data([10]))
        try Data([10]).write(to: second)
        XCTAssertEqual(b.wait(timeout: .now() + 2), .success)
        XCTAssertEqual(a.wait(timeout: .now() + 2), .success)
        XCTAssertEqual(monitor.poll(written: [first]).sessions.first?.phase, .working)
        stamp = "2026-12-11T11:00:02Z"
        try append("response_item", ["type":"custom_tool_call_output", "call_id":"burst"])
        XCTAssertEqual(a.wait(timeout: .now() + 2), .success)
        XCTAssertEqual(monitor.poll(written: [first]).sessions.first?.phase, .thinking)
    }

    func testCommandTakesPriorityOverExistingSummaryAndClearsOnReturn() throws {
        try event("agent_message", ["message":"正在核对进度"])
        try append("response_item", ["type":"function_call","name":"js","call_id":"a"])
        try append("response_item", ["type":"custom_tool_call","name":"exec","call_id":"b"])
        let running = try XCTUnwrap(monitor.poll(written:[file]).sessions.first)
        XCTAssertEqual(running.executionTitle, "正在运行命令")
        XCTAssertEqual(running.summary, "正在核对进度")
        try append("response_item", ["type":"custom_tool_call_output","call_id":"b"])
        XCTAssertEqual(monitor.poll(written:[file]).sessions.first?.executionTitle, "正在调用工具")
        try append("response_item", ["type":"function_call_output","call_id":"a"])
        let back = try XCTUnwrap(monitor.poll(written:[file]).sessions.first)
        XCTAssertNil(back.executionTitle)
        XCTAssertEqual(back.stage(back.updated), .thinking)
        try event("item_completed", ["item":["type":"Reasoning"],"completed_at_ms":1797048000000])
        try append("response_item", ["type":"reasoning"])
        let output = try XCTUnwrap(monitor.poll(written:[file]).sessions.first)
        XCTAssertEqual(output.stage(output.updated.addingTimeInterval(0.15)), .thinking)
    }

    func testConfirmedCommandExitSkipsGraceButDetachedCallKeepsIt() throws {
        var feedback = ExecutionFeedback()
        var board = SessionBoard()
        func display(_ time: Double) throws -> Stage {
            let s = try XCTUnwrap(monitor.poll(written: [file]).sessions.first)
            board.refresh([s], now: s.updated, indexing: false)
            let current = try XCTUnwrap(board.focused)
            let stage = current.stage(s.updated)
            feedback.update(current, stage: stage, at: time)
            return feedback.display(stage)
        }
        try event("agent_message", ["message":"进度保持滚动"])
        XCTAssertEqual(try display(0), .thinking)
        try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":"first"])
        XCTAssertEqual(try display(1), .working)
        try event("item_completed", ["item":["type":"CommandExecution", "process_id":"133", "exit_code":0]])
        XCTAssertEqual(try display(1.03), .working)
        try append("response_item", ["type":"custom_tool_call_output", "call_id":"first"])
        XCTAssertEqual(try display(1.04), .thinking)
        try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":"second"])
        XCTAssertEqual(try display(1.07), .working)
        try append("response_item", ["type":"custom_tool_call_output", "call_id":"second"])
        XCTAssertEqual(try display(1.17), .working)
        try append("response_item", ["type":"message","role":"developer",
            "content":[["type":"input_text","text":"<command_sessions>running 456</command_sessions>"]]])
        XCTAssertEqual(try display(1.19), .working)
        try event("item_completed", ["item":["type":"CommandExecution","process_id":"456","exit_code":0]])
        XCTAssertEqual(try display(1.55), .thinking)
        try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":"poll"])
        XCTAssertEqual(try display(2), .working)
        try append("response_item", ["type":"custom_tool_call_output", "call_id":"poll"])
        XCTAssertEqual(try display(2.02), .working)
        try append("response_item", ["type":"message","role":"developer",
            "content":[["type":"input_text","text":"<command_sessions>none</command_sessions>"]]])
        XCTAssertEqual(try display(2.03), .thinking)
        XCTAssertEqual(board.focused?.summary, "进度保持滚动")
    }

    func testOversizedResultRequiresNewlineAndOnlyFinishesItsOwnCall() throws {
        try event("agent_message", ["message":"进度保持滚动"])
        for id in ["one","two"] {
            try append("response_item", ["type":"custom_tool_call", "name":"exec", "call_id":id])
        }
        func stage() throws -> Stage {
            try XCTUnwrap(monitor.poll(written: [file]).sessions.first).phase
        }
        func writeResult(_ id: String) throws {
            let header = #"{"timestamp":"2026-12-11T11:00:00.000Z","type":"response_item","payload":{"type":"custom_tool_call_output","call_id":"\#(id)","output":[{"type":"text","text":""#
            try write(Data(header.utf8))
            try write(Data(repeating: 65, count: 2_100_000))
            try write(Data(#""}]}}"#.utf8))
        }
        XCTAssertEqual(try stage(), .working)
        try writeResult("one")
        try write(Data([10]))
        XCTAssertEqual(try stage(), .working)
        try writeResult("other")
        try write(Data([10]))
        XCTAssertEqual(try stage(), .working)
        try writeResult("two")
        XCTAssertEqual(try stage(), .working)
        try write(Data([10]))
        XCTAssertEqual(try stage(), .thinking)
        let session = try XCTUnwrap(monitor.poll(force:true).sessions.first)
        XCTAssertEqual(session.summary, "进度保持滚动")
        XCTAssertNil(session.executionTitle)
        XCTAssertFalse(session.steps.contains { $0.output != nil })
        XCTAssertEqual(try XCTUnwrap(Monitor(root:root).poll().sessions.first).phase, .thinking)
    }

    func testLiveBoardDoesNotPulseOnCompletedReasoningOrProgress() throws {
        var board = SessionBoard()
        func displayed() throws -> Stage {
            let session = try XCTUnwrap(monitor.poll(written: [file]).sessions.first)
            board.refresh([session], now: session.updated, indexing: false)
            return try XCTUnwrap(board.focused).stage(session.updated)
        }
        try event("item_completed", ["item":["type":"Reasoning"],"completed_at_ms":1797048000000])
        XCTAssertEqual(try displayed(), .thinking)
        try append("response_item", ["type":"reasoning"])
        XCTAssertEqual(try displayed(), .thinking)
        try event("agent_message", ["message":"检查进度"])
        XCTAssertEqual(try displayed(), .thinking)
        try append("response_item", ["type":"custom_tool_call","name":"exec","call_id":"cmd"])
        XCTAssertEqual(try displayed(), .working)
        try event("item_completed", ["item":["type":"CommandExecution","exit_code":0]])
        XCTAssertEqual(try displayed(), .working)
        try append("response_item", ["type":"custom_tool_call_output","call_id":"cmd"])
        XCTAssertEqual(try displayed(), .thinking)
        try event("task_complete")
        XCTAssertEqual(try displayed(), .done)
    }

    func testForegroundModelResumesBetweenActions() throws {
        func display(_ seconds: Double = 0) throws -> Stage {
            let s = try XCTUnwrap(monitor.poll().sessions.first)
            return s.stage(s.updated.addingTimeInterval(seconds))
        }
        XCTAssertEqual(try display(), .thinking)
        try event("item_completed", ["item":["type":"Reasoning"],"completed_at_ms":1797048000000])
        try append("response_item", ["type":"reasoning"])
        XCTAssertEqual(try display(), .working)
        XCTAssertEqual(try display(2), .thinking)
        try event("agent_message", ["message":"正在核对"])
        XCTAssertEqual(try display(2), .thinking)
        try append("response_item", ["type":"custom_tool_call","name":"exec","call_id":"x"])
        XCTAssertEqual(try display(30), .working)
        try append("response_item", ["type":"custom_tool_call_output","call_id":"x"])
        XCTAssertEqual(try display(), .thinking)
        try event("request_user_input", ["call_id":"w"])
        XCTAssertEqual(try display(20), .waiting)
        try event("task_complete")
        XCTAssertEqual(try display(20), .done)
    }

    func testBackgroundDoesNotMaskForegroundTransitions() throws {
        func current() throws -> Session { try XCTUnwrap(monitor.poll(written: [file]).sessions.first) }
        func background() throws {
            try append("response_item", ["type":"message","role":"developer",
                "content":[["type":"input_text","text":"<command_sessions>running 123</command_sessions>"]]])
        }
        try background()
        let initial = try current()
        XCTAssertEqual(initial.stage(initial.updated), .working)
        try event("item_completed", ["item":["type":"Reasoning"],"completed_at_ms":1797048000000])
        try append("response_item", ["type":"reasoning"])
        let model = try current()
        XCTAssertEqual(model.stage(model.updated), .thinking)
        XCTAssertEqual(model.stage(model.updated.addingTimeInterval(0.15)), .thinking)
        XCTAssertEqual(model.backgroundCount, 1)
        try event("item_started", ["item":["type":"CommandExecution","id":"cmd"]])
        let item = try current()
        XCTAssertEqual(item.stage(item.updated), .working)
        try event("item_completed", ["item":["type":"CommandExecution","id":"cmd","exit_code":0]])
        let modelAgain = try current()
        XCTAssertEqual(modelAgain.stage(modelAgain.updated), .thinking)
        try append("response_item", ["type":"custom_tool_call","name":"exec","call_id":"a"])
        try append("response_item", ["type":"function_call","name":"js","call_id":"b"])
        let command = try current()
        XCTAssertEqual(command.stage(command.updated.addingTimeInterval(10)), .working)
        XCTAssertEqual(command.executionTitle, "正在运行命令")
        try append("response_item", ["type":"custom_tool_call_output","call_id":"a"])
        let remaining = try current()
        XCTAssertEqual(remaining.stage(remaining.updated), .working)
        try append("response_item", ["type":"function_call_output","call_id":"b"])
        try background()
        let back = try current()
        XCTAssertEqual(back.stage(back.updated), .thinking)
        try event("item_completed", ["item":["type":"CommandExecution","process_id":"123","exit_code":0]])
        let ended = try current()
        XCTAssertEqual(ended.stage(ended.updated), .thinking)
        XCTAssertNil(ended.executionTitle)
        XCTAssertEqual(ended.backgroundCount, 0)
    }

    func testBackgroundCompletionAndForegroundReasoning() throws {
        try append("response_item",["type":"message","role":"developer",
            "content":[["type":"input_text","text":"<command_sessions>running 123 456 | exited; poll to collect 789</command_sessions>"]]])
        try event("item_completed",["item":["type":"CommandExecution","process_id":"123","exit_code":0]])
        let live = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(live.stage(live.updated.addingTimeInterval(20)),.working)
        try event("item_started",["item":["type":"Reasoning"]])
        let thinking = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(thinking.stage(thinking.updated),.thinking)
        try event("item_completed",["item":["type":"CommandExecution","process_id":"456","exit_code":0]])
        let returned = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(returned.stage(returned.updated),.thinking)
        try event("agent_message",["message":"检查进展"])
        let after = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(after.stage(after.updated.addingTimeInterval(2)),.thinking)
    }

    func testCommandSessionsSurviveForegroundReturnAndReasoning() throws {
        func command(_ value: String, role: String = "developer") throws {
            try append("response_item",["type":"message","role":role,
                "content":[["type":"input_text","text":"<command_sessions>\(value)</command_sessions>"]]])
        }
        try command("running 456",role:"user")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.thinking)
        try append("response_item",["type":"custom_tool_call","name":"exec","call_id":"a"])
        try append("response_item",["type":"custom_tool_call_output","call_id":"a"])
        try command("running 456 789 exited; poll to collect 12")
        try event("item_started",["item":["type":"Reasoning"]])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        try append("response_item",["type":"reasoning"])
        try command("running 789")
        let active = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(active.phase,.working)
        XCTAssertTrue(active.summary.isEmpty)
        XCTAssertFalse(active.steps.contains { $0.title.contains("789") })
        try command("exited; poll to collect 789")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.thinking)
        try command("running 78")
        try event("request_user_input",["call_id":"w"])
        try command("running 78")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.waiting)
        try event("task_complete")
        try command("running 78")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.done)
        try event("task_started",["turn_id":"second"])
        try event("agent_reasoning")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.thinking)
    }

    func testReasoningCompletionAndConcurrentWork() throws {
        try event("item_completed",["item":["type":"Reasoning"],"completed_at_ms":1797048000000])
        try append("response_item",["type":"reasoning"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        try event("item_started",["item":["type":"Reasoning"]])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.thinking)
        for id in ["a","b"] {
            try append("response_item",["type":"function_call","name":"exec_command","call_id":id])
        }
        try event("agent_reasoning")
        try append("response_item",["type":"function_call_output","call_id":"a"])
        try append("response_item",["type":"reasoning"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        try append("response_item",["type":"function_call_output","call_id":"b"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.thinking)
        try event("item_started",["item":["type":"CommandExecution","id":"live"]])
        try event("agent_reasoning")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        try event("item_completed",["item":["type":"CommandExecution","id":"live","exit_code":0]])
        try event("agent_reasoning")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.thinking)
    }

    func testWaitAndFinish() throws {
        try append("response_item", ["type":"function_call","name":"request_user_input_async","call_id":"1"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.waiting)
        try append("response_item", ["type":"function_call_output","call_id":"1"])
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.working)
        try event("turn_aborted")
        XCTAssertEqual(monitor.poll().sessions.first?.phase,.stopped)
    }

    func testContinuationAndCopiedSegment() throws {
        let record: [String: Any] = ["usage":["total_tokens":10],"response_id":"r1"]
        try append("token_usage_record", record)
        try FileManager.default.copyItem(at: file, to: root.appendingPathComponent("rollout-copy.jsonl"))
        file = root.appendingPathComponent("rollout-continued.jsonl")
        try Data().write(to: file)
        stamp = "2026-12-12T11:00:00.000Z"
        try append("session_meta", ["id":"one","history_base":["thread_id":"one"]])
        try event("task_started")
        try append("token_usage_record", ["usage":["total_tokens":13],"response_id":"r2"])
        let r = monitor.poll()
        XCTAssertEqual(r.sessions.count, 1)
        let end = try Date.ISO8601FormatStyle(includingFractionalSeconds:true).parse(stamp)
        XCTAssertEqual(r.aggregate(7,ending:end).usage.total, 23)
        XCTAssertEqual(r.aggregate(1,ending:end).usage.total, 13)
        XCTAssertEqual(r.sessions.first?.usage.total, 13)
    }

    func testForkPreservesIdentityAndChildLink() throws {
        try Data().write(to: file)
        try append("session_meta", ["id":"two", "forked_from_id":"one", "source":["subagent":["thread_spawn":["parent_thread_id":"one"]]]])
        try append("session_meta", ["id":"one"])
        try event("task_started")
        let s = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(s.id, "two")
        XCTAssertEqual(s.parent, "one")
        XCTAssertEqual(s.stage(Date(timeIntervalSince1970: 1800000000)), .quiet)
    }

    func testRealWindowLabelsAndBounds() throws {
        try event("token_count", ["rate_limits":[
            "primary":["window_minutes":300,"used_percent":35.0],
            "secondary":["window_minutes":10080,"used_percent":110.0]
        ]])
        let limits = try XCTUnwrap(monitor.poll().quota?.limits)
        XCTAssertEqual(limits.map { $0.label }, ["5 小时", "周额度"])
        XCTAssertEqual(limits.map { $0.remaining }, [65, 0])
    }

    func testOversizedRecordAndInvalidLineDoNotHideNextEvent() throws {
        try write(Data(repeating: 32, count: 2_097_153))
        try write(Data([10, 123, 10]))
        try event("task_complete", ["last_agent_message":"已完成测试"])
        let session = try XCTUnwrap(monitor.poll().sessions.first)
        XCTAssertEqual(session.phase, .done)
        XCTAssertEqual(session.summary, "已完成测试")
    }

    func testStickyFocusAndIndependentProjects() throws {
        var a = Session()
        a.id = "a"; a.project = "Same"; a.projectID = "/one/Same"
        a.phase = .working; a.start = Date(); a.updated = Date()
        var b = a
        b.id = "b"; b.projectID = "/two/Same"; b.start = Date().addingTimeInterval(1)
        var pick = TaskSelection()
        let now = Date()
        pick.reconcile([a,b], now: now, indexing: false)
        pick.reconcile([b,a], now: now, indexing: false)
        XCTAssertEqual(pick.current, a.id)
        XCTAssertEqual([b,a].stableTasks().map(\.id), ["a","b"])
        let list = [a,b].projects(current: pick.current, now: now)
        XCTAssertEqual(list.count, 2)
        XCTAssertNotEqual(list.first?.label, list.last?.label)
        a.phase = .done
        pick.reconcile([b,a], now: now, indexing: false)
        XCTAssertEqual(pick.current, b.id)
        pick.select(a.id)
        pick.reconcile([b,a], now: now, indexing: false)
        XCTAssertEqual(pick.current, a.id)
        var restored = TaskSelection(manual: pick.manual)
        restored.reconcile([b], now: now, indexing: true)
        XCTAssertEqual(restored.manual, a.id)
        restored.reconcile([b,a], now: now, indexing: false)
        XCTAssertEqual(restored.current, a.id)
        restored.reconcile([b], now: now, indexing: false)
        XCTAssertNil(restored.manual)
        XCTAssertEqual(restored.current, b.id)
    }

    func testAllProjectsAndSiblingTasksVisible() throws {
        var tasks = (0..<18).map { n -> Session in
            var task = Session()
            task.id = "\(n)"; task.project = "P\(n)"; task.projectID = "/\(task.project)"
            return task
        }
        var new = tasks[12]
        new.id = "another"; new.phase = .working; new.updated = Date()
        tasks.append(new)
        let projects = tasks.projects(current: nil, now: Date())
        XCTAssertEqual(projects.count, 18)
        XCTAssertEqual(projects.first?.sessions.count, 2)
        XCTAssertEqual(projects.first?.chosen.id, new.id)
    }

    func testPerRequestPricesAndUnknown() throws {
        let normal = Usage(["input_tokens":100000,"cached_input_tokens":50000,"cache_write_input_tokens":10000,"output_tokens":2000])
        XCTAssertEqual(APIAmount(normal, model:"gpt-6.3-astra").dollars, 0.52, accuracy: 0.000001)
        XCTAssertEqual(APIAmount(normal, model:"gpt-6.2-sol").dollars, 0.13, accuracy: 0.000001)
        let long = Usage(["input_tokens":300000,"cached_input_tokens":200000,"output_tokens":10000])
        XCTAssertEqual(APIAmount(long, model:"gpt-6.2-astra").dollars, 2.36, accuracy: 0.000001)
        XCTAssertEqual(APIAmount(normal, model:"other").unknown, 102000)
        XCTAssertEqual(APIAmount(Usage(["input_tokens":272000]),model:"gpt-6.3-astra").dollars, 2.176, accuracy: 0.000001)
    }

    func testQuotaProjectionResetsAndAggregates() throws {
        let t = try Date.ISO8601FormatStyle(includingFractionalSeconds: true).parse(stamp)
        let reset = Int(t.timeIntervalSince1970) + 9000
        func emit(_ used: Double, _ offset: Int, _ model: String = "gpt-6.3-astra") throws {
            try append("token_usage_record", ["model":model, "usage":["input_tokens":100000, "cached_input_tokens":0, "output_tokens":5000]])
            try event("token_count", ["rate_limits":["primary":["window_minutes":300,"used_percent":used,"resets_at":reset+offset]]])
        }
        try emit(0, 1)
        var data = monitor.poll()
        let old = try XCTUnwrap(data.quota?.limits.first)
        XCTAssertNil(data.equivalent(for:old,at:t)?.total)
        try emit(10,0)
        data = monitor.poll()
        let window = try XCTUnwrap(data.quota?.limits.first)
        let money = try XCTUnwrap(data.equivalent(for:window,at:t,projectID:"/Users/person/Orbit"))
        XCTAssertEqual(money.used.dollars, 2, accuracy: 0.0001)
        XCTAssertEqual(money.project.dollars, 2, accuracy: 0.0001)
        XCTAssertEqual(money.remaining, 18)
        XCTAssertEqual(money.total, 20)
        XCTAssertNil(data.equivalent(for:window,at:t.addingTimeInterval(9001)))
        try emit(15, 600)
        data = monitor.poll()
        let fresh = try XCTUnwrap(data.quota?.limits.first)
        XCTAssertEqual(data.equivalent(for:fresh,at:t)?.used.dollars, 1)
        XCTAssertNil(data.equivalent(for:fresh,at:t)?.total)
        try emit(15, 0, "other")
        data = monitor.poll()
        let next = try XCTUnwrap(data.quota?.limits.first)
        XCTAssertNil(data.equivalent(for:next,at:t)?.total)
        let stats = data.aggregate(1, ending: t)
        XCTAssertEqual(stats.projectAPI["Orbit"]?.dollars, 3)
        XCTAssertEqual(stats.modelAPI["other"]?.unknown, 105000)
    }

    func testLocalReadWhenRequested() throws {
        try XCTSkipUnless(ProcessInfo.processInfo.environment["QUOTAFLOW_READ_CHECK"] == "1")
        let reader = Monitor(root: Monitor.defaultRoot)
        let start = Date()
        let data = reader.poll()
        let first = Date()
        let update = reader.poll()
        let ms = Int(Date().timeIntervalSince(first) * 1000)
        let current = data.ranked(first).first
        print("Read check: files=\(data.sessions.count), live=\(data.sessions.filter { $0.stage(first).live }.count), windows=\(data.quota?.limits.count ?? 0), steps=\(current?.steps.count ?? 0), commands=\(current?.commands.count ?? 0), summary=\(current?.summary.isEmpty == false), load=\(first.timeIntervalSince(start)), incremental=\(ms)ms")
        let week = data.insights(from:first.addingTimeInterval(-6*86400),to:first,now:first)
        print("Read check: cache available",week.usage.cacheRatio != nil,"request hit available",week.usage.requestHitRatio != nil,"priced",week.usage.api.priced > 0,"measured turns",week.work.timed,"has request speed",data.sessions.contains { $0.requestRate != nil })
        for (day, total) in data.aggregate(7, ending: first).days.sorted(by: { $0.key < $1.key }) {
            print("Daily", day.ISO8601Format(), total.total)
        }
        if let window = data.quota?.limits.first,
           let value = data.equivalent(for: window, at: first, projectID: current?.projectID) {
            print("Cycle",window.used,"priced",value.used.priced,"unknown",value.used.unknown,"projection",value.total != nil, "project estimate",value.project.priced > 0,"projects",data.ranked(first).projects(current: nil, now:first).count)
        }
        XCTAssertFalse(update.sessions.isEmpty)
        XCTAssertNotNil(data.quota)
        XCTAssertGreaterThan(data.aggregate(7, ending:first).usage.total, 0)
    }
}
