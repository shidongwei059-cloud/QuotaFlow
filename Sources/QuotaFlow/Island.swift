import SwiftUI
import FlowCore

struct SelectedOrbBounds: PreferenceKey {
    static let defaultValue: Anchor<CGRect>? = nil
    static func reduce(value: inout Anchor<CGRect>?, nextValue: () -> Anchor<CGRect>?) {
        value = nextValue() ?? value
    }
}

extension EnvironmentValues {
    @Entry var movingOrb = false
}

struct IslandView: View {
    @EnvironmentObject var flow: Flow
    @EnvironmentObject var presentation: IslandPresentation
    private var compactInset: CGFloat { flow.notch == 0 ? 16 : 25 }

    var body: some View {
        let stage = flow.displayStage
        let p = presentation.progress
        let moving = p > 0 && p < 1 && flow.page == .task && flow.focus != nil
        GeometryReader { proxy in
            ZStack(alignment: .top) {
                if flow.expanded || p > 0 {
                    ExpandedView()
                        .padding(.horizontal, flow.notch == 0 ? 14 : 23)
                        .frame(width: flow.expandedWidth, height: flow.expandedHeight, alignment: .top)
                        .opacity(max(0, (p - 0.31) / 0.69))
                        .allowsHitTesting(flow.expanded && p > 0.92)
                        .accessibilityHidden(!flow.expanded)
                }
                if !flow.expanded || p < 1 {
                    CompactView(stage: stage)
                        .padding(.horizontal, compactInset)
                        .frame(width: p == 0 ? proxy.size.width : flow.compactWidth, height: flow.topHeight)
                        .contentShape(Rectangle())
                        .onTapGesture { flow.open() }
                        .accessibilityElement(children: .combine)
                        .accessibilityAddTraits(.isButton)
                        .accessibilityAction { flow.open() }
                        .help("点击展开并固定 · 拖动左右边缘调宽")
                        .opacity(max(0, 1 - p * 3.35))
                        .allowsHitTesting(!flow.expanded)
                        .accessibilityHidden(flow.expanded)
                }
            }
            .frame(width: proxy.size.width, height: proxy.size.height, alignment: .top)
            .environment(\.movingOrb, moving)
            .overlayPreferenceValue(SelectedOrbBounds.self) { anchor in
                if moving, let anchor {
                    GeometryReader { space in
                        let slot = space[anchor]
                        let dest = slot.offsetBy(dx: (flow.expandedWidth - space.size.width) / 2, dy: 0)
                        let start = CGRect(x: compactInset, y: flow.topHeight / 2 - 12, width: 24, height: 24)
                        let targetVisible = dest.midY > flow.headerHeight + 42 && dest.midY < flow.expandedHeight - 64
                        let orb = IslandMotion.orb(from: start, to: targetVisible ? dest : start, progress: p)
                        StatusOrb(stage: stage, diameter: orb.width)
                            .position(x: orb.midX, y: orb.midY)
                            .opacity(targetVisible ? 1 : 1 - p)
                    }
                    .allowsHitTesting(false)
                }
            }
        }
        .background { Surface(progress: p, stage: stage) }
        .clipShape(IslandShape(attached: flow.notch > 0, radius: 17 + (flow.prefs.radius - 17) * p))
        .overlay {
            HStack(spacing: 0) {
                Grip(side: -1, progress: p)
                Spacer(minLength: 0).allowsHitTesting(false)
                Grip(side: 1, progress: p)
            }.padding(.horizontal, flow.notch == 0 ? 0 : 9)
        }
        .buttonStyle(.plain)
        .font(.system(size: 13))
        .foregroundStyle(Color.ink)
        .preferredColorScheme(flow.appearance.scheme)
        .onExitCommand { flow.collapse() }
    }
}

private struct Grip: View {
    let side: Double
    let progress: Double
    @EnvironmentObject var flow: Flow
    @State private var hover = false

