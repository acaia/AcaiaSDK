package co.acaia.sdk

import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.Frame
import co.acaia.sdk.protocol.FrameAssembler
import co.acaia.sdk.protocol.MessageType
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.protocol.StatusReading
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading
import co.acaia.sdk.session.SessionCore
import co.acaia.sdk.session.SessionCore.Effect
import co.acaia.sdk.session.SessionEvent
import co.acaia.sdk.session.SessionTiming
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Frames a scale sends, built from payloads in the shared vectors. */
object SampleFrames {
    /** An event message with a stable weight of 2.6 g and a timer at zero in the ready state. */
    val event: List<Int> = Frame(
        MessageType.EVENT.raw,
        listOf(0x0D, 0x05, 0x1A, 0x00, 0x00, 0x00, 0x01, 0x0C, 0x07, 0x00, 0x00, 0x00, 0x00),
    ).bytes

    /** A status message with a battery level of 100 %. */
    val status: List<Int> = Frame(MessageType.STATUS.raw, listOf(0x03, 0x64, 0x01)).bytes

    /** The weight item of [event]. */
    internal val weight = WeightReading(26, 1, isStable = true, isNegative = false)

    /** The timer item of [event]. */
    internal val timer = TimerReading(0, 0, 0, TimerState.READY)
}

class SessionCoreTest {
    /** A session that has started at time 0. */
    private fun startedSession(model: ScaleModel = ScaleModel.ONYX): SessionCore =
        SessionCore(model).also { it.start(0) }

    /** A session with a scale that gets the heartbeat, started at time 0. */
    private fun heartbeatSession(timing: SessionTiming = SessionTiming.STANDARD): SessionCore =
        SessionCore(ScaleModel.PEARL_OR_LUNAR, sendsHeartbeat = true, timing = timing).also { it.start(0) }

    /** Shorthand for a command effect. */
    private fun send(command: Command): Effect = Effect.Send(command)

    /** Shorthand for an event effect. */
    private fun report(event: SessionEvent): Effect = Effect.Report(event)

    /** The connection sequence begins with the identify command. */
    @Test
    fun `start sends identify`() {
        val session = SessionCore(ScaleModel.ONYX)
        assertEquals(listOf(send(Command.Identify)), session.start(0))
        assertTrue(session.start(10).isEmpty())
    }

    /** A scale that needs the heartbeat gets one before the identify command. */
    @Test
    fun `start sends a heartbeat, then identify, to a scale that needs it`() {
        val session = SessionCore(ScaleModel.PEARL_OR_LUNAR, sendsHeartbeat = true)
        assertEquals(listOf(send(Command.Heartbeat), send(Command.Identify)), session.start(0))
        assertTrue(session.start(10).isEmpty())
    }

