import AppKit
import SwiftUI
import Combine
import FlowCore

@MainActor
final class IslandPresentation: ObservableObject {
    @Published var progress = 0.0
}

extension NSScreen {
    var screenID: String {
        (deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber)?.stringValue ?? localizedName
    }
}

private final class Overlay: NSPanel {
    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
    override func constrainFrameRect(_ frameRect: NSRect, to screen: NSScreen?) -> NSRect { frameRect }

    init<V: View>(_ title: String, view: V) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 400, height: 37),
                   styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        self.title = title
        isReleasedWhenClosed = false
        isFloatingPanel = true
        isMovable = false
        isOpaque = false
        hidesOnDeactivate = false
        backgroundColor = .clear
        hasShadow = true
        acceptsMouseMovedEvents = true
        level = NSWindow.Level(rawValue: NSWindow.Level.statusBar.rawValue + 1)
        collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .stationary, .ignoresCycle]
        animationBehavior = .none
        let hosting = NSHostingView(rootView: view)
        hosting.sizingOptions = []
        hosting.autoresizingMask = [.width, .height]
        contentView = hosting
    }
}

@MainActor
final class Panels {
    let flow: Flow
    private let presentation = IslandPresentation()
    private let island: Overlay
    private let badge: Overlay
    private var subscription: AnyCancellable?
    private var observer: NSObjectProtocol?
    private var mouseTimer: Timer?
    private var animation: Timer?
    private var target = NSRect.zero
    private var previousScreen = ""
    private var previousPill = false
    private var hoverStart: Date?
    private var refreshQueued = false
    private var lastStage: Stage = .idle
    private var keys: Any?
    private var wheel: Any?
    private var wheelTime = -1.0