    var body: some View {
        Capsule()
            .fill(Color.ink.opacity(hover || flow.dragging ? 0.92 : 0.42))
            .frame(width: 3.5, height: 14 + 22 * progress)
            .frame(width: 13, height: flow.topHeight + (72 - flow.topHeight) * progress)
            .contentShape(Rectangle())
            .onHover { isOver in
                hover = isOver
                if isOver { NSCursor.resizeLeftRight.push() } else { NSCursor.pop() }
            }
            .onDisappear { if hover { NSCursor.pop() } }
            .gesture(DragGesture(minimumDistance: 2, coordinateSpace: .global)
                .onChanged { _ in
                    if !flow.dragging { flow.dragging = true }
                    let half = side * (NSEvent.mouseLocation.x - screenCenter)
                    flow.resize(2 * half + (flow.notch == 0 ? 13 : 31))
                }
                .onEnded { _ in
                    flow.dragging = false
                    flow.lastActivity = Date()
                    flow.suppressHoverUntil = Date().addingTimeInterval(0.65)
                })
            .onTapGesture(count: 2) { flow.resetWidth() }
            .help("拖动调宽 · 双击恢复默认")
            .accessibilityLabel("调整灵动岛宽度")
    }

    var screenCenter: CGFloat {
        NSScreen.screens.first(where: { $0.frame.contains(NSEvent.mouseLocation) })?.frame.midX ?? 0
    }
}

private struct CompactView: View {
    let stage: Stage
    @Environment(\.movingOrb) private var movingOrb
    @EnvironmentObject var flow: Flow
    var body: some View {
        let s = flow.focus
        let minimal = flow.prefs.mode == .small && flow.notice == nil
        HStack(spacing: 0) {
            HStack(spacing: 7) {
                StatusOrb(stage: stage, diameter: 24, visible: !movingOrb)
                    .id(s?.id)
                    .opacity(movingOrb ? 0 : 1)
                if !minimal {
                    let showStage = flow.prefs.mode == .live && (stage == .thinking || stage == .working)
                        && !flow.compactActionOnly
                    ViewThatFits(in: .horizontal) {
                        HStack(spacing: 6) {
                            Text(flow.heading).fontWeight(.semibold)
                            if flow.prefs.showElapsed, let s, s.hasTurnTiming, stage != .idle {
                                Text(duration(s.duration(flow.now))).font(.system(size: 11, design: .monospaced)).opacity(0.76)
                            }
                        }.fixedSize()
                        Text(flow.heading).fontWeight(.semibold).truncationMode(.tail)
                    }
                    if showStage {
                        Text(stage.rawValue).font(.system(size: 11, weight: .semibold))
                            .foregroundStyle(stage.color).fixedSize().layoutPriority(1)
                            .help(flow.feedback.heldTitle ?? stage.rawValue)
                    }
                    if flow.compactWidth - flow.notch > 300 {
                        ParallelIndicator()
                    }
                }
            }.frame(maxWidth: .infinity, alignment: .leading)
            Color.clear.frame(width: max(10, flow.notch + 8))
            HStack(spacing: 6) {
                if minimal || flow.compactWidth - flow.notch >= 192 {
                    Signal(stage: stage, motion: flow.motion)
                }
                if !minimal {
                    let text = flow.compactText
                    if flow.compactActionOnly {
                        // Keep the action in one slot throughout the first tool calls of a turn.
                        ViewThatFits(in: .horizontal) {
                            Text(text).fixedSize()
                            Text(stage.rawValue).lineLimit(1)
                        }
                        .foregroundStyle(stage.color).layoutPriority(1)
                    } else {
                        ActivityTint(stage: stage) { tint in
                            ProgressLine(text: text, color: tint)
                        }
                    }
                }
            }
            .frame(maxWidth: .infinity, alignment: .trailing)
        }.lineLimit(1).font(.system(size: 12))
    }
}

