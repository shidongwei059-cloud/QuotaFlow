import SwiftUI
import FlowCore

struct StatusOrb: View {
    @EnvironmentObject private var flow: Flow
    let stage: Stage
    let diameter: CGFloat
    var visible = true
    var selected = true
    @State private var pulse: Date?

    var body: some View {
        let motion = flow.motion && visible
        let moving = motion && (stage == .working || stage == .thinking || pulse != nil)
        let speed = flow.prefs.speed
        let blending = selected && flow.feedback.blend.end != nil
        let interval: Double = blending ? 1.0 / 60 : (diameter > 40 ? 1.0 / 30 : 1.0 / 24)
        TimelineView(.animation(minimumInterval: interval, paused: !moving)) { frame in
            canvas(date: frame.date, moving: moving, speed: speed)
        }
        .padding(-diameter * 16 / 72)
        .frame(width: diameter, height: diameter)
        .onChange(of: stage) { old, new in
            pulse = motion && old.live && (new == .waiting || new == .done) ? Date() : nil
        }
        .task(id: pulse) {
            guard pulse != nil else { return }
            do { try await Task.sleep(for: .seconds(1.4 / speed)) } catch { return }
            pulse = nil
        }
        .allowsHitTesting(false).accessibilityHidden(true)
    }

    private func canvas(date: Date, moving: Bool, speed: Double) -> some View {
        let time: Double = moving ? date.timeIntervalSinceReferenceDate * speed : 0
        let age: Double = pulse.map { max(0.0, date.timeIntervalSince($0)) * speed } ?? 2.0
        let weight = selected && moving ? flow.feedback.blend.value(at: CACurrentMediaTime())
                                       : (stage == .working ? 1.0 : 0.0)
        let painter = OrbPainter(stage: stage, weight: weight, effect: flow.prefs.effect, time: time,
                                 age: moving ? age : 2.0, small: diameter < 42)
        return Canvas { context, size in
            context.translateBy(x: size.width / 2, y: size.height / 2)
            context.scaleBy(x: size.width / 104, y: size.height / 104)
            painter.draw(in: &context)
        }
    }
}

/// All paths use the same 72-point sphere, with room for light beyond the rim.
private struct OrbPainter {
    let stage: Stage
    let weight: Double
    let effect: Effect
    let time: Double
    let age: Double
    let small: Bool
    var tint: Color {
        stage == .thinking || stage == .working ? Color.lavender.mix(with: .sea, by: weight) : stage.color
    }
    var companion: Color {
        switch stage {
        case .thinking, .working: Color(red: 0.48 - 0.44 * weight, green: 0.29 + 0.26 * weight, blue: 1)
        case .waiting, .failed: .red
        case .done: .green
        case .idle, .quiet, .stopped: .gray
        }
    }

    func disk(_ r: Double, x: Double = 0, y: Double = 0) -> Path {
        Path(ellipseIn: CGRect(x: x-r, y: y-r, width: 2*r, height: 2*r))
    }

    func glow(_ c: inout GraphicsContext, _ color: Color, _ x: Double, _ y: Double, _ radius: Double, _ opacity: Double) {
        c.fill(disk(radius, x: x, y: y), with: .radialGradient(Gradient(colors: [color.opacity(opacity), .clear]),
                                                               center: CGPoint(x: x, y: y), startRadius: 0, endRadius: radius))
    }

