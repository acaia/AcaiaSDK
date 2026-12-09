package co.acaia.sdk

import co.acaia.sdk.protocol.Frame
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
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** The parts of the session that differ between scale models: units, decimal places, and timer messages. */
class SessionCoreModelTest {
    /** A weight item with the value 1234, one decimal place, stable and positive. */
    private val weightFrame = Frame(MessageType.EVENT.raw, listOf(0x08, 0x05, 0xD2, 0x04, 0x00, 0x00, 0x01, 0x00)).bytes

    /** An event message with a timer item of 3 bytes: 0 minutes, 8.5 seconds. */
    private val shortTimerEvent = Frame(MessageType.EVENT.raw, listOf(0x05, 0x07, 0x00, 0x08, 0x05)).bytes

    /** A session for a model that has started at time 0. */
    private fun startedSession(model: ScaleModel): SessionCore = SessionCore(model).also { it.start(0) }

    /** A status message with a battery level of 90 % and the given unit byte. */
    private fun statusFrame(unit: Int): List<Int> = Frame(MessageType.STATUS.raw, listOf(0x03, 0x5A, unit)).bytes

    /** The effects of a status message with a battery level of 90 % and the given unit. */
    private fun statusEffects(unit: WeightUnit?): List<Effect> = listOf(
        Effect.Report(SessionEvent.Battery(90)),
        Effect.Report(SessionEvent.Status(StatusReading(90, unit))),
    )

    /** The reading of [weightFrame] with the given number of decimal places. */
    private fun reading(decimalPlaces: Int): Effect =
        Effect.Report(SessionEvent.Weight(WeightReading(1234, decimalPlaces, isStable = true, isNegative = false)))

    /** A timer message from the scale, with the given action byte. */
    private fun timerMessage(action: Int): List<Int> = Frame(MessageType.TIMER.raw, listOf(0x09, action)).bytes

    /** The timer item of [shortTimerEvent], with a state. */
    private fun shortTimer(state: TimerState?): Effect =
        Effect.Report(SessionEvent.Timer(TimerReading(0, 8, 5, state)))

    /**
     * Cinco and Pyxis send a wrong number of decimal places. The unit of the last status message
     * gives the right one: 2 for grams, 4 for ounces. Before a status message, grams.
     */
    @Test
    fun `weight decimal places follow the status unit`() {
        for (model in listOf(ScaleModel.CINCO, ScaleModel.PYXIS)) {
            val session = startedSession(model)
            assertEquals(model.name, listOf(reading(2)), session.receive(weightFrame, 10))
            assertEquals(model.name, statusEffects(WeightUnit.OUNCES), session.receive(statusFrame(5), 20))
            assertEquals(model.name, listOf(reading(4)), session.receive(weightFrame, 30))
            assertEquals(model.name, statusEffects(WeightUnit.GRAMS), session.receive(statusFrame(2), 40))
            assertEquals(model.name, listOf(reading(2)), session.receive(weightFrame, 50))
        }
    }

    /** Every other model keeps the decimal places of the weight item. */
    @Test
    fun `other models keep the decimal places of the weight item`() {
        for (model in listOf(ScaleModel.PEARL_S, ScaleModel.UMBRA, ScaleModel.ONYX)) {
            val session = startedSession(model)
            session.receive(statusFrame(5), 10)
            assertEquals(model.name, listOf(reading(1)), session.receive(weightFrame, 20))
        }
    }

    /** Cosmo, Pyxis2, and Umbra hold the unit at byte 4 of the status message, not at byte 2. */
    @Test
    fun `status unit is read at byte 4`() {
        for (model in listOf(ScaleModel.COSMO, ScaleModel.PYXIS_2, ScaleModel.UMBRA, ScaleModel.OTHER)) {
            val session = startedSession(model)
            val frame = Frame(MessageType.STATUS.raw, listOf(0x05, 0x5A, 0x02, 0x01, 0x05)).bytes
            assertEquals(model.name, statusEffects(WeightUnit.OUNCES), session.receive(frame, 10))
        }
    }

    /** On Pyxis2 the timer message gives the state, which the timer items then carry. */
    @Test
    fun `pyxis2 timer message sets the timer state`() {
        val session = startedSession(ScaleModel.PYXIS_2)
        assertEquals(listOf(shortTimer(null)), session.receive(shortTimerEvent, 10))
        assertEquals(listOf(shortTimer(TimerState.RUNNING)), session.receive(timerMessage(0x00), 20))
        assertEquals(listOf(shortTimer(TimerState.RUNNING)), session.receive(shortTimerEvent, 30))
        assertEquals(listOf(shortTimer(TimerState.STOPPED)), session.receive(timerMessage(0x02), 40))
        assertEquals(listOf(shortTimer(TimerState.STOPPED)), session.receive(shortTimerEvent, 50))
        assertEquals(
            listOf(Effect.Report(SessionEvent.Timer(TimerReading.ZERO))),
            session.receive(timerMessage(0x01), 60),
        )
    }

    /** Before any timer item, a started or stopped message has no value to report. The next item carries the state. */
    @Test
    fun `pyxis2 timer message before the first timer item`() {
        val session = startedSession(ScaleModel.PYXIS_2)
        assertTrue(session.receive(timerMessage(0x00), 10).isEmpty())
        assertEquals(listOf(shortTimer(TimerState.RUNNING)), session.receive(shortTimerEvent, 20))
    }

    /**
     * The scale sends a timer message for a change made on the scale, so a command from the
     * application makes the state unknown until the scale reports again.
     */
    @Test
    fun `a timer command makes the pyxis2 timer state unknown`() {
        val session = startedSession(ScaleModel.PYXIS_2)
        session.receive(timerMessage(0x00), 10)
        session.timerCommand(TimerAction.STOP)
        assertEquals(listOf(shortTimer(null)), session.receive(shortTimerEvent, 20))
        assertEquals(listOf(shortTimer(TimerState.STOPPED)), session.receive(timerMessage(0x02), 30))
    }

    /** A timer message with an action this SDK does not know changes nothing. */
    @Test
    fun `unknown action in a timer message is ignored`() {
        val session = startedSession(ScaleModel.PYXIS_2)
        session.receive(timerMessage(0x00), 10)
        assertTrue(session.receive(timerMessage(0x7F), 20).isEmpty())
        assertEquals(listOf(shortTimer(TimerState.RUNNING)), session.receive(shortTimerEvent, 30))
    }

    /** Only Pyxis2 sends the timer message. On another model it reports nothing, and still counts as a frame. */
    @Test
    fun `timer message is ignored on other models`() {
        for (model in listOf(ScaleModel.PEARL, ScaleModel.LUNAR, ScaleModel.ONYX, ScaleModel.UMBRA)) {
            val session = startedSession(model)
            session.advance(150)
            assertEquals(model.name, listOf(Effect.Report(SessionEvent.Ready)), session.receive(timerMessage(0x00), 200))
            // The frame resets the liveness check and ends the identify retries.
            assertEquals(model.name, 5_200L, session.nextDeadline)
        }
    }
}
