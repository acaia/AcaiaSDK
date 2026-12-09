package co.acaia.sdk.protocol

/** Decodes event messages (message type `0C`). See section 6.1 of the Acaia Open Protocol. */
internal object EventMessage {
    /**
     * The item ids this SDK understands.
     *
     * @property raw The id byte.
     */
    private enum class ItemId(val raw: Int) {
        /** A weight item. */
        WEIGHT(0x05),

        /** A battery item. */
        BATTERY(0x06),

        /** A timer item. */
        TIMER(0x07),

        /** A key item. It carries nothing this SDK reports, and other items can follow it. */
        KEY(0x08),

        /** An acknowledgement item. It carries nothing this SDK reports, and other items can follow it. */
        ACKNOWLEDGEMENT(0x0B),
        ;

        companion object {
            /** The id with an id byte, or `null` when the byte is not one of them. */
            fun of(raw: Int): ItemId? = entries.firstOrNull { it.raw == raw }
        }
    }

    /** The length of the data of a weight item. */
    private const val WEIGHT_LENGTH = 6

    /** The number of bytes of the unsigned little-endian value of a weight item. */
    private const val WEIGHT_VALUE_LENGTH = 4

    /** The index of the decimal-places byte of a weight item. */
    private const val WEIGHT_DECIMAL_PLACES = 4

    /** The index of the flags byte of a weight item. */
    private const val WEIGHT_FLAGS = 5

    /** The flag bit that is set while the weight is still changing. */
    private const val CHANGING_FLAG = 0x01

    /** The flag bit that is set when the weight is negative. */
    private const val NEGATIVE_FLAG = 0x02

    /** The index of the minutes byte of a timer item. */
    private const val TIMER_MINUTES = 0

    /** The index of the seconds byte of a timer item. */
    private const val TIMER_SECONDS = 1

    /** The index of the tenths byte of a timer item. */
    private const val TIMER_TENTHS = 2

    /** The index of the state byte of a timer item, present only in its longer form. */
    private const val TIMER_STATE = 3

    /** The data length of the battery item. */
    private const val BATTERY_LENGTH = 1

    /** The data length of the key item. */
    private const val KEY_LENGTH = 1

    /** The data length of the acknowledgement item. */
    private const val ACKNOWLEDGEMENT_LENGTH = 2

    /** The number of bits in one byte. */
    private const val BITS_PER_BYTE = 8

    /** The largest value of the length byte. */
    private const val MAX_LENGTH_BYTE = 255

    /**
     * Reads the items of an event message.
     *
     * Key and acknowledgement items are passed over, because the items after them can hold a
     * weight or a timer value. Reading stops at the first item whose id is not understood, whose
     * data is incomplete, or whose content is not valid. The items before it are returned.
     *
     * @param payload The payload of the message, beginning with its length byte.
     * @param timerLength The length of the timer item for the connected scale model.
     * @return The items in the order they appear.
     */
    fun items(payload: Bytes, timerLength: TimerItemLength): List<EventItem> {
        val length = payload.firstOrNull() ?: return emptyList()
        var remaining = payload.take(length).drop(1)
        val items = mutableListOf<EventItem>()
        while (true) {
            val id = remaining.firstOrNull()?.let(ItemId::of) ?: break
            val size = dataLength(id, timerLength)
            val data = remaining.drop(1).take(size)
            if (data.size != size) {
                break
            }
            val readings = readings(id, data) ?: break
            items += readings
            remaining = remaining.drop(1 + size)
        }
        return items
    }

    /**
     * Encodes items as the payload of an event message, including the leading length byte.
     *
     * The SDK never sends this payload to a scale. The simulated scale uses it to produce the
     * messages a real scale sends.
     *
     * @param items The items, in order. Reserved flag bits are written as zero.
     * @return The payload. The length byte saturates at 255.
     */
    fun payload(items: List<EventItem>): Bytes {
        val body = items.flatMap(::bytes)
        return listOf((body.size + 1).coerceAtMost(MAX_LENGTH_BYTE)) + body
    }

    /** Encodes one item as its id byte followed by its data. */
    private fun bytes(item: EventItem): Bytes = when (item) {
        is EventItem.Weight -> {
            val reading = item.reading
            val value = (0 until WEIGHT_VALUE_LENGTH).map { ((reading.rawValue shr (BITS_PER_BYTE * it)) and 0xFF).toInt() }
            val flags = (if (reading.isStable) 0 else CHANGING_FLAG) or (if (reading.isNegative) NEGATIVE_FLAG else 0)
            listOf(ItemId.WEIGHT.raw) + value + listOf(reading.decimalPlaces, flags)
        }
        is EventItem.Battery -> listOf(ItemId.BATTERY.raw, item.percent)
        is EventItem.Timer -> {
            val reading = item.reading
            val state = reading.state?.let { listOf(it.raw) }.orEmpty()
            listOf(ItemId.TIMER.raw, reading.minutes, reading.seconds, reading.tenths) + state
        }
    }

    /** The data length of an item. */
    private fun dataLength(id: ItemId, timerLength: TimerItemLength): Int = when (id) {
        ItemId.WEIGHT -> WEIGHT_LENGTH
        ItemId.BATTERY -> BATTERY_LENGTH
        ItemId.TIMER -> timerLength.length
        ItemId.KEY -> KEY_LENGTH
        ItemId.ACKNOWLEDGEMENT -> ACKNOWLEDGEMENT_LENGTH
    }

    /**
     * Decodes one item from data of the correct length.
     *
     * @return What the item reports, which is nothing for a key or an acknowledgement item, or
     *   `null` if the content of the item is not valid.
     */
    private fun readings(id: ItemId, data: Bytes): List<EventItem>? = when (id) {
        ItemId.WEIGHT -> weight(data)?.let { listOf(EventItem.Weight(it)) }
        ItemId.BATTERY -> listOf(EventItem.Battery(data[0]))
        ItemId.TIMER -> listOf(
            EventItem.Timer(
                TimerReading(
                    minutes = data[TIMER_MINUTES],
                    seconds = data[TIMER_SECONDS],
                    tenths = data[TIMER_TENTHS],
                    state = data.getOrNull(TIMER_STATE)?.let(TimerState::of),
                ),
            ),
        )
        ItemId.KEY, ItemId.ACKNOWLEDGEMENT -> emptyList()
    }

    /** Decodes the data of a weight item, or returns `null` if it has too many decimal places. */
    private fun weight(data: Bytes): WeightReading? {
        val decimalPlaces = data[WEIGHT_DECIMAL_PLACES]
        if (decimalPlaces > WeightReading.MAX_DECIMAL_PLACES) {
            return null
        }
        val rawValue = data.take(WEIGHT_VALUE_LENGTH).foldRight(0L) { byte, value -> (value shl BITS_PER_BYTE) or byte.toLong() }
        val flags = data[WEIGHT_FLAGS]
        return WeightReading(
            rawValue = rawValue,
            decimalPlaces = decimalPlaces,
            isStable = (flags and CHANGING_FLAG) == 0,
            isNegative = (flags and NEGATIVE_FLAG) != 0,
        )
    }
}
