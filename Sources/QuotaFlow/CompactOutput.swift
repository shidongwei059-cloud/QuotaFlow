import SwiftUI
import AppKit
import FlowCore

struct ProgressLine: View {
    @EnvironmentObject var flow: Flow
    let text: String
    let color: Color

    var body: some View {
        let line = Text(text).font(.system(size: 12, weight: .medium)).foregroundStyle(color)
        if flow.motion {
            ViewThatFits(in: .horizontal) {
                line.fixedSize()
                CompactOutput(flow: flow, text: text, color: color)
                    .frame(height: 18).accessibilityLabel(text)
            }
        } else {
            line.lineLimit(1).truncationMode(.tail)
        }
    }
}

/// Both layouts use the same local-time clock. Only the two text layers move.
private struct CompactOutput: NSViewRepresentable {
    let flow: Flow
    let text: String
    let color: Color

    func makeNSView(context: Context) -> ScrollingLabel { ScrollingLabel() }
    func updateNSView(_ view: ScrollingLabel, context: Context) {
        view.flow = flow
        let c = color.resolve(in: context.environment)
        let resolved = NSColor(srgbRed:CGFloat(c.red),green:CGFloat(c.green),blue:CGFloat(c.blue),alpha:CGFloat(c.opacity))
        view.set(text, session: flow.focus?.id ?? "", color: resolved, rate: 34 * flow.prefs.speed)
    }
}

final class ScrollingLabel: NSView {
    weak var flow: Flow?
    private var session = ""
    private let strip = CALayer()
    private let first = CATextLayer(), copyRun = CATextLayer()
    private let fade = CAGradientLayer()
    private let font = NSFont.systemFont(ofSize: 12, weight: .medium)
    private var text = ""
    private var ink = NSColor.white
    private var rate: Double = 0
    private var lastWidth: CGFloat = 0

    override init(frame: NSRect) {
        super.init(frame: frame)
        wantsLayer = true
        layer?.masksToBounds = true
        layer?.addSublayer(strip)
        for line in [first, copyRun] {
            strip.addSublayer(line)
            line.truncationMode = .end
            line.isWrapped = false
        }
        fade.startPoint = CGPoint(x: 0, y: 0.5)
        fade.endPoint = CGPoint(x: 1, y: 0.5)
        fade.colors = [NSColor.clear.cgColor, NSColor.white.cgColor, NSColor.white.cgColor, NSColor.clear.cgColor]
        setAccessibilityElement(true)
        setAccessibilityRole(.staticText)
    }
    required init?(coder: NSCoder) { fatalError() }

    override func viewDidChangeBackingProperties() {
        super.viewDidChangeBackingProperties()
        for line in [first, copyRun] { line.contentsScale = window?.backingScaleFactor ?? 2 }
    }
    override func layout() {
        super.layout()
        if bounds.width != lastWidth || bounds.height != strip.bounds.height { drawLine() }
    }

    func set(_ value: String, session: String, color: NSColor, rate: Double) {
        if self.session == session && value == text && self.rate == rate {
            guard ink != color else { return }
            // Recolor the existing runs without touching the scrolling layer's time or transform.
            ink = color
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            let run = attributedText
            for line in [first, copyRun] { line.string = run }
            CATransaction.commit()
            return
        }
        let keep = !text.isEmpty && value.hasPrefix(text)
        if !text.isEmpty && !keep && window != nil {
            let transition = CATransition()
            transition.type = .push
            transition.subtype = .fromRight
            transition.duration = 0.28
            layer?.add(transition, forKey: "sentence")
        }
        self.session = session
        text = value
        ink = color
        self.rate = rate
        setAccessibilityValue(text)
        drawLine()
    }

    private var attributedText: NSAttributedString {
        NSAttributedString(string: text, attributes: [.font: font, .foregroundColor: ink])
    }

    private func drawLine() {
        let width = bounds.width
        guard width > 0 else { return }
        lastWidth = width
        let run = attributedText
        let size = run.size()
        let length = ceil(size.width) + 1
        let moving = length > width && rate > 0
        let period = length + 32

        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        strip.removeAnimation(forKey: "scroll")
        strip.frame = bounds
        let inset = moving ? min(7, width * 0.08) : 0
        for (index, line) in [first, copyRun].enumerated() {
            line.contentsScale = window?.backingScaleFactor ?? 2
            line.string = run
            line.alignmentMode = moving ? .left : .right
            line.frame = CGRect(x: moving ? inset + CGFloat(index) * period : 0,
                                y: floor((bounds.height - ceil(size.height)) / 2),
                                width: moving ? length : width, height: ceil(size.height))
        }
        copyRun.isHidden = !moving
        guard moving else { layer?.mask = nil; return }
        fade.frame = bounds
        fade.locations = [0, NSNumber(value: inset / width), NSNumber(value: 1 - inset / width), 1]
        layer?.mask = fade
        let pause = LyricClock.pause
        let loop = CAKeyframeAnimation(keyPath: "transform.translation.x")
        loop.duration = pause + period / rate
        loop.values = [0, 0, -period]
        loop.keyTimes = [0, NSNumber(value: pause / loop.duration), 1]
        loop.calculationMode = .linear
        loop.repeatCount = .infinity
        if let flow {
            loop.timeOffset = flow.lyricClock.elapsed(session: session, text: text, distance: period,
                                                      rate: rate, at: CACurrentMediaTime())
        }
        strip.add(loop, forKey: "scroll")
    }
}
