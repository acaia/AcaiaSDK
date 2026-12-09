package co.acaia.sdk

import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.ScaleModel
import co.acaia.sdk.protocol.StatusReading
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading
import co.acaia.sdk.session.SessionCore
import co.acaia.sdk.session.SessionEvent
import co.acaia.sdk.simulator.SimulatedScaleCore
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Test

/**
 * A session and a simulated scale wired together and driven by a virtual clock.
 *
 * Nothing here waits: time is a number that the test moves forward.
 */
internal class VirtualConnection {
    /** The application side. */
    val session = SessionCore(ScaleModel.ONYX)

    /** The scale side. */
    val scale = SimulatedScaleCore()

    /** Every event the session reported, with the time it was reported at. */
    val events = mutableListOf<Pair<Long, SessionEvent>>()

    /** The current virtual time. */
    var now = 0L
        private set

    /** When `false`, notifications from the scale are dropped, as if the scale went out of range. */
    var isInRange = true

    init {
        deliver(session.start(0))
    }

    /** Moves the virtual clock forward, one step at a time. */
    fun run(duration: Long) {
        repeat((duration / STEP).toInt()) {
            now += STEP
            deliver(session.advance(now))
            val notifications = scale.advance(now)
            if (isInRange) {
                notifications.forEach { deliver(session.receive(it, now)) }
            }
        }
    }

    /** Queues a command as the application would, and delivers it to the scale. */
    fun send(command: Command) {
        deliver(listOf(SessionCore.Effect.Send(command)))
    }

    /** Carries out the effects of the session. */
    private fun deliver(effects: List<SessionCore.Effect>) {
        for (effect in effects) {
            when (effect) {
                is SessionCore.Effect.Send -> scale.receive(effect.command.frame.bytes, now)
                is SessionCore.Effect.Report -> events += now to effect.event
            }
        }
    }

    private companion object {
        /** The step of the virtual clock. */
        const val STEP = 10L
    }
}

class SimulationTest {
    /** The events of a connection, without their times. */
    private fun VirtualConnection.eventList(): List<SessionEvent> = events.map { it.second }

    /** The handshake completes, in the order and with the timing the protocol specifies. */
    @Test
    fun `connection sequence completes`() {
        val connection = VirtualConnection()
        connection.run(1_000)
        assertEquals(
            listOf(Command.Identify, Command.NOTIFICATION_REQUEST),
            connection.scale.receivedCommands,
        )
        assertEquals(0, connection.scale.unrecognisedWriteCount)
        assertEquals(150L, connection.events.first { it.second == SessionEvent.Ready }.first)
    }

    /** Over a minute the session keeps the connection alive and decodes every message. */
    @Test
    fun `a minute of data without loss`() {
        val connection = VirtualConnection()
        connection.scale.setLoad(365)
        connection.run(60_000)
        val events = connection.eventList()
        assertFalse(events.contains(SessionEvent.Lost))
        assertEquals(600, events.count { it is SessionEvent.Weight })
        assertEquals(600, events.count { it is SessionEvent.Timer })
        assertEquals(60, events.count { it == SessionEvent.Battery(87) })
        assertFalse(connection.scale.receivedCommands.contains(Command.Heartbeat))
        val expected = WeightReading(365, 1, isStable = true, isNegative = false)
        assertEquals(SessionEvent.Weight(expected), events.last { it is SessionEvent.Weight })
    }

    /** Tare and the timer commands reach the scale and their results come back. */
    @Test
    fun `tare and timer commands take effect`() {
        val connection = VirtualConnection()
        connection.scale.setLoad(500)
        connection.run(500)
        connection.send(Command.Tare)
        connection.send(Command.Timer(TimerAction.START))
        connection.run(3_000)
        connection.send(Command.Timer(TimerAction.STOP))
        connection.run(1_000)

        val events = connection.eventList()
        assertEquals(
            SessionEvent.Weight(WeightReading(0, 1, isStable = true, isNegative = false)),
            events.last { it is SessionEvent.Weight },
        )
        assertEquals(
            SessionEvent.Timer(TimerReading(0, 3, 0, TimerState.STOPPED)),
            events.last { it is SessionEvent.Timer },
        )
    }

    /** A status request reaches the scale, and the status it answers with is reported. */
    @Test
    fun `status request is answered`() {
        val connection = VirtualConnection()
        connection.run(500)
        connection.send(Command.StatusRequest)
        connection.run(100)
        val status = SessionEvent.Status(StatusReading(87, null))
        assertEquals(listOf(100L, 510L), connection.events.filter { it.second == status }.map { it.first })
        assertEquals(Command.StatusRequest, connection.scale.receivedCommands.last())
    }

    /** When the scale goes silent, the session reports the loss 5 seconds after the last frame. */
    @Test
    fun `silence is detected after 5 seconds`() {
        val connection = VirtualConnection()
        connection.run(2_000)
        connection.isInRange = false
        connection.run(10_000)
        assertEquals(7_000L, connection.events.first { it.second == SessionEvent.Lost }.first)
        assertEquals(SessionEvent.Lost, connection.events.last().second)
    }
}
