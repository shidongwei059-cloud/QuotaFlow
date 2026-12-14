import AppKit
import Synchronization
import CryptoKit
import SwiftUI
import FlowCore

enum Page: String, CaseIterable {
    case task = "任务", quota = "额度", stats = "统计"
    var icon: String {
        switch self {
        case .task: "waveform.path.ecg"
        case .quota: "gauge.with.dots.needle.67percent"
        case .stats: "chart.bar.fill"
        }
    }
}

enum Detail { case progress, log, children }
enum DisplayMode: String, CaseIterable, Codable {
    case small = "极简", standard = "标准", live = "实时输出"
}
enum Effect: String, CaseIterable, Codable {
    case flow = "流光", specks = "微粒", mist = "烟雾"
    var label: String {
        switch self {
        case .flow: "绸带"
        case .specks: "微粒"
        case .mist: "雾光"
        }
    }
}

struct Preferences: Codable, Equatable {
    var smart = true, pill = false, showBadge = true, hover = true
    var mode = DisplayMode.live
    var compact = 550.0, minimum = 350.0, maximum = 650.0
    var width = 560.0, height = 560.0, badge = 232.0
    var clarity = 0.85, edge = 0.60, radius = 30.0, speed = 1.0
    var effect = Effect.flow
    var showProject = true, showElapsed = true, showSummary = true
    var showTokens = true, showSpeed = true, showOutput = false, showChildren = true
    var privacy = false, animate = true, alert = true
    var display = ""
    static let key = "flow-settings-v1"
    static func load() -> Self {
        guard let data = UserDefaults.standard.data(forKey: key),
              let p = try? JSONDecoder().decode(Self.self, from: data) else { return Self() }
        return p
    }
    func save() {
        if let data = try? JSONEncoder().encode(self) { UserDefaults.standard.set(data, forKey: Self.key) }
    }
}

extension Stage {
    var color: Color {
        switch self {
        case .thinking: .lavender
        case .waiting: .amber
        case .done: .successful
        case .failed: .salmon
        case .quiet, .stopped, .idle: .ink.opacity(0.74)
        default: .sea
        }
    }
    var symbol: String {
        switch self {
        case .thinking: "ellipsis"
        case .waiting: "questionmark.bubble.fill"
        case .failed: "exclamationmark.circle.fill"
        case .done: "checkmark.circle.fill"
        case .quiet: "clock"
        case .idle: "moon.stars.fill"
        case .stopped: "stop.circle"
        case .working: "waveform"
        }
    }
}

func countText(_ value: Int) -> String {
    let n = Double(value)
    if n >= 1_000_000_000 { return String(format: "%.2fB", n / 1e9) }
    if n >= 1_000_000 { return String(format: "%.2fM", n / 1e6) }
    if n >= 1000 { return String(format: "%.1fK", n / 1000) }
    return String(value)
}

func duration(_ seconds: Int) -> String {
    let s = max(0, seconds)
    return (s >= 3600 ? "\(s / 3600):" : "") + String(format: "%02d:%02d", (s / 60) % 60, s % 60)
}

func singleLine(_ text: String) -> String {
    text.split(whereSeparator: \.isWhitespace).joined(separator: " ")
}