    /** The notification request follows 150 ms after identify, once. */
    @Test
    fun `notification request is sent after 150 ms`() {
        val session = startedSession()
        assertEquals(150L, session.nextDeadline)
        assertTrue(session.advance(149).isEmpty())
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST)), session.advance(150))
        assertTrue(session.advance(151).isEmpty())
    }

    /**
     * A scale that is not ready when the first identify command arrives gets it again: while no
     * message has arrived, identify and the notification request are repeated every second.
     */
    @Test
    fun `identify is repeated until the scale answers`() {
        val session = startedSession()
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST)), session.advance(150))
        assertTrue(session.advance(999).isEmpty())
        assertEquals(listOf(send(Command.Identify)), session.advance(1_000))
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST)), session.advance(1_150))
        assertEquals(listOf(send(Command.Identify)), session.advance(2_000))
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST)), session.advance(2_150))
        session.receive(SampleFrames.event, 2_500)
        assertTrue(session.advance(3_000).isEmpty())
        assertTrue(session.advance(4_000).isEmpty())
    }

    /** The identify retry and the heartbeat run side by side on a scale that needs both. */
    @Test
    fun `identify is repeated alongside the heartbeat`() {
        val session = heartbeatSession()
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST)), session.advance(150))
        assertEquals(listOf(send(Command.Identify)), session.advance(1_000))
        assertEquals(listOf(send(Command.Identify), send(Command.Heartbeat)), session.advance(2_000))
        session.receive(SampleFrames.event, 2_500)
        assertEquals(
            listOf(send(Command.NOTIFICATION_REQUEST), report(SessionEvent.Ready)),
            session.advance(3_000),
        )
        assertEquals(listOf(send(Command.Heartbeat)), session.advance(4_000))
    }

    /** A scale that answers the first identify command is not sent another. */
    @Test
    fun `identify is sent once to a scale that answers`() {
        val session = startedSession()
        session.advance(150)
        session.receive(SampleFrames.status, 300)
        assertTrue(session.advance(1_000).isEmpty())
        assertEquals(5_300L, session.nextDeadline)
    }

    /** An event message with one 3-byte timer item. */
    private fun timerEvent(minutes: Int, seconds: Int, tenths: Int): List<Int> =
        Frame(MessageType.EVENT.raw, listOf(0x05, 0x07, minutes, seconds, tenths)).bytes

    /** A timer event of the session for a 3-byte timer item. */
    private fun timer(minutes: Int, seconds: Int, tenths: Int): Effect =
        report(SessionEvent.Timer(TimerReading(minutes, seconds, tenths, null)))

    /**
     * Seen on a Pearl: after every reset the scale sends `00 00 02`, whatever value the timer had.
     * The reading is reported as zero until the timer value changes.
     */
    @Test
    fun `tenths left over after a reset are reported as zero`() {
        val session = startedSession(ScaleModel.PEARL)
        assertTrue(session.receive(timerEvent(0, 9, 2), 100).contains(timer(0, 9, 2)))
        session.timerCommand(TimerAction.RESET)
        // The scale has not acted on the command yet.
        assertEquals(listOf(timer(0, 9, 2)), session.receive(timerEvent(0, 9, 2), 200))
        assertEquals(listOf(timer(0, 0, 0)), session.receive(timerEvent(0, 0, 2), 300))
        assertEquals(listOf(timer(0, 0, 0)), session.receive(timerEvent(0, 0, 2), 400))
        session.timerCommand(TimerAction.START)
        assertEquals(listOf(timer(0, 0, 0)), session.receive(timerEvent(0, 0, 2), 500))
        assertEquals(listOf(timer(0, 0, 4)), session.receive(timerEvent(0, 0, 4), 600))
        assertEquals(listOf(timer(0, 0, 2)), session.receive(timerEvent(0, 0, 2), 700))
    }

    /** Without a reset command, a timer in its first second is reported as it is. */
    @Test
    fun `a timer below one second is reported as it is without a reset`() {
        val session = startedSession(ScaleModel.PEARL)
        session.timerCommand(TimerAction.START)
        assertTrue(session.receive(timerEvent(0, 0, 2), 100).contains(timer(0, 0, 2)))
        assertEquals(listOf(timer(0, 0, 2)), session.receive(timerEvent(0, 0, 2), 200))
    }

    /** The notification request of the connection sequence carries the intervals asked for. */
    @Test
    fun `connection sequence asks for the given intervals`() {
        val intervals = EventIntervals(weight = 0.1, timer = 0.2, battery = 20.0)
        val session = SessionCore(ScaleModel.ONYX, intervals = intervals)
        session.start(0)
        assertEquals(listOf(send(Command.Intervals(weight = 1, battery = 2, timer = 2))), session.advance(150))
    }

    /** A heartbeat is sent every 2 seconds while frames keep arriving. */
    @Test
    fun `heartbeat repeats every 2 seconds`() {
        val session = heartbeatSession()
        session.advance(150)
        val sent = (200L..10_000L step 100).flatMap { time ->
            session.receive(SampleFrames.event, time) + session.advance(time)
        }
        assertEquals(5, sent.count { it == send(Command.Heartbeat) })
        assertFalse(sent.contains(report(SessionEvent.Lost)))
    }

    /** A scale that needs no heartbeat never gets one, and stays connected while frames arrive. */
    @Test
    fun `no heartbeat is sent to a scale that needs none`() {
        val session = startedSession()
        session.advance(150)
        val sent = (200L..10_000L step 100).flatMap { time ->
            session.receive(SampleFrames.event, time) + session.advance(time)
        }
        assertFalse(sent.contains(send(Command.Heartbeat)))
        assertFalse(sent.contains(report(SessionEvent.Lost)))
        assertEquals(15_000L, session.nextDeadline)
    }

    /** A heartbeat that is sent late is followed by the next one a full interval later. */
    @Test
    fun `a late heartbeat does not cause a burst`() {
        val session = heartbeatSession()
        session.receive(SampleFrames.event, 4_900)
        assertEquals(
            listOf(send(Command.NOTIFICATION_REQUEST), send(Command.Heartbeat), report(SessionEvent.Ready)),
            session.advance(4_900),
        )
        assertTrue(session.advance(4_901).isEmpty())
        assertEquals(6_900L, session.nextDeadline)
    }

    /** Ready is reported once, when the request has been sent and a frame has arrived. */
    @Test
    fun `ready needs the notification request and a frame`() {
        val session = startedSession()
        session.advance(150)
        assertEquals(
            listOf(
                report(SessionEvent.Ready),
                report(SessionEvent.Weight(SampleFrames.weight)),
                report(SessionEvent.Timer(SampleFrames.timer)),
            ),
            session.receive(SampleFrames.event, 200),
        )
        assertFalse(session.receive(SampleFrames.event, 300).contains(report(SessionEvent.Ready)))
    }

    /** A frame that arrives before the notification request still counts. Onyx sends early. */
    @Test
    fun `a frame before the notification request counts towards ready`() {
        val session = startedSession()
        assertEquals(
            listOf(report(SessionEvent.Weight(SampleFrames.weight)), report(SessionEvent.Timer(SampleFrames.timer))),
            session.receive(SampleFrames.event, 50),
        )
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST), report(SessionEvent.Ready)), session.advance(150))
    }

    /** A model without a timer state byte reports the timer without a state, and the battery from a battery item. */
    @Test
    fun `timer item without a state byte, followed by a battery item`() {
        val session = startedSession(ScaleModel.PEARL_S)
        val frame = Frame(MessageType.EVENT.raw, listOf(0x07, 0x07, 0x01, 0x02, 0x03, 0x06, 0x50)).bytes
        assertEquals(
            listOf(report(SessionEvent.Timer(TimerReading(1, 2, 3, null))), report(SessionEvent.Battery(80))),
            session.receive(frame, 10),
        )
    }

    /** Lost after 5 seconds without a frame; afterwards the session does nothing. */
    @Test
    fun `lost after 5 seconds without a frame`() {
        val session = startedSession()
        session.receive(SampleFrames.event, 1_000)
        assertFalse(session.advance(5_999).contains(report(SessionEvent.Lost)))
        assertEquals(listOf(report(SessionEvent.Lost)), session.advance(6_000))
        assertNull(session.nextDeadline)
        assertTrue(session.advance(7_000).isEmpty())
        assertTrue(session.receive(SampleFrames.event, 7_000).isEmpty())
    }

    /** A frame split over two notifications is decoded when the second part arrives. */
    @Test
    fun `a frame can arrive in parts`() {
        val session = startedSession()
        val split = SampleFrames.event.size / 2
        assertTrue(session.receive(SampleFrames.event.take(split), 10).isEmpty())
        assertEquals(2, session.receive(SampleFrames.event.drop(split), 20).size)
    }

    /** A frame with a wrong checksum is reported and does not keep the connection alive. */
    @Test
    fun `a rejected frame is reported and does not count as data`() {
        val session = startedSession()
        val corrupted = SampleFrames.event.dropLast(1) + 0x00
        assertEquals(
            listOf(report(SessionEvent.FrameRejected(FrameAssembler.Failure.CHECKSUM_MISMATCH))),
            session.receive(corrupted, 4_000),
        )
        assertEquals(listOf(report(SessionEvent.Lost)), session.advance(5_000))
    }

    /** The next deadline is the earliest of the request, the next identify, the heartbeat, and the liveness check. */
    @Test
    fun `next deadline is the earliest pending work`() {
        val session = SessionCore(ScaleModel.PEARL_OR_LUNAR, sendsHeartbeat = true)
        assertNull(session.nextDeadline)
        session.start(1_000)
        assertEquals(1_150L, session.nextDeadline)
        session.advance(1_150)
        assertEquals(2_000L, session.nextDeadline)
        session.receive(SampleFrames.event, 1_500)
        assertEquals(3_000L, session.nextDeadline)
        session.advance(3_000)
        assertEquals(5_000L, session.nextDeadline)
        session.advance(5_000)
        assertEquals(6_500L, session.nextDeadline)
    }

    /** A session that is not active ignores input. */
    @Test
    fun `an idle or closed session produces no effects`() {
        val idle = SessionCore(ScaleModel.ONYX)
        assertTrue(idle.receive(SampleFrames.event, 0).isEmpty())
        assertTrue(idle.advance(10_000).isEmpty())
        val closed = startedSession()
        closed.close()
        assertTrue(closed.receive(SampleFrames.event, 10).isEmpty())
        assertTrue(closed.advance(150).isEmpty())
        assertNull(closed.nextDeadline)
    }

    /** Shorter time constants are honoured. */
    @Test
    fun `timing can be replaced`() {
        val timing = SessionTiming(heartbeatInterval = 40, notificationRequestDelay = 10, livenessTimeout = 100)
        val session = heartbeatSession(timing)
        assertEquals(listOf(send(Command.NOTIFICATION_REQUEST)), session.advance(10))
        assertEquals(listOf(send(Command.Heartbeat)), session.advance(40))
        assertEquals(listOf(report(SessionEvent.Lost)), session.advance(100))
    }

    /** The counter of the timer command goes up by one with each command and wraps around. */
    @Test
    fun `timer commands carry a counter`() {
        val session = startedSession()
        assertEquals(Command.Timer(TimerAction.START, 0), session.timerCommand(TimerAction.START))
        assertEquals(Command.Timer(TimerAction.STOP, 1), session.timerCommand(TimerAction.STOP))
        assertEquals(Command.Timer(TimerAction.RESET, 2), session.timerCommand(TimerAction.RESET))
        repeat(252) { session.timerCommand(TimerAction.START) }
        assertEquals(Command.Timer(TimerAction.START, 255), session.timerCommand(TimerAction.START))
        assertEquals(Command.Timer(TimerAction.START, 0), session.timerCommand(TimerAction.START))
    }

    /** A status message reports the battery level and the status. Onyx reports no unit. */
    @Test
    fun `status message reports the battery level and the status`() {
        val session = startedSession()
        val status = StatusReading(100, null)
        assertEquals(
            listOf(report(SessionEvent.Battery(100)), report(SessionEvent.Status(status))),
            session.receive(SampleFrames.status, 10),
        )
    }
}
