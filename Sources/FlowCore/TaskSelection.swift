import Foundation

/// Automatic selection stays on the same live task. SessionBoard handles completion handoff.
package struct TaskSelection: Equatable {
    package private(set) var manual: String?
    package private(set) var current: String?

    package init(manual: String? = nil) {
        self.manual = manual
        current = manual
    }

    package mutating func select(_ id: String?) {
        manual = id
        current = id
    }

    package mutating func reconcile(_ ranked: [Session], now: Date, indexing: Bool) {
        if let id = manual {
            if ranked.contains(where: { $0.id == id }) || indexing { current = id; return }
            manual = nil
        }
        if let id = current, let s = ranked.first(where: { $0.id == id }), s.stage(now).live { return }
        current = ranked.first?.id
    }
}

package struct Project: Identifiable {
    package var id: String
    package var label: String
    package var sessions: [Session]
    package var chosen: Session
}

extension Array where Element == Session {
    package func stableTasks() -> [Session] {
        sorted {
            let l = $0.start ?? .distantPast, r = $1.start ?? .distantPast
            return l == r ? $0.id < $1.id : l < r
        }
    }

    package func projects(current: String?, now: Date) -> [Project] {
        let groups = Dictionary(grouping: self, by: \.projectID)
        let duplicates = Dictionary(grouping: groups.values.compactMap(\.first), by: \.project)
        return groups.compactMap { id, tasks -> Project? in
            guard let first = tasks.first else { return nil }
            let best = tasks.first(where: { $0.id == current && $0.stage(now).live })
                ?? tasks.first(where: { $0.parent == nil && $0.stage(now).live })
                ?? tasks.first(where: { $0.stage(now).live })
                ?? tasks.first(where: { $0.parent == nil }) ?? first
            var label = best.project
            if (duplicates[label]?.count ?? 0) > 1 {
                let parent = URL(fileURLWithPath: id).deletingLastPathComponent().lastPathComponent
                label = parent + "/" + label
            }
            return Project(id: id, label: label, sessions: tasks.stableTasks().reversed(), chosen: best)
        }.sorted {
            let left = $0.chosen.stage(now).live, right = $1.chosen.stage(now).live
            if left != right { return left }
            if $0.label == $1.label { return $0.id < $1.id }
            return $0.label.localizedStandardCompare($1.label) == .orderedAscending
        }
    }
}