    init(flow: Flow) {
        self.flow = flow
        island = Overlay("QuotaFlow Island", view: IslandView().environmentObject(flow).environmentObject(presentation))
        badge = Overlay("QuotaFlow Quota", view: BadgeView().environmentObject(flow))
        observer = NotificationCenter.default.addObserver(forName: NSApplication.didChangeScreenParametersNotification,
            object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.layout(reset: true) }
        }
        subscription = flow.objectWillChange.sink { [weak self] _ in
            guard let self, !self.refreshQueued else { return }
            self.refreshQueued = true
            DispatchQueue.main.async {
                self.refreshQueued = false
                self.layout()
                let stage = self.flow.displayStage
                if self.lastStage == .thinking, stage == .working,
                   !self.flow.expanded, self.presentation.progress == 0, self.island.isVisible {
                    // Submit the label and the first tinted frame together. Leave ordinary
                    // output, animation ticks and the expanded dashboard on AppKit's schedule.
                    self.island.contentView?.needsLayout = true
                    self.island.contentView?.layoutSubtreeIfNeeded()
                    self.island.displayIfNeeded()
                    CATransaction.flush()
                }
                self.lastStage = stage
            }
        }
        layout(reset: true)
        let timer = Timer(timeInterval: 0.08, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.mouse() }
        }
        RunLoop.main.add(timer, forMode: .common)
        mouseTimer = timer
        wheel = NSEvent.addLocalMonitorForEvents(matching:.scrollWheel) { [weak self] event in
            guard let self, event.window === self.badge else { return event }
            let dx = event.scrollingDeltaX, dy = event.scrollingDeltaY
            let delta = abs(dx) > abs(dy) ? dx : dy
            guard event.momentumPhase.isEmpty, abs(delta) >= 0.5, event.timestamp-self.wheelTime > 0.45 else { return nil }
            self.wheelTime = event.timestamp
            let options = CapsuleMode.allCases
            let i = options.firstIndex(of:flow.dashboard.mode) ?? 0
            flow.dashboard.mode = options[(i + (delta < 0 ? 1 : -1) + options.count) % options.count]
            return nil
        }
        keys = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            guard let self, event.keyCode == 53, event.window == self.island || event.window == self.badge else { return event }
            self.flow.collapse()
            return nil
        }
    }

    private func layout(reset: Bool = false) {
        let screens = NSScreen.screens
        guard let screen = screens.first(where: { $0.screenID == flow.prefs.display }) ?? screens.first else { return }
        let updateScreen = reset || screen.screenID != previousScreen || flow.prefs.pill != previousPill
        if updateScreen {
            previousScreen = screen.screenID
            previousPill = flow.prefs.pill
            let top = screen.safeAreaInsets.top
            var gap = 0.0
            if !flow.prefs.pill && top > 0, let left = screen.auxiliaryTopLeftArea, let right = screen.auxiliaryTopRightArea {
                gap = Double(max(0, right.minX - left.maxX))
            }
            flow.notch = gap
            flow.frameInterval = 1 / Double(max(60, screen.maximumFramesPerSecond))
            flow.topHeight = gap == 0 ? 37 : max(37, Double(top) + 5)
            flow.available = CGSize(width: screen.frame.width - 16, height: screen.visibleFrame.height - 75)
        }
        let top = flow.notch > 0 ? screen.frame.maxY : screen.visibleFrame.maxY - 7
        let frame = NSRect(x: (screen.frame.midX - flow.width * 0.5).rounded(), y: top - flow.height,
                           width: flow.width, height: flow.height)
        let changed = target != frame
        let first = target.isEmpty
        target = frame
        let settled = flow.expanded ? 1.0 : 0.0
        if first || updateScreen || flow.dragging || !flow.motion {
            animation?.invalidate()
            animation = nil
            apply(frame, progress: settled)
        } else if changed {
            animate(to: frame, progress: settled)
        } else {
            updateBadge(under: island.frame)
        }
        if !island.isVisible { island.orderFrontRegardless() }
    }

    private func apply(_ frame: NSRect, progress: Double) {
        if presentation.progress != progress { presentation.progress = progress }
        if island.frame != frame { island.setFrame(frame, display: true) }
        updateBadge(under: frame)
    }

    private func updateBadge(under frame: NSRect) {
        let reveal = max(0, 1 - presentation.progress * 5)
        guard flow.prefs.showBadge && reveal > 0 else {
            if badge.isVisible { badge.orderOut(nil) }
            return
        }
        let rect = NSRect(x: (frame.midX - flow.badgeWidth / 2).rounded(),
                          y: frame.maxY - flow.topHeight - 43 + (1 - reveal) * 13,
                          width: flow.badgeWidth, height: 34)
        if badge.frame != rect { badge.setFrame(rect, display: true) }
        if badge.alphaValue != reveal { badge.alphaValue = reveal }
        badge.ignoresMouseEvents = reveal < 1
        if !badge.isVisible { badge.orderFrontRegardless() }
    }

    private func animate(to end: NSRect, progress destination: Double) {
        animation?.invalidate()
        let origin = island.frame
        let initial = presentation.progress
        let start = CACurrentMediaTime()
        let interval = (destination == initial ? 0.3 : 0.48) / flow.prefs.speed
        let ticker = Timer(timeInterval: 1.0 / 60, repeats: true) { [weak self] timer in
            MainActor.assumeIsolated {
                guard let self else { timer.invalidate(); return }
                let fraction = (CACurrentMediaTime() - start) / interval
                if fraction >= 1 {
                    timer.invalidate()
                    self.animation = nil
                    self.apply(end, progress: destination)
                    return
                }
                let t = IslandMotion.interpolate(from: 0, to: 1, fraction: fraction)
                let width = (origin.width + (end.width - origin.width) * t).rounded()
                let height = (origin.height + (end.height - origin.height) * t).rounded()
                let frame = NSRect(x: (end.midX - width / 2).rounded(), y: end.maxY - height, width: width, height: height)
                self.apply(frame, progress: initial + (destination - initial) * t)
            }
        }
        RunLoop.main.add(ticker, forMode: .common)
        animation = ticker
    }

    private func mouse() {
        if flow.dragging || flow.overSettings { hoverStart = nil; return }
        let point = NSEvent.mouseLocation
        let time = Date()
        let onIsland = island.frame.contains(point)
        if !onIsland { flow.waitForExit = false }
        let inside = onIsland || (badge.isVisible && badge.frame.insetBy(dx: 0, dy: -6).contains(point))
        if flow.expanded {
            hoverStart = nil
            if inside { flow.lastActivity = time }
            if !flow.pinned && time.timeIntervalSince(flow.lastActivity) > 0.55 {
                flow.collapse()
            }
        } else if flow.prefs.hover && !flow.waitForExit && onIsland && time > flow.suppressHoverUntil
                    && NSEvent.pressedMouseButtons == 0
                    && abs(point.x - island.frame.midX) < island.frame.width / 2 - 23 {
            if let hoverStart {
                if time.timeIntervalSince(hoverStart) > 0.24 { flow.open(pin: false) }
            } else { hoverStart = time }
        } else { hoverStart = nil }
    }
}