struct BadgeView: View {
    @EnvironmentObject var flow: Flow
    var body: some View {
        let tool = flow.badgeSource
        Button { flow.open(flow.dashboard.mode == .quota || flow.dashboard.mode == .risk ? .quota : .stats) } label: {
            CustomCapsule(tool: tool)
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .background { Surface(badge: true) }
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .help(tool.rawValue + " · 点击查看详情，滚轮切换指标")
        .preferredColorScheme(flow.appearance.scheme)
    }
}

private struct ExpandedView: View {
    @EnvironmentObject var flow: Flow
    @Namespace private var tabs
    var body: some View {
        let page = flow.page
        let source = flow.source
        let project = flow.board.project
        return VStack(spacing: 0) {
            HStack {
                ProjectButton()
                Spacer(minLength: 0)
                HStack(spacing: 6) {
                    Button { flow.settings() } label: { Image(systemName: "slider.horizontal.3").glassButton() }.help("设置")
                    Button { flow.pinned.toggle(); flow.lastActivity = Date() } label: {
                        Image(systemName: flow.pinned ? "pin.fill" : "pin").glassButton(flow.pinned)
                    }.help(flow.pinned ? "取消固定" : "固定展开")
                    Button { flow.collapse() } label: { Image(systemName: "chevron.up").glassButton() }.help("收起")
                }.font(.system(size: 11, weight: .medium))
            }.frame(height: flow.headerHeight)

            SourceBar().padding(.bottom, 8)
            ScrollViewReader { reader in
                ScrollView(.vertical, showsIndicators: flow.bodyHeight > flow.contentLimit) {
                    VStack(spacing: 10) {
                        if let notice = flow.notice {
                            Text(notice).font(.caption.bold()).foregroundStyle(Color.sea)
                        }
                        if let issue = flow.activeIssue {
                            Label(issue, systemImage: "exclamationmark.circle").foregroundStyle(Color.amber).font(.caption)
                        }
                        switch flow.page {
                        case .task: TaskPane()
                        case .quota: QuotaPane()
                        case .stats: StatisticsPane()
                        }
                    }
                    .frame(maxWidth: .infinity)
                    .padding(1)
                    .fixedSize(horizontal: false, vertical: true)
                    .animation(flow.motion ? .spring(duration: 0.42 / flow.prefs.speed, bounce: 0.09) : nil, value: flow.board.selected)
                    .animation(flow.motion ? .snappy(duration: 0.26) : nil, value: flow.board.expanded)
                    .onGeometryChange(for: CGFloat.self, of: { $0.size.height }) {
                        guard flow.page == page, flow.source == source, flow.board.project == project else { return }
                        if abs(flow.bodyHeight - $0) > 0.1 { flow.bodyHeight = $0 }
                    }
                }
                .id(flow.page.rawValue + (flow.source?.rawValue ?? "") + (flow.board.project ?? ""))
                .scrollBounceBehavior(.basedOnSize)
                .frame(height: min(flow.contentLimit, ceil(flow.bodyHeight)))
                .onChange(of: flow.board.selected) { _, target in
                    guard let target, flow.page == .task, flow.board.expanded == nil else { return }
                    DispatchQueue.main.async {
                        withAnimation(flow.motion ? .easeOut(duration: 0.18) : nil) { reader.scrollTo(target) }
                    }
                }
                .onChange(of: flow.board.expanded) { _, target in
                    guard let target else { return }
                    DispatchQueue.main.async {
                        withAnimation(flow.motion ? .easeInOut(duration: 0.27) : nil) {
                            reader.scrollTo(target, anchor: .top)
                        }
                    }
                }
            }

            HStack(spacing: 0) {
                ForEach(Page.allCases, id: \.self) { page in
                    Button {
                        flow.page = page
                        if page == .task { flow.detail = .progress }
                    } label: {
                        Label(page.rawValue, systemImage: page.icon)
                            .font(.system(size: 13, weight: .medium))
                            .frame(maxWidth: .infinity).frame(height: 32)
                            .background {
                                if page == flow.page {
                                    Capsule().fill(Color.ink.opacity(0.20))
                                        .overlay(Capsule().stroke(Color.ink.opacity(0.32), lineWidth: 0.7))
                                        .matchedGeometryEffect(id: "selection", in: tabs)
                                }
                            }.contentShape(Capsule())
                    }
                }
            }
            .padding(4)
            .background(Color.plate.opacity(0.25), in: Capsule())
            .glassEffect(.clear, in: Capsule())
            .padding(.vertical, 12)
            .animation(flow.motion ? .spring(duration: 0.3) : nil, value: flow.page)
        }
        .frame(maxHeight: .infinity, alignment: .top)
        .overlay(alignment: .topLeading) {
            if flow.projectMenu {
                ZStack(alignment: .topLeading) {
                    Color.black.opacity(0.35)
                        .contentShape(Rectangle())
                        .onTapGesture { flow.projectMenu = false }
                    ProjectMenu()
                        .transition(.scale(scale: 0.94, anchor: .topLeading).combined(with: .opacity))
                }.padding(.top, flow.headerHeight)
            }
        }
    }
}