    func draw(in c: inout GraphicsContext) {
        glow(&c, tint, 0, 0, 52, 0.42)
        if age < 1.36 && (stage == .waiting || stage == .done) { ripples(&c) }
        c.clip(to: disk(36))
        c.fill(disk(36), with: .radialGradient(Gradient(stops: [
            .init(color: Color(red: 0.02, green: 0.06, blue: 0.12), location: 0),
            .init(color: Color(red: 0.035, green: 0.09, blue: 0.16), location: 0.58),
            .init(color: companion.opacity(0.62), location: 0.85),
            .init(color: tint, location: 1)
        ]), center: CGPoint(x: 2, y: -5), startRadius: 0, endRadius: 45))
        c.blendMode = .screen
        glow(&c, tint, -15 + 6*cos(time), -13 + 7*sin(time), 36, 0.46)
        glow(&c, companion, 18*cos(time), 14, 30, 0.59)
        switch stage {
        case .thinking, .working:
            if weight < 1 {
                var orbit = c
                orbit.opacity *= 1 - weight
                orbit.scaleBy(x: 1 + 0.21 * weight, y: 1 - 0.56 * weight)
                orbits(&orbit)
            }
            if weight > 0 {
                var wave = c
                wave.opacity *= weight
                wave.scaleBy(x: 0.72 + 0.28 * weight, y: 0.42 + 0.58 * weight)
                ribbons(&wave)
            }
        case .waiting, .done: symbol(&c)
        default:
            let image = c.resolve(Image(systemName: stage.symbol))
            c.draw(image, in: CGRect(x: -15, y: -15, width: 30, height: 30))
        }
        c.blendMode = .normal
        var shine = c
        shine.rotate(by: .radians(-0.52))
        shine.fill(Path(ellipseIn: CGRect(x: -28, y: -33, width: 56, height: 26)),
                   with: .linearGradient(Gradient(colors: [.white.opacity(0.54), .clear]),
                                         startPoint: CGPoint(x: -15, y: -35), endPoint: CGPoint(x: 0, y: -9)))
        let rim = Gradient(colors: [.white, tint.opacity(0.48), .white.opacity(0.1), tint])
        c.stroke(disk(35.1), with: .linearGradient(rim, startPoint: CGPoint(x: -26, y: -29),
                                                    endPoint: CGPoint(x: 24, y: 31)), lineWidth: small ? 2 : 1.3)
        var arc = Path()
        arc.addArc(center: .zero, radius: 32.6, startAngle: .radians(3.63), endAngle: .radians(4.56), clockwise: false)
        c.stroke(arc, with: .color(.white.opacity(0.72)), lineWidth: small ? 1.7 : 0.94)
    }

    func ribbons(_ c: inout GraphicsContext) {
        glow(&c, tint, 18*sin(time*1.6), 11*cos(time*1.3), effect == .mist ? 31 : 19, 0.57)
        var silk = c
        silk.rotate(by: .radians(-0.42 + 0.15*sin(time*0.6)))
        let lines = effect == .flow ? (small ? 6 : 16) : 3
        let steps = small ? 18 : 44
        for sheet in 0...1 {
            let phase = Double(sheet) * .pi * 0.84
            let color = sheet == 0 ? tint : companion
            var ribbon = Path()
            for i in 0..<lines {
                let offset = Double(i) / Double(lines - 1) - 0.5
                let wave = cos(offset*2.6 - time*0.72 + phase) * 7.9
                var path = Path()
                var edgePoints: [CGPoint] = []
                for j in 0...steps {
                    let u = Double(j) / Double(steps)
                    let a = sin(u*5.55 - time*1.53 + offset*1.75 + phase) * 10.9
                    let b = sin(u*8.2 + time*1.4 + phase) * 3.7
                    let y = offset*15 + a + b + sin(u * .pi) * wave
                    let p = CGPoint(x: (u - 0.5)*85, y: y)
                    if i == lines - 1 && effect == .flow { edgePoints.append(p) }
                    if j == 0 { path.move(to: p) } else { path.addLine(to: p) }
                }
                let edge = i == 0 || i == lines - 1
                if edge && effect == .flow {
                    if i == 0 { ribbon = path }
                    else {
                        ribbon.addLines(edgePoints.reversed())
                        ribbon.closeSubpath()
                        silk.fill(ribbon, with: .linearGradient(Gradient(colors: [.clear, color.opacity(0.28), .clear]),
                                                               startPoint: CGPoint(x: -40, y: 0), endPoint: CGPoint(x: 40, y: 0)))
                    }
                }
                let alpha = effect == .flow ? (edge ? 0.85 : 0.26) : 0.17
                let width = effect == .mist ? 8.4 : (edge ? 1.1 : 0.55)
                silk.stroke(path, with: .color((i == 0 && sheet == 0 ? Color.white : color).opacity(alpha)),
                            lineWidth: width * (small ? 1.5 : 1))
            }
        }
        let count = (effect == .specks ? 150 : 36) / (small ? 3 : 1)
        for i in 0..<count {
            let n = Double(i)
            let q = n*2.39996 + time*(0.5 + Double(i%4)*0.16)
            let radius = 11 + 22.5*Double(i*37 % count)/Double(count)
            let z = 0.52 + 0.48*cos(n*18.27 + time*2)
            let dot = disk(0.25 + z*0.74, x: radius*cos(q), y: 0.63*radius*sin(q) + 7*sin(n*0.22 + time))
            c.fill(dot, with: .color((i%3 == 0 ? Color.white : tint).opacity(z)))
        }
    }

