import Foundation

/// Delivers a sequence of values to any number of `AsyncStream` subscribers.
///
/// A new subscriber first receives the most recent values: one by default, or as many as the
/// broadcaster was created to replay. A subscriber that reads slowly keeps only the newest values.
final class Broadcaster<Element: Sendable>: @unchecked Sendable {
    /// The number of unread values a subscriber keeps.
    static var bufferSize: Int { 64 }

    /// Guards the mutable state below.
    private let lock = NSLock()

    /// The open subscriptions.
    private var continuations: [UUID: AsyncStream<Element>.Continuation] = [:]

    /// The number of recent values a new subscriber receives.
    private let replayCount: Int

    /// The values sent most recently, oldest first. At most `replayCount` of them.
    private var recent: [Element] = []

    /// Whether `finish()` has been called.
    private var isFinished = false

    /// Creates a broadcaster.
    ///
    /// - Parameter replayCount: The number of recent values a new subscriber receives first.
    init(replay replayCount: Int = 1) {
        self.replayCount = replayCount
    }

    /// The number of open subscriptions.
    var subscriberCount: Int {
        lock.withLock { continuations.count }
    }

    /// Opens a subscription.
    ///
    /// - Returns: A stream that yields the recent values, then every later one, and ends when the
    ///   broadcaster finishes.
    func stream() -> AsyncStream<Element> {
        AsyncStream(bufferingPolicy: .bufferingNewest(Self.bufferSize)) { continuation in
            let id = UUID()
            let isOpen = lock.withLock {
                recent.forEach { continuation.yield($0) }
                guard !isFinished else {
                    return false
                }
                continuations[id] = continuation
                return true
            }
            guard isOpen else {
                continuation.finish()
                return
            }
            continuation.onTermination = { [weak self] _ in
                self?.remove(id)
            }
        }
    }

    /// Delivers a value to every subscriber. Ignored after `finish()`.
    func send(_ element: Element) {
        lock.withLock {
            guard !isFinished else {
                return
            }
            recent = Array((recent + [element]).suffix(replayCount))
            continuations.values.forEach { $0.yield(element) }
        }
    }

    /// Ends every subscription. Later subscribers receive the recent values and then the end.
    func finish() {
        let open = lock.withLock {
            isFinished = true
            let open = Array(continuations.values)
            continuations = [:]
            return open
        }
        // Finishing runs the termination handler, which takes the lock, so finish outside it.
        open.forEach { $0.finish() }
    }

    /// Closes one subscription.
    private func remove(_ id: UUID) {
        lock.withLock {
            continuations[id] = nil
        }
    }
}
