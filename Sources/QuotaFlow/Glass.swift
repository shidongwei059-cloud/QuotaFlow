import SwiftUI
import FlowCore

struct IslandShape: Shape {
    var attached: Bool
    var radius: CGFloat
    func path(in rect: CGRect) -> Path {
        let w = rect.width, h = rect.height
        let r = min(radius, h / 2, w / 2)
        if !attached { return Path(roundedRect: rect, cornerRadius: r, style: .continuous) }
        let b = min(9, h / 4)
        var p = Path()
        p.move(to: .zero)
        p.addLine(to: CGPoint(x: w, y: 0))
        p.addQuadCurve(to: CGPoint(x: w - b, y: b), control: CGPoint(x: w - b, y: 0))
        p.addLine(to: CGPoint(x: w - b, y: h - r))
        p.addQuadCurve(to: CGPoint(x: w - b - r, y: h), control: CGPoint(x: w - b, y: h))
        p.addLine(to: CGPoint(x: b + r, y: h))
        p.addQuadCurve(to: CGPoint(x: b, y: h - r), control: CGPoint(x: b, y: h))
        p.addLine(to: CGPoint(x: b, y: b))
        p.addQuadCurve(to: .zero, control: CGPoint(x: b, y: 0))
        p.closeSubpath()
        return p
    }
}

struct Surface: View {
    @EnvironmentObject var flow: Flow
    var badge = false
    var progress: Double = 0
    var stage: Stage = .idle
    var body: some View {
        let attached = !badge && flow.notch > 0
        let shape = IslandShape(attached: attached, radius: 17 + (flow.prefs.radius - 17) * progress)
        GlassBackdrop(shape:shape)
            .overlay {
                if attached && flow.appearance == .dark {
                    shape.fill(.black.opacity(1-progress)).allowsHitTesting(false)
                }
            }
            .overlay {
                if !badge && (stage.live || stage == .failed || stage == .done) {
                    ActivityTint(stage: stage) { tint in
                        ZStack {
                            shape.fill(LinearGradient(
                                colors: [tint.opacity(0.27), tint.opacity(0.08), tint.opacity(0.24)],
                                startPoint: .leading, endPoint: .trailing))
                            shape.stroke(tint.opacity(0.85), lineWidth: 2)
                        }
                    }
                    .overlay { if progress < 1 { ExecutionPulse(shape: shape) } }
                    .opacity(1 - 0.68 * progress)
                    .allowsHitTesting(false)
                }
            }
    }
}

extension View {
    func tile(_ radius: Double = 17, strength: Double = 0.32) -> some View {
        let shape = RoundedRectangle(cornerRadius: radius, style: .continuous)
        return background(Color.plate.opacity(strength * 0.85), in: shape)
            .overlay(shape.stroke(Color.ink.opacity(0.21), lineWidth: 0.8).allowsHitTesting(false))
    }

    func glassButton(_ active: Bool = false) -> some View {
        frame(width: 27, height: 27)
            .background(active ? Color.sea.opacity(0.22) : .ink.opacity(0.105), in: Circle())
            .overlay(Circle().stroke(active ? Color.sea.opacity(0.65) : .ink.opacity(0.27), lineWidth: 0.8))
            .foregroundStyle(active ? Color.sea : .ink)
            .contentShape(Circle())
    }
}

struct ProgressRing: View {
    let window: Limit
    let index: Int
    let date: Date
    var size: Double = 15
    var body: some View {
        let valid = window.valid(date)
        let color: Color = window.remaining <= 10 ? .amber : (index == 0 ? .sea : .lavender)
        let stroke = StrokeStyle(lineWidth: size > 30 ? 5.5 : 2.3, lineCap: .round)
        ZStack {
            Circle().stroke(Color.ink.opacity(0.2), style: stroke)
            if valid {
                Circle().trim(from: 0, to: Double(window.remaining) / 100)
                    .stroke(color.gradient, style: stroke).rotationEffect(.degrees(-90))
            }
        }
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }
}

extension ActivityBlend {
    func tint(at time: TimeInterval) -> Color {
        Color.lavender.mix(with: .sea, by: value(at: time))
    }
}

/// Only the tinted layers redraw during a transition, never the whole dashboard.
struct ActivityTint<Content: View>: View {
    @EnvironmentObject private var flow: Flow
    let stage: Stage
    @ViewBuilder let content: (Color) -> Content

    var body: some View {
        let blend = flow.feedback.blend
        let animate = flow.motion && blend.end != nil && (stage == .working || stage == .thinking)
        TimelineView(.animation(paused: !animate)) { _ in
            content(animate ? blend.tint(at: CACurrentMediaTime()) : stage.color)
        }
    }
}

struct Signal: View {
    @EnvironmentObject private var flow: Flow
    let stage: Stage
    let motion: Bool
    var body: some View {
        if stage.live && stage != .waiting {
            let blend = flow.feedback.blend
            let interval = blend.end == nil ? 1 / 24.0 : 1 / 60.0
            TimelineView(.animation(minimumInterval: interval, paused: !motion)) { line in
                let t = motion ? line.date.timeIntervalSinceReferenceDate : 0
                let now = CACurrentMediaTime()
                let weight = motion ? blend.value(at: now) : (stage == .working ? 1.0 : 0.0)
                let color = motion ? blend.tint(at: now) : stage.color
                HStack(spacing: 1.6) {
                    ForEach(0..<7, id: \.self) { i in
                        let x = Double(i)
                        let quiet = 0.45 + 0.35 * sin(t * 2.6 + abs(3 - x) * 0.65)
                        let active = 0.55 + 0.45 * sin(t * 8 - x * 1.3)
                        let amp = quiet + weight * (active - quiet)
                        Capsule().fill(color).frame(width: 1.65, height: 3 + (11 - abs(3 - x) * 2) * amp)
                    }
                }.frame(width: 22, height: 15)
            }
            .accessibilityHidden(true)
        } else {
            Image(systemName: stage.symbol).foregroundStyle(stage.color)
        }
    }
}

/// One traveling glint per burst, including calls completed in a single read.
struct ExecutionPulse<S: Shape>: View {
    let shape: S
    @EnvironmentObject private var flow: Flow
    var body: some View {
        if let start = flow.feedback.pulseStart, flow.motion {
            TimelineView(.animation(minimumInterval: 1 / 60.0)) { _ in
                let t = min(1, max(0, (CACurrentMediaTime() - start) / ExecutionFeedback.pulseDuration))
                let x = 1.28 * t - 0.14
                let sheen = LinearGradient(colors: [.clear, .sea, .white, .sea, .clear],
                                           startPoint: UnitPoint(x: x - 0.25, y: 0.5),
                                           endPoint: UnitPoint(x: x + 0.25, y: 0.5))
                ZStack {
                    shape.stroke(sheen, lineWidth: 3.2)
                    shape.stroke(sheen, lineWidth: 6).blur(radius: 4).opacity(0.44)
                }
                .opacity(sin(t * .pi) * 0.9)
                .clipShape(shape)
            }
            .allowsHitTesting(false)
            .accessibilityHidden(true)
        }
    }
}