    func orbits(_ c: inout GraphicsContext) {
        for band in 0...2 {
            let i = Double(band)
            let shift = time*0.52 + i * .pi / 3
            for j in 0..<(small ? 1 : 4) {
                var orbit = c
                let offset = Double(j)
                orbit.rotate(by: .radians(shift + cos(time*0.49)*0.42 + offset*0.022 - 0.4))
                let r = 24 + 2.7*sin(time*1.35 + i) + offset*0.65
                let h = r*(sin(shift + offset*0.11)*0.43 + 0.48)
                let ellipse = Path(ellipseIn: CGRect(x: -r, y: -h, width: 2*r, height: 2*h))
                orbit.stroke(ellipse, with: .color(j == 0 ? .white.opacity(0.82) : tint.opacity(0.34)),
                             lineWidth: small ? 1.9 : (j == 0 ? 1 : 0.54))
                if j == 0 {
                    let a = i*2.09 + time*(1.46 + i*0.33)
                    let x = r*cos(a), y = h*sin(a)
                    glow(&orbit, tint, x, y, 9, 0.8)
                    orbit.fill(disk(small ? 2.4 : 1.6, x: x, y: y), with: .color(.white))
                }
            }
        }
        glow(&c, tint, 0, 0, 14 + sin(time*2)*3, 0.82)
        c.fill(disk(2.65 + 0.56*sin(time*2)), with: .color(.white))
    }

    func symbol(_ c: inout GraphicsContext) {
        glow(&c, tint, 0, 0, 26, 0.52)
        var path = Path()
        if stage == .waiting {
            c.blendMode = .normal
            c.fill(disk(18), with: .color(.black.opacity(0.45)))
            c.stroke(disk(18), with: .color(.yellow.opacity(0.74)), lineWidth: 1)
            for x in [-4.6, 4.6] {
                path.move(to: CGPoint(x: x, y: -6))
                path.addLine(to: CGPoint(x: x, y: 6))
            }
        } else {
            path.addLines([CGPoint(x: -14, y: -1), CGPoint(x: -4, y: 9), CGPoint(x: 15, y: -11)])
            path = path.trimmedPath(from: 0, to: min(1, age/0.39))
        }
        c.stroke(path, with: .color(.white), style: StrokeStyle(lineWidth: small ? 5.8 : 4.6, lineCap: .round, lineJoin: .round))
    }

    func ripples(_ c: inout GraphicsContext) {
        for delay in [0.0, 0.31] {
            let t = (age - delay)/1.04
            if t > 0 && t < 1 {
                c.stroke(disk(48 - 12*(1-t)*(1-t)), with: .color(tint.opacity(1-t)), lineWidth: 1.6-t)
            }
        }
        guard stage == .done else { return }
        for i in 0..<22 {
            let a = Double(i)*2.4
            let u = min(1, max(0, (age - Double(i%4)*0.049)/0.92))
            let r = 47 - 19*pow(1-u, 3)
            c.fill(disk(0.55 + Double(i%3)*0.32, x: cos(a)*r, y: sin(a)*r), with: .color(tint.opacity(sin(u * .pi))))
        }
    }
}
