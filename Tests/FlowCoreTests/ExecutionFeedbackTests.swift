import XCTest
@testable import FlowCore

final class ExecutionFeedbackTests: XCTestCase {
    private func session(_ id: String = "a", _ count: Int = 0, _ title: String? = nil) -> Session {
        var s = Session()
        s.id = id
        s.start = Date(timeIntervalSince1970: 100)
        s.executionTitle = title
        s.turn.work.tools = count
        return s
    }

    func testShortToolReturnsToThinkingBeforePulseEnds() {
        var f = ExecutionFeedback()
        f.update(session(), stage: .thinking, at: 0)
        f.update(session("a", 1, "命令"), stage: .working, at: 1)
        XCTAssertEqual(f.pulseUntil, 1.25)
        f.update(session("a", 1), stage: .thinking, at: 1.04)
        XCTAssertEqual(f.display(.thinking), .working)
        XCTAssertEqual(f.heldTitle, "命令")
        f.update(session("a", 1), stage: .thinking, at: 1.095)
        XCTAssertEqual(f.display(.thinking), .thinking)
        XCTAssertNil(f.heldTitle)
        XCTAssertEqual(f.deadline, 1.25)
        f.update(session("a", 1), stage: .thinking, at: 1.26)
        XCTAssertNil(f.deadline)
    }

    func testForegroundToBackgroundHandoffNeverFlashesPurple() {
        var f = ExecutionFeedback()
        f.update(session(), stage: .thinking, at: 0)
        f.update(session("a", 1, "命令"), stage: .working, at: 1)
        f.update(session("a", 1), stage: .thinking, at: 1.815)
        XCTAssertEqual(f.display(.thinking), .working)
        f.update(session("a", 1, "后台"), stage: .working, at: 1.829)
        XCTAssertNil(f.deadline)
        XCTAssertEqual(f.heldTitle, "后台")
        f.update(session("a", 1), stage: .thinking, at: 2.665)
        f.update(session("a", 1), stage: .thinking, at: 2.716)
        XCTAssertEqual(f.display(.thinking), .thinking)
    }

    func testBurstAndSingleWriteTool() {
        var f = ExecutionFeedback()
        f.update(session(), stage: .thinking, at: 0)
        f.update(session("a", 1), stage: .thinking, at: 1)
        XCTAssertEqual(f.display(.thinking), .thinking)
        XCTAssertEqual(f.pulseUntil, 1.25)
        f.update(session("a", 2, "命令"), stage: .working, at: 1.125)
        f.update(session("a", 2), stage: .thinking, at: 1.14)
        f.update(session("a", 3, "编辑"), stage: .working, at: 1.16)
        XCTAssertEqual(f.heldTitle, "编辑")
        XCTAssertEqual(f.deadline ?? 0, 1.41, accuracy: 0.001)
        f.update(session("a", 3, "编辑"), stage: .working, at: 1.42)
        XCTAssertNil(f.deadline)
        XCTAssertEqual(f.display(.working), .working)
    }

    func testSwitchTurnAndPriorityStatesCancelAllFeedback() {
        var f = ExecutionFeedback()
        f.update(session(), stage: .thinking, at: 0)
        f.update(session("a", 1, "命令"), stage: .working, at: 1)
        f.update(session("a", 1), stage: .thinking, at: 1.01)
        for stage in [Stage.waiting,.failed,.done,.stopped,.quiet,.idle] {
            var copy = f
            copy.update(session("a", 1), stage: stage, at: 1.02)
            XCTAssertNil(copy.deadline)
            XCTAssertNil(copy.heldTitle)
            XCTAssertEqual(copy.display(stage), stage)
        }
        var newTurn = session()
        newTurn.start = Date(timeIntervalSince1970: 200)
        for target in [session("b", 90), newTurn] {
            var copy = f
            copy.update(target, stage: .thinking, at: 1.02)
            XCTAssertNil(copy.deadline)
            XCTAssertNil(copy.heldTitle)
            XCTAssertEqual(copy.display(.thinking), .thinking)
        }
    }

