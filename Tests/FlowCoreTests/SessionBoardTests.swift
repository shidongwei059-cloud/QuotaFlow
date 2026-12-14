import XCTest
import Foundation
@testable import FlowCore

final class SessionBoardTests: XCTestCase {
    private let now = Date(timeIntervalSince1970: 1800000000)

    private func session(_ n: Int, project: String = "Orbit", parent: String? = nil) -> Session {
        var s = Session()
        s.id = "task-\(n)"
        s.project = project
        s.projectID = "/projects/\(project)"
        s.start = now.addingTimeInterval(-300 + Double(n))
        s.updated = now.addingTimeInterval(-Double(n))
        s.phase = .working
        s.parent = parent
        return s
    }

    func testProjectFilterRetainsSiblingsAndInlineSelection() {
        let a = session(1), b = session(2), external = session(3, project: "Harbor")
        var board = SessionBoard()
        board.filter(a.projectID)
        board.refresh([external,b,a], now: now, indexing: false)
        XCTAssertEqual(board.overview.map(\.id), [a.id,b.id])
        board.toggle(a.id)
        XCTAssertEqual(board.expanded, a.id)
        board.toggle(b.id)
        XCTAssertEqual(board.expanded, b.id)
        board.refresh([a,external,b], now: now, indexing: false)
        XCTAssertEqual(board.focused?.id,b.id)
        XCTAssertEqual(board.overview.map(\.id), [a.id,b.id])
        board.toggle(b.id)
        XCTAssertNil(board.expanded)
        XCTAssertEqual(board.selected, b.id)
        board.filter(nil)
        board.refresh([external,b,a], now: now, indexing: false)
        XCTAssertEqual(board.overview.count,3)
        XCTAssertNil(board.project)
    }

    func testSelectingAnotherCardClosesDetailsAndTracksLiveChangesInPlace() {
        let a = session(1)
        var b = session(2)
        var board = SessionBoard()
        board.refresh([a, b], now: now, indexing: false)
        board.toggle(a.id)
        board.select(b.id)
        XCTAssertNil(board.expanded)
        for phase in [Stage.working, .thinking, .working, .waiting, .done] {
            b.phase = phase
            board.refresh([b, a], now: now, indexing: false)
            XCTAssertEqual(board.focused?.id, b.id)
            XCTAssertEqual(board.focused?.stage(now), phase)
            XCTAssertEqual(board.overview.map(\.id), [a.id, b.id])
            XCTAssertNil(board.expanded)
        }
    }

    func testBackgroundCompletionDoesNotStealSelection() {
        var board = SessionBoard()
        let a = session(1), b = session(2)
        var c = session(3)
        board.refresh([a,b,c],now:now,indexing:false)
        board.toggle(b.id)
        let order = board.overview.map(\.id)
        for stage in [Stage.waiting,.failed,.done] {
            c.phase = stage
            board.refresh([c,a,b],now:now,indexing:false)
            XCTAssertEqual(board.overview.map(\.id),order)
            XCTAssertEqual(board.expanded,b.id)
            XCTAssertEqual(board.selected,b.id)
        }
    }

    func testLateArrivalAfterEmptyHandoffDoesNotLeaveIslandIdle() {
        var board = SessionBoard()
        var a = session(1)
        board.refresh([a], now: now, indexing: false, autoHandoff: true)
        board.toggle(a.id)
        a.phase = .done
        a.updated = now
        for seconds in [0, 3, 17, 31] {
            XCTAssertFalse(board.refresh([a], now: now.addingTimeInterval(Double(seconds)),
                                         indexing: false, autoHandoff: true))
            XCTAssertEqual(board.selected, a.id)
        }
        var b = session(2, project: "Harbor")
        b.phase = .thinking
        b.updated = now.addingTimeInterval(32)
        XCTAssertTrue(board.refresh([b, a], now: b.updated, indexing: false, autoHandoff: true))
        XCTAssertEqual(board.selected, b.id)
        XCTAssertEqual(board.expanded, b.id)
        XCTAssertEqual(board.focused?.phase, .thinking)
        XCTAssertFalse(board.refresh([session(3), b, a], now: b.updated, indexing: false, autoHandoff: true))
        XCTAssertEqual(board.selected, b.id)
    }

    func testHandoffWaitsForResultAndCompleteIndexThenRespectsScopeAndPriority() {
        var a = session(1)
        let b = session(2), c = session(3)
        var outside = session(4, project: "Harbor")
        outside.phase = .waiting
        var otherTool = session(5)
        otherTool.source = .claude
        otherTool.phase = .waiting
        var board = SessionBoard()
        board.filter(a.projectID)
        board.refresh([a], now: now, indexing: false, source: .codex, autoHandoff: true)
        a.phase = .done
        a.updated = now
        let tasks = [outside, otherTool, b, c, a]
        XCTAssertFalse(board.refresh(tasks, now: now.addingTimeInterval(2.9), indexing: false,
                                     source: .codex, autoHandoff: true))
        XCTAssertEqual(board.selected, a.id)
        XCTAssertFalse(board.refresh(tasks, now: now.addingTimeInterval(3), indexing: true,
                                     source: .codex, autoHandoff: true))
        XCTAssertEqual(board.selected, a.id)
        XCTAssertTrue(board.refresh(tasks, now: now.addingTimeInterval(4), indexing: false,
                                    source: .codex, autoHandoff: true, preferred: [c.id]))
        XCTAssertEqual(board.selected, c.id)
    }

