import SwiftUI
import FlowCore

struct TaskPane: View {
    @Namespace private var highlight
    @EnvironmentObject var flow: Flow

    var body: some View {
        let cards = flow.showAll ? flow.board.all : flow.board.overview
        if cards.isEmpty {
            VStack(spacing: 12) {
                if flow.loading || flow.snapshot.indexing {
                    ProgressView().controlSize(.small)
                    Text("正在读取本机会话")
                } else {
                    Image(systemName: "terminal").font(.largeTitle).foregroundStyle(Color.sea)
                    Text((flow.source?.short ?? "") + " 暂无会话").font(.headline)
                    if flow.board.project != nil {
                        Button("查看全部项目") { flow.chooseProject(nil) }.foregroundStyle(Color.sea)
                    }
                }
            }.frame(maxWidth: .infinity).frame(height: 154).tile()
        } else {
            ForEach(cards) { session in
                VStack(spacing: 7) {
                    SessionCard(session: session, highlight: highlight)
                    if flow.board.expanded == session.id {
                        detail(session)
                            .transition(.opacity.combined(with: .offset(y: -4)))
                    }
                }
                .id(session.id)
            }
            footer
        }
    }

    private var footer: some View {
        let all = flow.board.filtered
        let running = all.filter { flow.displayedStage(for: $0) == .working }.count
        let thinking = all.filter { flow.displayedStage(for: $0) == .thinking }.count
        let waiting = all.filter { $0.stage(flow.now) == .waiting }.count
        let done = all.filter { $0.phase == .done }.count
        return HStack(spacing: 8) {
            if all.count > 4 {
                Button {
                    flow.showAll.toggle()
                } label: {
                    HStack(spacing: 4) {
                        Text(flow.showAll ? "收起列表" : "全部 \(all.count) 个会话")
                        Image(systemName: flow.showAll ? "chevron.up" : "chevron.down").font(.caption2)
                    }.foregroundStyle(Color.sea)
                }
            } else {
                Text("\(all.count) 个会话")
            }
            Spacer(minLength: 0)
            if running > 0 { Text("\(running) 运行中") }
            if thinking > 0 { Text("\(thinking) 思考中").foregroundStyle(Stage.thinking.color) }
            if waiting > 0 { Text("\(waiting) 待确认").foregroundStyle(Color.amber) }
            if done > 0 { Text("\(done) 已完成") }
        }
        .font(.system(size: 11, weight: .medium)).monospacedDigit()
        .opacity(0.85).padding(.horizontal, 6).frame(height: 17).lineLimit(1)
    }

    @ViewBuilder
    private func detail(_ session: Session) -> some View {
        switch flow.detail {
        case .progress:
            ActivityCard(session: session)
            TurnReport(s: session)
        case .log: commandList(session)
        case .children:
            VStack(spacing: 7) {
                title("子任务")
                ForEach(flow.children) { child in
                    Divider()
                    HStack(spacing: 8) {
                        let stage = child.stage(flow.now)
                        Image(systemName: stage.symbol).foregroundStyle(stage.color)
                        Text(flow.title(for: child)).fontWeight(.medium).lineLimit(1)
                        Spacer()
                        if flow.prefs.showTokens && child.usage.total > 0 {
                            Text(countText(child.usage.total) + " tok").opacity(0.78)
                        }
                        Text(stage.rawValue).foregroundStyle(stage.color)
                        if flow.prefs.showElapsed && child.hasTurnTiming {
                            Text(duration(child.duration(flow.now))).monospacedDigit()
                        }
                    }.font(.system(size: 12))
                    if !flow.prefs.privacy && flow.prefs.showSummary && !child.summary.isEmpty {
                        Text(singleLine(child.summary)).lineLimit(2).font(.caption).opacity(0.8)
                            .frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
            }.padding(13).tile()
        }
    }

    func title(_ name: String) -> some View {
        HStack {
            Text(name).font(.headline)
            Spacer()
            Button("返回任务") { flow.detail = .progress }.foregroundStyle(Color.sea)
        }
    }

    func commandList(_ s: Session) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            title("命令输出")
            if !flow.detailsEnabled {
                Button("仅显示退出码和耗时 · 在设置中允许显示片段") { flow.settings() }
                    .font(.caption).foregroundStyle(Color.sea)
            }
            ForEach(s.commands.suffix(12).reversed()) { step in
                Divider()
                HStack(alignment: .top) {
                    Image(systemName: step.bad ? "xmark.circle" : "checkmark.circle")
                        .foregroundStyle(step.bad ? Color.salmon : .sea)
                    Text(flow.detailsEnabled ? step.output ?? "" : String((step.output ?? "").prefix(while: { !$0.isNewline })))
                        .font(.system(size: 11, design: .monospaced)).fixedSize(horizontal: false, vertical: true)
                    Spacer()
                    Text(step.date, style: .time).opacity(0.68)
                }
            }
        }.padding(14).tile()
    }

}