    func testConfirmedExitChangesTextImmediatelyAndReversesInFlightBlend() {
        var f = ExecutionFeedback()
        f.update(session(), stage: .thinking, at: 0)
        f.update(session("a", 1, "命令"), stage: .working, at: 1)
        let mid = f.blend.value(at: 1.04)
        XCTAssertGreaterThan(mid, 0)
        XCTAssertLessThan(mid, 1)
        var back = session("a", 1)
        back.confirmedReturn = true
        f.update(back, stage: .thinking, at: 1.04)
        XCTAssertEqual(f.display(.thinking), .thinking)
        XCTAssertNil(f.heldTitle)
        XCTAssertEqual(f.blend.value(at: 1.04), mid)
        let reversing = f.blend.value(at: 1.09)
        XCTAssertLessThan(reversing, mid)
        f.update(session("a", 2, "命令"), stage: .working, at: 1.09)
        XCTAssertEqual(f.blend.value(at: 1.09), reversing)
        XCTAssertEqual(f.pulseStart, 1, "A rapid second call must not restart the glint")
        XCTAssertEqual(f.blend.value(at: 1.24), 1)
        f.update(back, stage: .thinking, at: 2)
        XCTAssertNotNil(f.nextWake)
        XCTAssertNil(f.heldTitle)
        f.update(back, stage: .thinking, at: 2.25)
        XCTAssertNil(f.nextWake)
        XCTAssertEqual(f.blend.value(at: 2.25), 0)
    }

    func testFirstExecutionFrameAndReversalAtBothRefreshRates() throws {
        for hz in [60.0, 120.0] {
            let interval = 1 / hz
            var feedback = ExecutionFeedback()
            var thinking = session("a", 1)
            thinking.confirmedReturn = true
            feedback.update(session(), stage: .thinking, at: 0, frameInterval: interval)
            feedback.update(session("a", 1, "命令"), stage: .working, at: 1, frameInterval: interval)
            let first = feedback.blend.value(at: 1)
            XCTAssertGreaterThan(first, 0.20)
            XCTAssertLessThan(first, 0.50)
            XCTAssertGreaterThan(feedback.blend.value(at: 1.02), 0.50)
            XCTAssertLessThan(try XCTUnwrap(feedback.blend.end), 1.09)
            let before = feedback.blend.value(at: 1.03)
            feedback.update(thinking, stage: .thinking, at: 1.03, frameInterval: interval)
            XCTAssertEqual(feedback.blend.value(at: 1.03), before)
            let returning = feedback.blend.value(at: 1.06)
            feedback.update(session("a", 2, "命令"), stage: .working, at: 1.06, frameInterval: interval)
            XCTAssertEqual(feedback.blend.value(at: 1.06), returning)
            XCTAssertGreaterThan(feedback.blend.value(at: 1.06 + interval), returning)
        }
    }

    func testHandoffKeepsContinuousColorAndLaterEvidenceEndsGrace() {
        var f = ExecutionFeedback()
        f.update(session("a", 1, "命令"), stage: .working, at: 0)
        f.update(session("a", 1), stage: .thinking, at: 1)
        XCTAssertEqual(f.blend.value(at: 1.01), 1)
        f.update(session("a", 1, "后台"), stage: .working, at: 1.02)
        XCTAssertNil(f.blend.end)
        XCTAssertNil(f.nextWake)
        f.update(session("a", 1), stage: .thinking, at: 2)
        var model = session("a", 1)
        model.confirmedReturn = true
        f.update(model, stage: .thinking, at: 2.01)
        XCTAssertEqual(f.display(.thinking), .thinking)
        XCTAssertNil(f.heldTitle)
    }

    func testSelectionReduceMotionAndWaitingNeverInheritBlend() {
        var f = ExecutionFeedback()
        f.update(session(), stage: .thinking, at: 0)
        f.update(session("a", 1, "命令"), stage: .working, at: 1)
        var reduced = f
        reduced.update(session("a", 1, "命令"), stage: .working, at: 1.01, motion: false)
        XCTAssertNil(reduced.nextWake)
        XCTAssertEqual(reduced.blend.value(at: 1.01), 1)
        var waiting = f
        waiting.update(session(), stage: .waiting, at: 1.01)
        XCTAssertNil(waiting.nextWake)
        XCTAssertNil(waiting.pulseStart)
        for stage in [Stage.working, .thinking] {
            var copy = f
            copy.update(session("b", 3), stage: stage, at: 1.02)
            XCTAssertNil(copy.nextWake)
            XCTAssertEqual(copy.blend.value(at: 1.02), stage == .working ? 1 : 0)
        }
    }
}