/// Project filtering and the selected card are deliberately independent.
/// A live update changes the contents of a slot, never its position.
package struct SessionBoard {
    package private(set) var project: String?
    package private(set) var selected: String?
    package private(set) var expanded: String?
    private var order: [String] = []
    package private(set) var roots: [Session] = []
    package private(set) var filtered: [Session] = []
    package private(set) var children: [String: [Session]] = [:]
    private var selection = TaskSelection()
    // Only an explicit visit to a finished turn should pin it against future work.
    package private(set) var reviewedTurn: Date?
    private var slots: [String] = []
    package var focused: Session? { filtered.first { $0.id == selected } }
    package var overview: [Session] {
        slots.compactMap { id in filtered.first(where: { $0.id == id }) }
    }
    package var all: [Session] {
        let byID = Dictionary(uniqueKeysWithValues: filtered.map { ($0.id, $0) })
        return order.compactMap { byID[$0] }
    }
    package init() {}

    package mutating func filter(_ key: String?, restore id: String? = nil, reviewedTurn: Date? = nil) {
        project = key
        selection.select(id)
        selected = id
        self.reviewedTurn = id == nil ? nil : reviewedTurn
        expanded = nil
        slots.removeAll()
        order.removeAll()
    }

    package mutating func toggle(_ id: String) {
        select(id, showDetails: expanded != id)
    }

    package mutating func select(_ id: String, showDetails: Bool = false) {
        guard let chosen = filtered.first(where: { $0.id == id }) else { return }
        reviewedTurn = chosen.ended ? (chosen.start ?? chosen.updated) : nil
        expanded = showDetails ? id : nil
        selected = id
        selection.select(id)
        if !slots.contains(id) {
            if slots.count >= 4 { slots.removeLast() }
            slots.append(id)
        }
    }

    /// Returns true when the newly selected live task should be saved.
    @discardableResult
    package mutating func refresh(_ ranked: [Session], now: Date, indexing: Bool, source: AgentSource? = nil,
                                  preserveMissing: Bool = false,
                                  autoHandoff: Bool = false, preferred: Set<String> = []) -> Bool {
        let previous = focused
        let byID = Dictionary(uniqueKeysWithValues: ranked.map { ($0.id, $0) })
        var parents = [Session]()
        var nested = [String: [Session]]()
        for var session in ranked {
            // The event history records output completion. The live board shows
            // the foreground owner after that handoff, never a timed execution pulse.
            if session.phase == .working, session.resumeThinkingAt != nil {
                session.phase = .thinking
            }
            var root = session
            var seen = Set([root.id])
            while let parent = root.parent, let next = byID[parent], seen.insert(parent).inserted {
                root = next
            }
            if root.id == session.id { parents.append(session) }
            else { nested[root.id, default: []].append(session) }
        }
        roots = parents
        children = nested.mapValues { $0.stableTasks() }
        filtered = parents.filter {
            (project == nil || $0.projectID == project) && (source == nil || $0.source == source)
        }
        let pool = Set(filtered.map(\.id))
        // A read issue can hide a card, but should not prevent handoff between
        // two cards whose current states are both available.
        let incomplete = indexing || preserveMissing
        if let expanded, !pool.contains(expanded), !incomplete { self.expanded = nil }
        // Hold the result even for an automatically selected task. Otherwise a
        // ranking change can skip the result or bypass the disabled preference.
        if let previous, previous.phase.live,
           filtered.first(where: { $0.id == previous.id })?.ended == true {
            selection.select(previous.id)
        }
        selection.reconcile(filtered, now: now, indexing: incomplete)
        if selection.current != selected { reviewedTurn = nil }
        selected = selection.current
        let current = focused
        if let current, !current.ended || reviewedTurn != (current.start ?? current.updated) {
            reviewedTurn = nil
        }
        // Background completion stays in the same slot. Newly active sessions can
        // replace old finished cards, but never the chosen one.
        let active = filtered.filter { $0.stage(now).live || children[$0.id]?.contains(where: { $0.stage(now).live }) == true }
        let live = Set(active.map(\.id))
        let activeIDs = active.stableTasks().map(\.id)
        order = order.filter { pool.contains($0) }
        var known = Set(order)
        for id in activeIDs + filtered.map(\.id) where known.insert(id).inserted { order.append(id) }
        slots = slots.filter { pool.contains($0) }
        var wanted = Set<String>()
        if let selected, pool.contains(selected) { wanted.insert(selected) }
        for id in order where live.contains(id) && wanted.count < 4 { wanted.insert(id) }
        for id in slots where wanted.count < 4 { wanted.insert(id) }
        for s in filtered where wanted.count < 4 { wanted.insert(s.id) }
        slots = slots.filter { wanted.contains($0) }
        for id in activeIDs + filtered.map(\.id) where wanted.remove(id) != nil && !slots.contains(id) {
            slots.append(id)
        }

        // Re-evaluate after indexing and on later arrivals, even if no successor
        // existed when the three-second result display first expired.
        guard autoHandoff, !indexing, reviewedTurn == nil, !activeIDs.isEmpty,
              let current, current.ended, now.timeIntervalSince(current.updated) >= 3,
              let next = successor(after: current.id, now: now, preferred: preferred) else { return false }
        select(next.id, showDetails: expanded == current.id)
        return true
    }
}

extension SessionBoard {
    /// Filter order is the stable tie breaker.
    package func successor(after finished: String, now: Date, preferred: Set<String> = []) -> Session? {
        guard selected == finished, let focused, focused.ended else { return nil }
        let candidates = all.filter { $0.id != finished && $0.stage(now).live }
        func score(_ s: Session) -> Int {
            (s.stage(now) == .waiting ? 2 : 0) + (preferred.contains(s.id) ? 1 : 0)
        }
        return candidates.max { score($0) < score($1) }
    }
}
