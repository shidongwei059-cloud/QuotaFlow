import CoreGraphics
import Foundation

/// The panel and its contents use the same bounded, gently damped progress.
/// A reversal starts at the last displayed frame, including partial expansion.
package enum IslandMotion {
    package static func interpolate(from: Double, to: Double, fraction: Double) -> Double {
        guard fraction > 0 else { return from }
        guard fraction < 1 else { return to }
        let x = fraction * 7.5
        let t = (1 - (1 + x) * exp(-x)) / (1 - 8.5 * exp(-7.5))
        return from + (to - from) * t
    }

    package static func orb(from compact: CGRect, to card: CGRect, progress: CGFloat) -> CGRect {
        let size = compact.width + (card.width - compact.width) * progress
        let centerX = compact.midX + (card.midX - compact.midX) * progress
        let centerY = compact.midY + (card.midY - compact.midY) * progress
        return CGRect(x: centerX - size / 2, y: centerY - size / 2, width: size, height: size)
    }
}

/// Keep the same text position across both island layouts and successive appends.
package struct LyricClock {
    package static let pause = 0.75
    private var session = ""
    private var text = ""
    private var start = 0.0
    private var duration = 0.0
    private var rate = 0.0

    package init() {}

    package mutating func elapsed(session: String, text: String, distance: Double, rate: Double, at now: Double) -> Double {
        let loop = Self.pause + distance / rate
        var time = 0.0
        if self.session == session, !self.text.isEmpty, text.hasPrefix(self.text) {
            time = max(0, now - start).truncatingRemainder(dividingBy: duration)
            if time > Self.pause { time = Self.pause + (time - Self.pause) * self.rate / rate }
        }
        self.text = text
        self.session = session
        self.rate = rate
        duration = loop
        start = now - time
        return time
    }
}

/// One continuous execution weight for the selected island, even across layout changes.
/// The label switches immediately. A reversal samples the in-flight color and geometry.
package struct ActivityBlend: Equatable {
    private var origin = 0.0
    private var target = 0.0
    private var start = 0.0
    package private(set) var end: TimeInterval?

    package func value(at time: TimeInterval) -> Double {
        guard let end, time < end else { return target }
        let u = max(0, (time - start) / (end - start))
        let remaining = (1 - u) * (1 - u)
        // Make the execution color legible within the first few frames. Keep the
        // gentler return to thinking, including a reversal during a short command.
        let fraction = target > origin ? 1 - remaining * (1 - u) : 1 - remaining
        return origin + (target - origin) * fraction
    }

    mutating func update(working: Bool, animated: Bool, at time: TimeInterval, frameInterval: TimeInterval) {
        let next = working ? 1.0 : 0.0
        if !animated || time >= (end ?? .infinity) { end = nil }
        guard target != next else { return }
        origin = value(at: time)
        target = next
        // The first frame will be presented at the next refresh. Sample that instant
        // on a fresh attack only. An in-flight reversal must retain its exact color.
        start = time - (working && end == nil ? frameInterval : 0)
        // Fast attack, gentler release. Tiny bursts only travel part of the way.
        let duration = (working ? 0.09 : 0.17) * sqrt(abs(target - origin))
        end = animated && duration > 0 ? start + duration : nil
    }
}

/// Presentation only. The log reducer, usage counters and task selection never wait for these deadlines.
package struct ExecutionFeedback: Equatable {
    package static let pulseDuration: TimeInterval = 0.25
    private var sessionID: String?
    private var turn: Date?
    private var tools = 0
    private var executing = false
    private var bridgeUntil: TimeInterval?
    package private(set) var pulseUntil: TimeInterval?
    package private(set) var pulseStart: TimeInterval?
    package private(set) var heldTitle: String?
    package private(set) var blend = ActivityBlend()

    package init() {}

    package var deadline: TimeInterval? { bridgeUntil ?? pulseUntil }
    package var nextWake: TimeInterval? { [deadline, blend.end].compactMap { $0 }.min() }

    package mutating func update(_ session: Session?, stage: Stage, at time: TimeInterval,
                                 motion: Bool = true, frameInterval: TimeInterval = 0) {
        guard let session, stage == .working || stage == .thinking else {
            self = Self()
            return
        }
        let count = session.turn.work.tools
        let running = stage == .working && session.executionTitle != nil
        let sameTurn = sessionID == session.id && turn == session.start
        if !sameTurn {
            self = Self()
            sessionID = session.id
            turn = session.start
        }
        if let end = pulseUntil, time >= end || !motion {
            pulseUntil = nil
            pulseStart = nil
        }
        if let end = bridgeUntil, time >= end || session.confirmedReturn {
            bridgeUntil = nil
            heldTitle = nil
        }
        // A call and its result can arrive in a single file notification.
        if motion && sameTurn && (count > tools || (running && !executing && bridgeUntil == nil)) {
            if pulseStart == nil { pulseStart = time }
            pulseUntil = time + Self.pulseDuration
        }
        if running {
            bridgeUntil = nil
            heldTitle = session.executionTitle
        } else if executing && stage == .thinking && session.source == .codex && !session.confirmedReturn {
            // The desktop client writes background ownership just after the foreground result.
            bridgeUntil = time + 0.05
        } else if bridgeUntil == nil || stage != .thinking {
            bridgeUntil = nil
            heldTitle = nil
        }
        tools = count
        executing = running
        blend.update(working: display(stage) == .working, animated: sameTurn && motion,
                     at: time, frameInterval: frameInterval)
    }

    package func display(_ stage: Stage) -> Stage {
        stage == .thinking && bridgeUntil != nil ? .working : stage
    }
}
