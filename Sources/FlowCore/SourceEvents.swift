import Foundation
import Darwin

/// Observe writes without holding a read handle on the clients' logs or databases.
/// The regular scan still discovers sources that do not yet exist or cannot be watched.
/// Source registries and batches are confined to queue, including observer callbacks.
package final class SourceEvents: @unchecked Sendable {
    private let queue = DispatchQueue(label:"QuotaFlow.Events", qos:.userInitiated)
    private var sources = [URL: DispatchSourceFileSystemObject]()
    private var changed = Set<URL>()
    private let wake: @Sendable (Set<URL>) -> Void

    package init(wake: @escaping @Sendable (Set<URL>) -> Void) { self.wake = wake }
    deinit { for source in sources.values { source.cancel() } }

    package func watch(_ files: [URL]) {
        queue.sync {
            var paths = Set(files)
            for url in files where ["jsonl","zstd"].contains(url.pathExtension) {
                paths.insert(url.deletingLastPathComponent())
            }
            for key in self.sources.keys where !paths.contains(key) { self.sources.removeValue(forKey:key)?.cancel() }
            for url in paths where self.sources[url] == nil {
                let fd = Darwin.open(url.path, O_EVTONLY | O_NOFOLLOW | O_CLOEXEC)
                guard fd >= 0 else { continue }
                let source = DispatchSource.makeFileSystemObjectSource(fileDescriptor:fd,
                    eventMask:[.write,.extend,.delete,.rename,.revoke],queue:self.queue)
                let liveLog = url.pathExtension == "jsonl"
                var previous: FileStamp?
                var nextImmediate = DispatchTime(uptimeNanoseconds: 0)
                source.setCancelHandler { Darwin.close(fd) }
                source.setEventHandler { [weak self] in
                    guard let self, let active = self.sources[url] else { return }
                    if !active.data.intersection([.delete,.rename,.revoke]).isEmpty {
                        self.sources.removeValue(forKey:url)?.cancel()
                    } else if liveLog {
                        // One append can deliver both write and extend. Publish the leading edge
                        // immediately, then batch only distinct writes in a continuous stream.
                        let stamp = FileStamp(url)
                        if let stamp, stamp == previous { return }
                        previous = stamp
                        let now = DispatchTime.now()
                        let leading = now >= nextImmediate
                        nextImmediate = now + .milliseconds(4)
                        if leading && !self.changed.contains(url) {
                            self.wake([url])
                            return
                        }
                    }
                    let schedule = self.changed.isEmpty
                    self.changed.insert(url)
                    if schedule {
                        let delay = liveLog ? 4 : 12
                        self.queue.asyncAfter(deadline:.now() + .milliseconds(delay)) { [weak self] in
                            guard let self else { return }
                            let batch = self.changed
                            self.changed.removeAll()
                            self.wake(batch)
                        }
                    }
                }
                self.sources[url] = source
                source.resume()
            }
        }
    }
}
