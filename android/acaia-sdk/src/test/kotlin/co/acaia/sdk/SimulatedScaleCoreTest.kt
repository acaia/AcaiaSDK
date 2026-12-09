package co.acaia.sdk

import co.acaia.sdk.protocol.Bytes
import co.acaia.sdk.protocol.Command
import co.acaia.sdk.protocol.EventItem
import co.acaia.sdk.protocol.EventMessage
import co.acaia.sdk.protocol.Frame
import co.acaia.sdk.protocol.FrameAssembler
import co.acaia.sdk.protocol.MessageType
import co.acaia.sdk.protocol.StatusMessage
import co.acaia.sdk.protocol.TimerAction
import co.acaia.sdk.protocol.TimerItemLength
import co.acaia.sdk.protocol.TimerReading
import co.acaia.sdk.protocol.TimerState
import co.acaia.sdk.protocol.WeightReading
import co.acaia.sdk.simulator.SimulatedPour
import co.acaia.sdk.simulator.SimulatedScaleCore
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.math.BigDecimal

/** Decodes what a simulated scale sends, the way an application would. */
internal class SimulatedScaleObserver {
    /** The weights received so far. */
    val weights = mutableListOf<WeightReading>()

    /** The timer readings received so far. */
    val timers = mutableListOf<TimerReading>()

    /** The battery levels received so far. */
    val batteries = mutableListOf<Int>()

    /** Finds frames in the notifications. */
    private var assembler = FrameAssembler()

    /** Decodes the notifications of one step. */
    fun observe(notifications: List<Bytes>) {
        for (bytes in notifications) {
            val step = assembler.feeding(bytes)
            assembler = step.assembler
            step.outputs.filterIsInstance<FrameAssembler.Output.Valid>().forEach { record(it.frame) }
        }
    }

    /** Records the content of one frame. */
    private fun record(frame: Frame) {
        if (frame.type == MessageType.STATUS.raw) {
            StatusMessage.batteryPercent(frame.payload)?.let(batteries::add)
            return
        }
        for (item in EventMessage.items(frame.payload, TimerItemLength.WITH_STATE)) {
            when (item) {
                is EventItem.Weight -> weights += item.reading
                is EventItem.Timer -> timers += item.reading
                is EventItem.Battery -> batteries += item.percent
            }
        }
    }
}

class SimulatedScaleCoreTest {
    /** A simulated scale that received the identify command at time 0. */
    private fun identifiedScale(): SimulatedScaleCore =
        SimulatedScaleCore().also { it.receive(Command.Identify.frame.bytes, 0) }

    /** Runs a scale from one time to another in steps of 10 ms and decodes what it sends. */
    private fun run(scale: SimulatedScaleCore, start: Long, end: Long): SimulatedScaleObserver {
        val observer = SimulatedScaleObserver()
        for (time in start..end step 10) {
            observer.observe(scale.advance(time))
        }
        return observer
    }

    /** The bytes of a timer command. */
    private fun timer(action: TimerAction): Bytes = Command.Timer(action).frame.bytes

    /** The scale sends nothing until it has received the identify command. */
    @Test
    fun `silent before identify`() {
        val scale = SimulatedScaleCore()
        scale.receive(Command.Heartbeat.frame.bytes, 0)
        assertTrue(scale.advance(5_000).isEmpty())
        assertEquals(listOf(Command.Heartbeat), scale.receivedCommands)
    }

    /** After identify the scale sends an event every 100 ms and a status every second. */
    @Test
    fun `sends events every 100 ms and status every second`() {
        val observed = run(identifiedScale(), 0, 3_000)
        assertEquals(30, observed.weights.size)
        assertEquals(30, observed.timers.size)
        assertEquals(listOf(87, 87, 87), observed.batteries)
    }

    /** A status request is answered with a status message at once, not at the next full second. */
    @Test
    fun `status request is answered at once`() {
        val scale = identifiedScale()
        assertEquals(listOf(87), run(scale, 0, 150).batteries)
        scale.receive(Command.StatusRequest.frame.bytes, 400)
        assertEquals(listOf(87), run(scale, 400, 400).batteries)
        assertEquals(0, scale.unrecognisedWriteCount)
    }

    /** The weight follows the load, and is marked as changing only while it changes. */
    @Test
    fun `weight follows the load`() {
        val scale = identifiedScale()
        scale.setLoad(263)
        val observed = run(scale, 0, 300)
        assertEquals(List(3) { BigDecimal("26.3") }, observed.weights.map { it.value })
        assertEquals(listOf(true, true, true), observed.weights.map { it.isStable })
        scale.setLoad(300)
        val changed = run(scale, 310, 500)
        assertEquals(listOf(false, true), changed.weights.map { it.isStable })
        assertTrue(changed.weights.all { it.unit == WeightUnit.GRAMS })
    }

