import Testing

@testable import AcaiaSDK

@Suite("Broadcaster")
struct BroadcasterTests {
    /// Reads every element of a stream that ends.
    private func collect(_ stream: AsyncStream<Int>) async -> [Int] {
        await stream.reduce(into: []) { $0.append($1) }
    }

    /// Every subscriber receives every value sent after it subscribed.
    @Test("Delivers values to every subscriber")
    func deliversToEverySubscriber() async {
        let broadcaster = Broadcaster<Int>()
        let first = broadcaster.stream()
        let second = broadcaster.stream()
        #expect(broadcaster.subscriberCount == 2)
        broadcaster.send(1)
        broadcaster.send(2)
        broadcaster.finish()
        #expect(await collect(first) == [1, 2])
        #expect(await collect(second) == [1, 2])
    }

    /// A new subscriber starts with the latest value.
    @Test("A new subscriber receives the latest value first")
    func replaysLatest() async {
        let broadcaster = Broadcaster<Int>()
        broadcaster.send(1)
        broadcaster.send(2)
        let late = broadcaster.stream()
        broadcaster.send(3)
        broadcaster.finish()
        #expect(await collect(late) == [2, 3])
    }

    /// A broadcaster created to replay several values gives a new subscriber the most recent ones.
    @Test("Replays as many recent values as asked for")
    func replaysSeveral() async {
        let broadcaster = Broadcaster<Int>(replay: 3)
        (1...5).forEach(broadcaster.send)
        let late = broadcaster.stream()
        broadcaster.send(6)
        broadcaster.finish()
        #expect(await collect(late) == [3, 4, 5, 6])
        #expect(await collect(broadcaster.stream()) == [4, 5, 6])
    }

    /// After the end, a subscriber receives the latest value and then the end.
    @Test("Subscribing after finish yields the latest value and ends")
    func subscribeAfterFinish() async {
        let broadcaster = Broadcaster<Int>()
        broadcaster.send(7)
        broadcaster.finish()
        broadcaster.send(8)
        #expect(await collect(broadcaster.stream()) == [7])
        #expect(broadcaster.subscriberCount == 0)
    }

    /// A subscriber that stops reading is removed.
    @Test("A cancelled subscriber is removed")
    func cancelledSubscriberIsRemoved() async {
        let broadcaster = Broadcaster<Int>()
        let reader = Task {
            for await _ in broadcaster.stream() {}
        }
        #expect(await eventually { broadcaster.subscriberCount == 1 })
        reader.cancel()
        await reader.value
        #expect(broadcaster.subscriberCount == 0)
    }

    /// A subscriber that does not read keeps only the newest values.
    @Test("A slow subscriber keeps the newest values")
    func slowSubscriberKeepsNewest() async {
        let broadcaster = Broadcaster<Int>()
        let slow = broadcaster.stream()
        let count = Broadcaster<Int>.bufferSize + 10
        (1...count).forEach(broadcaster.send)
        broadcaster.finish()
        let received = await collect(slow)
        #expect(received.count == Broadcaster<Int>.bufferSize)
        #expect(received.last == count)
    }
}