private struct ActivityCard: View {
    @EnvironmentObject var flow: Flow
    let session: Session
    @State private var frozen: Session?
    @State private var full = false
    private var current: Session { flow.follow ? session : frozen ?? session }

    var body: some View {
        let s = current
        let showSummary = flow.prefs.showSummary && !flow.prefs.privacy && !s.summary.isEmpty
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 9) {
                Label("任务进展", systemImage: "bubble.left.and.bubble.right").font(.headline)
                Spacer(minLength: 0)
                Group {
                    if !flow.prefs.privacy && !session.commands.isEmpty {
                        Button { flow.detail = .log } label: {
                            Image(systemName: "terminal").frame(width: 24, height: 24)
                        }.help("命令输出").accessibilityLabel("命令输出")
                    }
                    if flow.prefs.showChildren && !flow.children.isEmpty {
                        Button { flow.detail = .children } label: {
                            Image(systemName: "rectangle.stack").frame(width: 24, height: 24)
                        }.help("子任务").accessibilityLabel("子任务")
                    }
                }
                Button(flow.history ? "最近三条" : "全部记录") {
                    flow.history.toggle()
                    if !flow.history { flow.follow = true }
                }.font(.system(size: 11))
                Button {
                    if flow.follow { frozen = session }
                    flow.follow.toggle()
                } label: {
                    Image(systemName: flow.follow ? "pause.fill" : "play.fill")
                        .font(.system(size: 10))
                        .foregroundStyle(flow.follow ? Color.sea : .amber)
                        .frame(width: 24, height: 24)
                        .background(Color.sea.opacity(0.1), in: Circle())
                }
                .help(flow.follow ? "暂停滚动" : "继续滚动")
                .accessibilityLabel(flow.follow ? "暂停滚动" : "继续滚动")
            }
            if showSummary {
                Button { full.toggle() } label: {
                    Text(full ? s.summary : singleLine(s.summary))
                        .lineLimit(full ? nil : 2).multilineTextAlignment(.leading)
                        .fixedSize(horizontal: false, vertical: true)
                        .font(.system(size: 13)).opacity(0.94)
                }.help(full ? "收起进度" : "展开公开进度")
            }
            Divider()
            if flow.history {
                ScrollViewReader { reader in
                    ScrollView {
                        LazyVStack(spacing: 0) {
                            ForEach(s.steps) { step in entry(step, s) }
                        }
                    }
                    .frame(height: min(230, Double(s.steps.count) * 27))
                    .onAppear { reader.scrollTo(s.steps.last?.id, anchor: .bottom) }
                    .onScrollPhaseChange { _, new in
                        if new == .interacting && flow.follow {
                            frozen = session
                            flow.follow = false
                        }
                    }
                    .onChange(of: s.steps.last?.id) { _, id in
                        if flow.follow { reader.scrollTo(id, anchor: .bottom) }
                    }
                    .onChange(of: flow.follow) { _, active in
                        if active { reader.scrollTo(session.steps.last?.id, anchor: .bottom) }
                    }
                }
            } else {
                VStack(spacing: 0) {
                    ForEach(s.steps.suffix(3)) { step in entry(step, s) }
                }
            }
        }
        .padding(.horizontal, 14).padding(.vertical, 11)
        .frame(maxWidth: .infinity, alignment: .leading).tile()
        .onChange(of: flow.follow) { _, live in if !live { frozen = session } }
        .onAppear { if !flow.follow && frozen == nil { frozen = session } }
    }

    func entry(_ step: Step, _ s: Session) -> some View {
        let last = step.id == s.steps.last?.id
        let active = last && s.stage(flow.now).live
        let tint = step.bad ? Color.salmon : (active ? s.stage(flow.now).color : .sea)
        return HStack(spacing: 9) {
            ZStack {
                if !last { Rectangle().fill(Color.ink.opacity(0.18)).frame(width: 1, height: 11).offset(y: 13) }
                Circle().fill(tint.opacity(0.15)).frame(width: 15, height: 15)
                if active { Circle().fill(tint).frame(width: 7, height: 7).shadow(color: tint, radius: 4) }
                else { Image(systemName: step.bad ? "xmark" : "checkmark").font(.system(size: 9, weight: .bold)).foregroundStyle(tint) }
            }
            Text(step.title).fontWeight(last ? .semibold : .regular).lineLimit(1)
            Spacer(minLength: 3)
            Text(step.date.formatted(.dateTime.hour(.twoDigits(amPM: .omitted)).minute().second()))
                .font(.system(size: 11, design: .monospaced))
        }
        .frame(height: 27).font(.system(size: 12)).opacity(last ? 1 : 0.84)
        .id(step.id)
    }
}