    /** Tare sets the current load as zero. A lighter load then reads negative. */
    @Test
    fun `tare zeroes the weight`() {
        val scale = identifiedScale()
        scale.setLoad(1_500)
        scale.receive(Command.Tare.frame.bytes, 10)
        assertEquals(listOf(0), run(scale, 10, 100).weights.map { it.value.signum() })
        scale.setLoad(1_000)
        val lighter = run(scale, 110, 200).weights
        assertEquals(listOf(BigDecimal("-50.0")), lighter.map { it.value })
        assertEquals(listOf(true), lighter.map { it.isNegative })
    }

    /** The timer follows section 5.5 of the protocol for Onyx. */
    @Test
    fun `timer follows the onyx rules`() {
        val scale = identifiedScale()
        assertEquals(TimerReading(0, 0, 0, TimerState.READY), run(scale, 0, 100).timers.last())

        scale.receive(timer(TimerAction.START), 100)
        scale.receive(timer(TimerAction.START), 1_000) // No effect while running.
        assertEquals(TimerReading(0, 2, 5, TimerState.RUNNING), run(scale, 110, 2_600).timers.last())

        scale.receive(timer(TimerAction.STOP), 2_700)
        scale.receive(timer(TimerAction.START), 3_000) // Ignored while stopped.
        assertEquals(TimerReading(0, 2, 6, TimerState.STOPPED), run(scale, 2_710, 5_000).timers.last())

        scale.receive(timer(TimerAction.RESET), 5_000)
        assertEquals(TimerReading(0, 0, 0, TimerState.READY), run(scale, 5_010, 5_100).timers.last())
    }

    /** A long-running timer reports minutes and seconds. */
    @Test
    fun `timer reports minutes`() {
        val scale = identifiedScale()
        scale.receive(timer(TimerAction.START), 0)
        assertEquals(TimerReading(2, 5, 4, TimerState.RUNNING), run(scale, 125_000, 125_400).timers.last())
    }

    /** A write that is not a whole known command frame is counted and otherwise ignored. */
    @Test
    fun `unrecognised writes are counted`() {
        val scale = SimulatedScaleCore()
        scale.receive(listOf(0xEF, 0xDD, 0x0A, 0x00), 0)
        scale.receive(Command.Tare.frame.bytes.dropLast(1), 0)
        assertEquals(2, scale.unrecognisedWriteCount)
        assertTrue(scale.receivedCommands.isEmpty())
        assertTrue(scale.advance(1_000).isEmpty())
    }

    /** After a long pause the scale sends at most one second of missed events. */
    @Test
    fun `missed events are bounded`() {
        val scale = identifiedScale()
        assertEquals(12, scale.advance(60_000).size)
        assertTrue(scale.advance(60_050).isEmpty())
        assertEquals(1, scale.advance(60_100).size)
    }

    /** The simulated pour is empty, then rises, then holds, and repeats. */
    @Test
    fun `simulated pour rises and holds`() {
        val cases = listOf(
            -5L to 0, 0L to 0, 2_000L to 0, 7_000L to 900, 12_000L to 1_800, 19_999L to 1_800, 20_000L to 0, 27_000L to 900,
        )
        for ((elapsed, expected) in cases) {
            assertEquals("$elapsed ms", expected, SimulatedPour.load(elapsed))
        }
    }

    /** The encoders used by the simulator produce payloads the decoders read back. */
    @Test
    fun `encoded payloads decode to the same items`() {
        val items = listOf(
            EventItem.Weight(WeightReading(123_456, 2, isStable = false, isNegative = true)),
            EventItem.Battery(42),
            EventItem.Timer(TimerReading(3, 59, 9, TimerState.STOPPED)),
        )
        assertEquals(items, EventMessage.items(EventMessage.payload(items), TimerItemLength.WITH_STATE))
        val shortTimer = listOf(EventItem.Timer(TimerReading(1, 2, 3, null)))
        assertEquals(shortTimer, EventMessage.items(EventMessage.payload(shortTimer), TimerItemLength.WITHOUT_STATE))
        assertEquals(87, StatusMessage.batteryPercent(StatusMessage.payload(87)))
    }

    /** The weight interval changes how often the simulated scale sends event messages. */
    @Test
    fun `weight interval changes the event rate`() {
        val scale = SimulatedScaleCore()
        val request = Command.Intervals(weight = 5, battery = 2, timer = 2)
        scale.receive(Command.Identify.frame.bytes, 0)
        scale.receive(request.frame.bytes, 0)
        val isEvent = { bytes: Bytes -> bytes[Frame.HEADER.size] == MessageType.EVENT.raw }
        val counts = (500L..2_000L step 500).map { time -> scale.advance(time).count(isEvent) }
        assertEquals(listOf(1, 1, 1, 1), counts)
        assertEquals(0, scale.unrecognisedWriteCount)
        assertEquals(request, scale.receivedCommands.last())
    }

    /** A timer command is recognised with any value of its counter. */
    @Test
    fun `timer command with a counter is recognised`() {
        val scale = SimulatedScaleCore()
        scale.receive(Command.Timer(TimerAction.START, counter = 7).frame.bytes, 0)
        assertEquals(0, scale.unrecognisedWriteCount)
        assertEquals(listOf(Command.Timer(TimerAction.START, counter = 7)), scale.receivedCommands)
    }
}