@MainActor
final class Flow: ObservableObject {
    @Published var appearance = FlowAppearance.saved {
        didSet {
            UserDefaults.standard.set(appearance.rawValue, forKey:FlowAppearance.key)
            appearance.apply()
        }
    }
    @Published var prefs = Preferences.load() {
        didSet {
            prefs.save()
            if oldValue.showOutput != prefs.showOutput || oldValue.privacy != prefs.privacy {
                if prefs.privacy || !prefs.showOutput { detail = .progress }
                refresh()
            }
        }
    }
    @Published var dashboard = DashboardSettings.load() {
        didSet {
            dashboard.save()
            if dashboard.next != oldValue.next { updateTasks() }
        }
    }
    @Published var priorities = Set<String>()
    @Published var statsSessionID: String?
    @Published var snapshot = Snapshot() {
        didSet {
            updateTasks()
            if let statsSessionID, !snapshot.indexing, !snapshot.sessions.contains(where: { $0.id == statsSessionID }) {
                self.statsSessionID = nil
            }
        }
    }
    @Published var now = Date() { didSet { updateTasks() } }
    @Published var loading = true
    @Published var expanded = false
    @Published var pinned = false
    @Published var page = Page.task
    @Published var detail = Detail.progress
    private static let selectionKey = "flow-selected-task-v1"
    private static let reviewKey = "flow-reviewed-turn-v1"
    private static let filterKey = "flow-project-scope-v1"
    private static let sourceKey = "flow-source-v1"
    @Published private(set) var source = UserDefaults.standard.string(forKey: Flow.sourceKey).flatMap(AgentSource.init(rawValue:))
    private var restoreChoice = true
    private(set) var board = SessionBoard()
    @Published var projectMenu = false
    @Published var showAll = false
    @Published var follow = true
    @Published var history = false
    @Published var days = 7
    @Published var rangeStart = Calendar.current.date(byAdding:.day, value:-6, to:Date())!
    @Published var rangeEnd = Date()
    @Published var notice: String?
    @Published var notch = 0.0
    var frameInterval = 1.0 / 60
    @Published var topHeight = 37.0
    @Published var available = CGSize(width: 1200, height: 820)
    @Published var bodyHeight = 260.0
    @Published var dragging = false
    var lyricClock = LyricClock()
    var settings: () -> Void = {}
    var showStats: () -> Void = {}
    var suppressHoverUntil = Date.distantPast
    var waitForExit = false
    var overSettings = false
    var lastActivity = Date()
    private let reader: Mutex<LocalSources>
    private lazy var events = SourceEvents { [weak self] changed in
        Task { @MainActor [weak self] in self?.refresh(changed: changed) }
    }
    private var pendingPaths = Set<URL>()
    init(reader: LocalSources? = nil) {
        self.reader = Mutex(reader ?? LocalSources(claudeRoot: ProcessInfo.processInfo.environment["CLAUDE_CONFIG_DIR"]
        .flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0) : nil }))
        appearance.apply()
    }
    private let queue = DispatchQueue(label: "QuotaFlow.Local", qos: .userInitiated)
    private var polling = false
    private var again = false
    private var forceNextScan = false
    private var timer: Timer?
    private var noticeTask: Task<Void, Never>?

    private var ranked: [Session] = []
    private(set) var projects: [Project] = []
    private func fingerprint(_ id: String) -> String {
        Data(SHA256.hash(data: Data(id.utf8))).base64EncodedString()
    }

    @Published private(set) var feedback = ExecutionFeedback()
    private var feedbackWake: Task<Void, Never>?

    private func updateFeedback() {
        var next = feedback
        next.update(focus, stage: stage, at: CACurrentMediaTime(), motion: motion, frameInterval: frameInterval)
        guard next != feedback else { return }
        let reschedule = next.nextWake != feedback.nextWake
        feedback = next
        guard reschedule else { return }
        feedbackWake?.cancel()
        guard let deadline = next.nextWake else { return }
        feedbackWake = Task { @MainActor [weak self] in
            do { try await Task.sleep(for: .seconds(max(0, deadline - CACurrentMediaTime()))) }
            catch { return }
            self?.updateFeedback()
        }
    }

    var displayStage: Stage { feedback.display(stage) }

    func displayedStage(for session: Session) -> Stage {
        session.id == board.selected ? displayStage : session.stage(now)
    }

    private func updateTasks() {
        ranked = snapshot.ranked(now)
        let partial = loading || snapshot.indexing
        if restoreChoice && !loading {
            let defaults = UserDefaults.standard
            let id = defaults.string(forKey: Self.selectionKey)
            let saved = defaults.string(forKey: Self.filterKey)
            let scope: String?
            if let saved {
                scope = saved == "*" ? nil : ranked.first { fingerprint($0.projectID) == saved }?.projectID
            } else {
                // Migrate a previous version's explicit session selection.
                scope = ranked.first { $0.id == id }?.projectID
            }
            // The newest file may belong to another project. Wait until the
            // saved scope is available before showing any of its cards.
            let needsProject = saved.map { $0 != "*" } ?? (id != nil)
            if partial && needsProject && scope == nil { return }
            board.filter(scope, restore: id, reviewedTurn: defaults.object(forKey: Self.reviewKey) as? Date)
            restoreChoice = false
        }
        if !partial && snapshot.issues.isEmpty, let key = board.project, !ranked.contains(where: { $0.projectID == key }) {
            board.filter(nil)
        }
        let switched = board.refresh(ranked, now: now, indexing: partial, source: source,
                                     preserveMissing: activeIssue != nil, autoHandoff: dashboard.next,
                                     preferred: priorities)
        projects = board.roots.projects(current: board.selected, now: now)
        if switched { saveChoice() } else { updateFeedback() }
    }
    var focus: Session? { board.focused }
    var badgeSource: AgentSource { source ?? focus?.source ?? .codex }
    var activeIssue: String? {
        if let source { return snapshot.issues[source] }
        return snapshot.sessions.isEmpty ? snapshot.issues[.codex] : nil
    }
    var visibleSources: [AgentSource] { source.map { [$0] } ?? AgentSource.allCases }
    func chooseSource(_ value: AgentSource?) {
        guard source != value else { return }
        statsSessionID = nil
        source = value
        UserDefaults.standard.set(value?.rawValue, forKey: Self.sourceKey)
        restoreChoice = false
        let keep = focus.flatMap { value == nil || $0.source == value ? $0.id : nil }
        board.filter(board.project, restore: keep, reviewedTurn: board.reviewedTurn)
        updateTasks()
        saveChoice()
        projectMenu = false
        showAll = false
    }
    var showProjects: Bool { !prefs.privacy && prefs.showProject }
    var projectName: String {
        guard let id = board.project else { return "全部项目" }
        return projectLabel(id)
    }
    func projectLabel(_ key: String) -> String {
        guard let index = projects.firstIndex(where: { $0.id == key }) else { return "项目" }
        return showProjects ? projects[index].label : "项目 \(index + 1)"
    }
    func title(for s: Session) -> String {
        guard !prefs.privacy else { return "会话 · \(s.shortID)" }
        let value = prefs.showSummary || !s.title.isEmpty ? s.cardTitle : "会话 · \(s.shortID)"
        let duplicate = board.filtered.contains { $0.id != s.id && $0.projectID == s.projectID && $0.cardTitle == value }
        return duplicate ? "\(value) · \(s.shortID)" : value
    }
    func openProjects() {
        open()
        projectMenu = true
    }
    var stage: Stage {
        guard let s = focus else { return .idle }
        if !expanded, board.project == nil, !s.stage(now).live, now.timeIntervalSince(s.updated) > 16 { return .idle }
        return s.stage(now)
    }
    var children: [Session] {
        guard let id = focus?.id else { return [] }
        return board.children[id] ?? []
    }
    var parallel: [Session] { board.filtered.filter { $0.stage(now).live } }
    var heading: String {
        guard showProjects, let focus, stage != .idle || board.project != nil else { return source?.short ?? (focus?.source.short ?? "余量") }
        return projectLabel(focus.projectID)
    }
    var compactText: String {
        if let notice { return notice }
        if loading || (snapshot.indexing && stage == .idle) { return "正在读取" }
        if stage == .idle { return activeIssue == nil ? "待机" : "暂无记录" }
        guard prefs.mode == .live, let s = focus, stage.live, !prefs.privacy else { return displayStage.rawValue }
        return progressText(s)
    }
    func showsSummary(_ s: Session) -> Bool {
        !prefs.privacy && prefs.showSummary && !s.summary.isEmpty
    }
    var compactActionOnly: Bool {
        guard notice == nil, prefs.mode == .live, let focus,
              displayStage == .thinking || displayStage == .working else { return false }
        return !showsSummary(focus)
    }
    func progressText(_ s: Session) -> String {
        let current = displayedStage(for: s)
        if prefs.privacy { return current.rawValue }
        if current == .waiting { return "请在 " + s.source.short + " 中回复" }
        if s.ended { return s.phase == .done ? "任务已完成" : s.phase.rawValue }
        // A tool changes the status slot, not the sentence being read.
        if showsSummary(s) { return singleLine(String(s.summary.prefix(120))) }
        if current == .working, let title = s.id == board.selected ? feedback.heldTitle : s.executionTitle { return title }
        if current == .thinking { return Stage.thinking.rawValue }
        return s.action
    }
    var width: CGFloat { expanded ? expandedWidth : compactWidth }
    var expandedWidth: CGFloat { min(available.width, max(prefs.width, notch + 248)) }
    var compactWidth: CGFloat {
        let gap = notch
        let requested: Double
        if prefs.smart {
            let left = Double(heading.count * 12) + (prefs.showElapsed && stage != .idle ? 75 : 12)
            let right = Double((compactActionOnly ? 7 : compactText.count) * 12)
            let side = prefs.mode == .small ? 68 : max(left, right) + 58
            requested = (gap + side * 2).clamped(to: prefs.minimum...max(prefs.maximum, prefs.minimum))
        } else { requested = prefs.compact }
        return min(available.width, max(requested, gap + 108))
    }
    var headerHeight: Double { max(45, topHeight + 7) }
    var contentLimit: Double { max(116, min(prefs.height, available.height) - headerHeight - 106) }
    var menuHeight: Double { min(contentLimit + 41, 308, 14 + Double(projects.count + 1) * 36) }
    var height: Double { expanded ? expandedHeight : topHeight }
    var expandedHeight: Double {
        headerHeight + max(min(contentLimit, ceil(bodyHeight)) + 106, projectMenu ? menuHeight + 13 : 0)
    }
    var badgeWidth: Double {
        let minimum = dashboard.mode == .custom && dashboard.custom.count == 3 ? 292.0 :
            (dashboard.mode == .quota ? 160.0 : 208.0)
        return min(max(minimum, prefs.badge), available.width)
    }
    var motion: Bool { prefs.animate && !NSWorkspace.shared.accessibilityDisplayShouldReduceMotion }
    var detailsEnabled: Bool { !prefs.privacy && prefs.showOutput }

    func start() {
        refresh()
        let timer = Timer(timeInterval: 1, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.now = Date()
                self.refresh()
            }
        }
        timer.tolerance = 0.15
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    func refresh(force: Bool = false, changed: Set<URL> = []) {
        pendingPaths.formUnion(changed)
        if force { forceNextScan = true }
        guard !polling else { again = true; return }
        polling = true
        let paths = pendingPaths
        pendingPaths.removeAll()
        let events = self.events
        let scan = forceNextScan
        forceNextScan = false
        let show = detailsEnabled
        let partial: (Snapshot) -> Void = { [weak self] result in
            DispatchQueue.main.async {
                guard let self, self.detailsEnabled == show else { return }
                self.receive(result)
            }
        }
        queue.async { [weak self] in
            guard let update = self?.reader.withLock({ reader in
                let result = reader.poll(showOutput: show, force: scan, changed: paths, partial: partial)
                events.watch(reader.watchPaths)
                return result
            }) else { return }
            DispatchQueue.main.async {
                guard let self else { return }
                self.polling = false
                if self.detailsEnabled == show { self.receive(update) }
                if self.again { self.again = false; self.refresh() }
            }
        }
    }

    private func receive(_ update: Snapshot) {
        guard loading || update != snapshot else { return }
        if prefs.alert && !loading && !update.indexing && !snapshot.indexing {
            let last = focus
            if let last, last.phase.live, let current = update.sessions.first(where: { $0.id == last.id }),
               last.phase != current.phase, [.waiting, .failed, .done].contains(current.phase) {
                var text = current.phase == .waiting ? "请在 " + current.source.short + " 中回复" : "任务" + current.phase.rawValue
                if current.phase == .done, prefs.showTokens, !prefs.privacy, current.usage.total > 0 {
                    text += " · " + countText(current.usage.total) + " tok"
                    if let ratio = current.usage.cacheRatio { text += " · 缓存 " + pct(ratio) }
                }
                notify(text)
            }
            for tool in visibleSources {
                guard let quota = update.quotas[tool], let old = snapshot.quotas[tool], quota.date > old.date else { continue }
                for w in quota.limits where w.valid(now) {
                    guard let prev = old.limits.first(where: { $0.minutes == w.minutes }) else { continue }
                    if w.remaining <= 10, prev.remaining > 10 { notify(tool.short + " \(w.label)剩余 \(w.remaining)%") }
                    else if w.remaining > 10, prev.remaining <= 10 { notify(tool.short + " \(w.label)已恢复") }
                }
            }
        }
        if prefs.alert && !loading && !snapshot.indexing && !update.indexing {
            let old = Dictionary(uniqueKeysWithValues: board.filtered.map { ($0.id, $0.phase) })
            if let changed = update.sessions.first(where: { s in
                s.id != board.selected && old[s.id]?.live == true && old[s.id] != s.phase && [.waiting,.failed].contains(s.phase)
            }) { notify(changed.source.short + " · " + changed.phase.rawValue) }
        }
        if let previous = focus, previous.phase == .waiting || previous.ended, let id = focus?.id,
           let phase = update.sessions.first(where: { $0.id == id })?.phase, phase != .waiting,
           phase.live { noticeTask?.cancel(); notice = nil }
        if loading { loading = false }
        snapshot = update
        if detail == .log && (focus?.commands.isEmpty != false || prefs.privacy) { detail = .progress }
    }

    func notify(_ text: String) {
        noticeTask?.cancel()
        notice = text
        noticeTask = Task {
            try? await Task.sleep(for: .seconds(5))
            if !Task.isCancelled { notice = nil }
        }
    }

    func open(_ tab: Page = .task, pin: Bool = true) {
        lastActivity = Date()
        expanded = true
        pinned = pin
        page = tab
    }

    func collapse() {
        waitForExit = true
        suppressHoverUntil = Date().addingTimeInterval(0.75)
        pinned = false
        expanded = false
        projectMenu = false
        detail = .progress
        history = false
        follow = true
    }

    private func saveChoice() {
        updateFeedback()
        restoreChoice = false
        UserDefaults.standard.set(board.selected, forKey: Self.selectionKey)
        UserDefaults.standard.set(board.reviewedTurn, forKey: Self.reviewKey)
        UserDefaults.standard.set(board.project.map(fingerprint) ?? "*", forKey: Self.filterKey)
        notice = nil
        detail = .progress
        history = false
        follow = true
    }

    func chooseProject(_ key: String?) {
        restoreChoice = false
        statsSessionID = nil
        board.filter(key)
        updateTasks()
        saveChoice()
        projectMenu = false
        showAll = false
    }

    func selectCard(_ session: Session) {
        statsSessionID = nil
        board.select(session.id)
        saveChoice()
    }

    func toggleCard(_ session: Session) {
        statsSessionID = nil
        board.toggle(session.id)
        saveChoice()
    }

    func resize(_ newWidth: Double) {
        if expanded { prefs.width = newWidth.rounded().clamped(to: 420...1000) }
        else {
            prefs.smart = false
            prefs.compact = newWidth.rounded().clamped(to: 280...900)
        }
    }

    func resetWidth() {
        if expanded { prefs.width = Preferences().width }
        else {
            prefs.smart = true
            prefs.compact = Preferences().compact
            prefs.minimum = Preferences().minimum
            prefs.maximum = Preferences().maximum
        }
    }
}