    func testRestoredCompletionAndExplicitReviewHaveDifferentHandoffRules() {
        var a = session(1)
        a.phase = .done
        let b = session(2)
        var board = SessionBoard()
        let later = now.addingTimeInterval(40)
        board.filter(nil, restore: a.id)
        XCTAssertFalse(board.refresh([b], now: later, indexing: true, autoHandoff: true))
        XCTAssertTrue(board.refresh([b, a], now: later, indexing: false, autoHandoff: true))
        XCTAssertEqual(board.selected, b.id)
        board.select(a.id)
        XCTAssertFalse(board.refresh([b, a], now: later, indexing: false, autoHandoff: true))
        var restored = SessionBoard()
        restored.filter(nil, restore: a.id, reviewedTurn: board.reviewedTurn)
        XCTAssertFalse(restored.refresh([b, a], now: later, indexing: false, autoHandoff: true))
        XCTAssertEqual(restored.selected, a.id)
        a.start = now.addingTimeInterval(5)
        a.updated = now.addingTimeInterval(12)
        XCTAssertTrue(restored.refresh([b, a], now: later, indexing: false, autoHandoff: true))
        XCTAssertEqual(restored.selected, b.id)
    }

    func testDisabledHandoffAndResumedSelection() {
        var board = SessionBoard()
        var a = session(1)
        let b = session(2)
        board.refresh([a], now: now, indexing: false)
        a.phase = .stopped
        let later = now.addingTimeInterval(40)
        XCTAssertFalse(board.refresh([b, a], now: later, indexing: false, autoHandoff: false))
        XCTAssertEqual(board.selected, a.id)
        a.phase = .working
        XCTAssertFalse(board.refresh([b, a], now: later, indexing: false, autoHandoff: true))
        XCTAssertEqual(board.selected, a.id)
        a.phase = .failed
        XCTAssertTrue(board.refresh([b, a], now: later, indexing: false, autoHandoff: true))
        XCTAssertEqual(board.selected, b.id)
    }

    func testReadIssuePreservesMissingCardButDoesNotBlockKnownSuccessor() {
        var board = SessionBoard()
        var a = session(1)
        let b = session(2)
        a.phase = .done
        let later = now.addingTimeInterval(40)
        board.filter(nil, restore: a.id)
        XCTAssertFalse(board.refresh([b], now: later, indexing: false, preserveMissing: true, autoHandoff: true))
        XCTAssertEqual(board.selected, a.id)
        XCTAssertTrue(board.refresh([b, a], now: later, indexing: false, preserveMissing: true, autoHandoff: true))
        XCTAssertEqual(board.selected, b.id)
    }

    func testRestoreAcrossPartialLoadAndDifferentProject() {
        let a = session(1), b = session(2), external = session(3, project: "Harbor")
        var board = SessionBoard()
        board.filter(a.projectID,restore:b.id)
        board.refresh([external],now:now,indexing:true)
        XCTAssertNil(board.focused)
        XCTAssertEqual(board.selected,b.id)
        board.refresh([external,a,b],now:now,indexing:false)
        XCTAssertEqual(board.focused?.id,b.id)
        board.filter(external.projectID)
        board.refresh([a,b,external],now:now,indexing:false)
        XCTAssertEqual(board.overview.map(\.id), [external.id])
        XCTAssertEqual(board.focused?.project,"Harbor")
        XCTAssertNil(board.expanded)
    }

    func testFourSlotsNestedAgentsAndOverflow() {
        let sessions = (1...7).map { session($0) }
        let child = session(8, project: "other",parent:sessions[0].id)
        let grandchild = session(9, parent: child.id)
        var board = SessionBoard()
        board.refresh(sessions+[child,grandchild],now:now,indexing:false)
        XCTAssertEqual(board.roots.count,7)
        XCTAssertEqual(board.overview.count,4)
        XCTAssertEqual(board.children[sessions[0].id]?.map(\.id),[child.id,grandchild.id])
        let original = board.all.map(\.id)
        board.toggle(sessions[6].id)
        board.refresh(sessions.reversed()+[child,grandchild],now:now,indexing:false)
        XCTAssertTrue(board.overview.contains(where: { $0.id == sessions[6].id }))
        XCTAssertEqual(board.overview.count,4)
        XCTAssertEqual(board.all.map(\.id),original)
    }

    func testIndexNameRefreshAndPrivacyFallback() throws {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        let root = home.appendingPathComponent("sessions")
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: home) }
        let index = home.appendingPathComponent("session_index.jsonl")
        let file = root.appendingPathComponent("rollout-check.jsonl")
        let logs = """
        {"type":"session_meta","timestamp":"2026-12-12T01:00:00Z","payload":{"id":"test-0001","cwd":"/Orbit"}}
        {"type":"event_msg","timestamp":"2026-12-12T01:00:01Z","payload":{"type":"task_started"}}
        {"type":"response_item","timestamp":"2026-12-12T01:00:02Z","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"private user message"}]}}
        """ + "\n"
        try Data(logs.utf8).write(to:file)
        let monitor = Monitor(root:root)
        XCTAssertEqual(monitor.poll().sessions.first?.cardTitle, "会话 · 0001")
        let text = #"{"id":"test-0001","thread_name":"检查消息列表"}"#
        try Data(text.utf8).write(to:index)
        XCTAssertEqual(monitor.poll(force:true).sessions.first?.cardTitle, "检查消息列表")
        try Data((text + "\n" + #"{"id":"test-0001","thread_name":"检查缓存 password=important"}"#).utf8).write(to:index)
        XCTAssertEqual(monitor.poll(force:true).sessions.first?.cardTitle, "检查缓存 •••")
        try FileManager.default.removeItem(at:index)
        XCTAssertEqual(monitor.poll(force:true).sessions.first?.cardTitle, "会话 · 0001")
    }
}
