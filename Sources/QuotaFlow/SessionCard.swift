import SwiftUI
import FlowCore

struct SessionCard: View {
    @EnvironmentObject private var flow: Flow
    @Environment(\.movingOrb) private var movingOrb
    let session: Session
    let highlight: Namespace.ID
    @State private var over = false
    @State private var visible = true
    private let shape = RoundedRectangle(cornerRadius: 20, style: .continuous)
    private var selected: Bool { session.id == flow.board.selected }
    private var opened: Bool { session.id == flow.board.expanded }
    private var stage: Stage { flow.displayedStage(for: session) }
    private var tint: Color { stage.color }
    private var title: String { flow.title(for: session) }
    private var hidingOrb: Bool { selected && movingOrb }

    var body: some View {
        HStack(spacing: 0) {
            Button {
                if selected { flow.toggleCard(session) }
                else { flow.selectCard(session) }
            } label: {
                HStack(spacing: selected ? 17 : 13) {
                    StatusOrb(stage: stage, diameter: selected ? (flow.expandedWidth > 470 ? 72 : 58) : 34,
                              visible: visible && !hidingOrb, selected: selected)
                        .opacity(hidingOrb ? 0 : 1)
                        .anchorPreference(key: SelectedOrbBounds.self, value: .bounds) { selected ? $0 : nil }
                    VStack(alignment: .leading, spacing: selected ? 7 : 5) {
                        heading
                        HStack(spacing: 6) {
                            Text(title).font(.system(size: selected ? 16 : 14, weight: .semibold))
                                .lineLimit(1).truncationMode(.tail)
                                .frame(maxWidth: .infinity, alignment: .leading)

                        }
                        if selected {
                            if !flow.prefs.privacy {
                                HStack(spacing: 7) {
                                    if stage == .working || stage == .thinking {
                                        Signal(stage: stage, motion: flow.motion && visible)
                                    }
                                    let text = flow.progressText(session)
                                    ActivityTint(stage: stage) { color in
                                        ProgressLine(text: text, color: color)
                                    }
                                }
                                .frame(maxWidth: .infinity, minHeight: 18, alignment: .leading)
                                .transition(.opacity.combined(with: .offset(x: 12)))
                            }
                            if flow.prefs.showTokens { ContextMeter(turn:session.turn) }
                        }
                        metrics
                        if selected && !flow.prefs.privacy {
                            HStack(spacing:6) {
                                Text([session.model, session.effort.capitalized].filter { !$0.isEmpty }.joined(separator:" · ")).truncationMode(.middle)
                                Spacer(minLength:0)
                                if session.usage.api.priced > 0 {
                                    Text("等值 " + session.usage.api.formattedUSD)
                                    if session.usage.api.cacheSavings > 0 && flow.expandedWidth >= 510 {
                                        Text("节省 ≈" + usd(session.usage.api.cacheSavings))
                                    }
                                }
                            }.font(.caption).foregroundStyle(.secondary).lineLimit(1).minimumScaleFactor(0.76)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                }
                .padding(.leading, selected ? 17 : 14)
                .frame(maxHeight: .infinity)
                .contentShape(Rectangle())
            }
            .accessibilityLabel([session.source.rawValue, title, stage.rawValue].joined(separator: "，"))
            .accessibilityAddTraits(selected ? .isSelected : [])
            .help(title + (selected ? (opened ? " · 收起详情" : " · 展开详情") : " · 选中会话"))

            Button { flow.toggleCard(session) } label: {
                Image(systemName: "chevron.down").font(.system(size: 10, weight: .bold))
                    .rotationEffect(.degrees(opened ? 180 : 0))
                    .opacity(over || selected ? 0.88 : 0.55)
                    .frame(width: 31, height: 34)
                    .contentShape(Rectangle())
            }
            .accessibilityLabel(opened ? "收起详情" : "展开详情")
            .help(opened ? "收起详情" : "展开详情")
        }
        .buttonStyle(.plain)
        .frame(height: selected ? (flow.prefs.privacy ? 110 : 158) + (session.turn.occupancy != nil && flow.prefs.showTokens ? 20 : 0) : 87)
        .background { backdrop }
        .contextMenu {
            if flow.prefs.showTokens && !flow.prefs.privacy {
                Button("复制完整用量") {
                    let u = session.usage
                    copyMetric("Token \(u.total) · 命中 " + cacheText(u) + " · 缓存读取 \(u.cached) / 有效输入 \(u.measure.coveredInput)")
                }
            }
            Button(flow.priorities.contains(session.id) ? "取消优先" : "优先接续") { flow.togglePriority(session.id) }
            if !flow.prefs.privacy {
                Button(flow.visitLabel(session)) { flow.visit(session) }
                Button("查看会话统计") { flow.inspect(session) }
            }
        }
        .onHover { over = $0 }
        .onScrollVisibilityChange(threshold: 0.01) { visible = $0 }
    }

    private var heading: some View {
        HStack(spacing: 6) {
            HStack(spacing: 4) {
                ClientIcon(source: session.source, size: selected ? 16 : 14)
                Text(session.source.rawValue).foregroundStyle(session.source.accent)
            }.fixedSize()
            if flow.board.project == nil && flow.showProjects {
                Text(flow.projectLabel(session.projectID))
                    .lineLimit(1).truncationMode(.middle)
                    .padding(.horizontal, 6).padding(.vertical, 2)
                    .background(Color.ink.opacity(0.09), in: Capsule())
                    .layoutPriority(-1)
            }
            if flow.priorities.contains(session.id) { Image(systemName:"star.fill").foregroundStyle(.yellow) }
            Circle().fill(tint).frame(width: 5, height: 5).padding(.leading, 2)
            let showAction = selected && flow.showsSummary(session)
            Text(showAction ? flow.feedback.heldTitle ?? stage.rawValue : stage.rawValue)
                .foregroundStyle(tint).fixedSize()
            Spacer(minLength: 0)
            if flow.prefs.showChildren, let children = flow.board.children[session.id], !children.isEmpty {
                Label("\(children.count)", systemImage: "rectangle.stack").opacity(0.84)
            }
            if selected && session.turn.plannedSteps > 0 {
                Text("\(session.turn.completedSteps)/\(session.turn.plannedSteps) 步").foregroundStyle(tint)
            }
            if flow.prefs.showElapsed && session.hasTurnTiming {
                Text(duration(session.duration(flow.now))).monospacedDigit().opacity(0.78)
            } else if !session.hasTurnTiming {
                Text(session.updated.formatted(.dateTime.month().day())).opacity(0.78)
            }
        }
        .font(.system(size: selected ? 12 : 11, weight: .medium)).lineLimit(1)
        .minimumScaleFactor(0.85)
    }

    private var metrics: some View {
        let u = session.usage
        return HStack(spacing:8) {
            if flow.prefs.showTokens {
                if selected {
                    Figure(title:session.hasTurnTiming ? "本轮 Token" : "累计 Token",text:u.total > 0 ? countText(u.total) : "待采样")
                        .help(u.total.formatted()+" Token")
                    Figure(title:session.hasTurnTiming ? "本轮命中率" : "累计命中率",text:cacheText(u),color:.sea)
                        .help("读取 " + u.cached.formatted() + " ÷ 有效输入 " + u.measure.coveredInput.formatted())
                } else {
                    Text(u.total > 0 ? countText(u.total)+" tok" : "待采样")
                    Text("命中 " + cacheText(u)).foregroundStyle(Color.sea).fixedSize()
                }
            }
            if selected && flow.prefs.showSpeed {
                Figure(title:stage == .done ? "均速 tok/s" : "最近 tok/s",text:session.requestRate.map { String(format:"%.1f",$0) } ?? "—")
            }
            if !selected && !flow.prefs.privacy && u.total > 0 {
                Spacer(minLength:0)
                Text(u.api.formattedUSD)
            }
        }.font(.system(size:11,weight:.medium)).monospacedDigit().lineLimit(1).minimumScaleFactor(0.78)
    }

    private var backdrop: some View {
        ZStack {
            shape.fill(Color.plate.opacity(over ? 0.15 : (flow.appearance == .glass ? 0.24 : 0.41)))
            shape.stroke(Color.ink.opacity(over ? 0.26 : 0.14), lineWidth: 0.8)
            if selected {
                ActivityTint(stage: stage) { color in
                    shape.fill(LinearGradient(colors: [color.opacity(0.13), color.opacity(0.035), .ink.opacity(0.045)],
                                              startPoint: .leading, endPoint: .trailing))
                        .overlay {
                            shape.stroke(LinearGradient(colors: [color.opacity(0.95), .ink.opacity(0.34), color.opacity(0.42)],
                                                        startPoint: .topLeading, endPoint: .bottomTrailing), lineWidth: 1)
                        }
                        .overlay(alignment: .topLeading) {
                            Capsule().fill(LinearGradient(colors: [.clear, color, .white.opacity(0.82), .clear],
                                                          startPoint: .leading, endPoint: .trailing))
                                .frame(width: 120, height: 1).padding(.leading, 25)
                        }
                }
                .overlay { ExecutionPulse(shape: shape) }
                .matchedGeometryEffect(id: "highlight", in: highlight)
            }
        }
        .allowsHitTesting(false)
    }
}
