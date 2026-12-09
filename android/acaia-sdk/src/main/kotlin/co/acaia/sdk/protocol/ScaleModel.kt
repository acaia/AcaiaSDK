package co.acaia.sdk.protocol

/**
 * A scale model the SDK supports. See section 7 of the Acaia Open Protocol.
 *
 * @property id The name of the model in the shared test vectors.
 * @property namePrefixes The prefixes of the Bluetooth names this model advertises, in uppercase.
 *   Some prefixes begin with another one: `PEARLS` with `PEARL`, and `ACAIAS-P` with `ACAIAS`. The
 *   longest matching prefix identifies the model.
 */
internal enum class ScaleModel(val id: String, val namePrefixes: List<String>) {
    /** Cinco. */
    CINCO("cinco", listOf("CINCO")),

    /** Cosmo. */
    COSMO("cosmo", listOf("COSMO")),

    /** Lunar. */
    LUNAR("lunar", listOf("LUNAR-", "ACAIAL")),

    /** Onyx. */
    ONYX("onyx", listOf("ACAIAM-O")),

    /** A scale of the same family as Umbra whose name does not give its model. */
    OTHER("other", listOf("ACAIAS")),

    /** Pearl. */
    PEARL("pearl", listOf("PEARL", "ACAIAP")),

    /** A Pearl or a Lunar. The name does not say which. */
    PEARL_OR_LUNAR("pearl_or_lunar", listOf("INFOS", "PROCHBT")),

    /** Pearl S. */
    PEARL_S("pearl_s", listOf("PEARLS")),

    /** Pyxis. */
    PYXIS("pyxis", listOf("PYXIS")),

    /** Pyxis2. */
    PYXIS_2("pyxis_2", listOf("ACAIAS-P")),

    /** Umbra and Umbra Duo. */
    UMBRA("umbra", listOf("UMBRA")),
    ;

    /** The length of the timer item this model sends. */
    val timerItemLength: TimerItemLength
        get() = if (this == ONYX) TimerItemLength.WITH_STATE else TimerItemLength.WITHOUT_STATE

    /**
     * Whether this model sends a timer message when its timer changes on the scale itself. See
     * section 6.8 of the Acaia Open Protocol.
     */
    val sendsTimerMessages: Boolean get() = this == PYXIS_2

    /**
     * Whether this model has a timer. Umbra and Umbra Duo have none and must not receive timer
     * commands. A scale whose name does not give its model is treated as Umbra. See sections 5.5
     * and 7 of the Acaia Open Protocol.
     */
    val hasTimer: Boolean get() = this != UMBRA && this != OTHER

    /**
     * Whether the decimal places of a weight come from the unit in the status message instead of
     * the weight item. See section 6.7 of the Acaia Open Protocol.
     */
    val readsDecimalPlacesFromStatus: Boolean get() = this == CINCO || this == PYXIS

    /**
     * The index of the byte of the status message that holds the unit, or `null` when the model
     * does not report the unit there. See section 6.5 of the Acaia Open Protocol.
     */
    val statusUnitIndex: Int?
        get() = when (this) {
            ONYX -> null
            COSMO, OTHER, PYXIS_2, UMBRA -> UMBRA_FAMILY_STATUS_UNIT_INDEX
            CINCO, LUNAR, PEARL, PEARL_OR_LUNAR, PEARL_S, PYXIS -> STANDARD_STATUS_UNIT_INDEX
        }

    internal companion object {
        /** The index of the unit byte in the status message of most models. */
        private const val STANDARD_STATUS_UNIT_INDEX = 2

        /** The index of the unit byte in the status message of Cosmo, Pyxis2, and Umbra. */
        private const val UMBRA_FAMILY_STATUS_UNIT_INDEX = 4

        /** The difference between an ASCII lowercase letter and its uppercase form. */
        private const val ASCII_CASE_OFFSET = 0x20

        /**
         * Identifies a model from an advertised Bluetooth name.
         *
         * The name must begin with one of the model's prefixes. The case of ASCII letters is
         * ignored, and the name is not trimmed. When more than one prefix matches, the longest
         * one wins.
         *
         * @param advertisedName The local name from the scale's advertisement.
         * @return The model, or `null` when the name is not the name of a supported model.
         */
        fun fromAdvertisedName(advertisedName: String): ScaleModel? = match(advertisedName)?.first

        /**
         * The name prefix of the scales that get the heartbeat command: the original Pearl, and a
         * Lunar that advertises the same prefix.
         */
        private const val HEARTBEAT_NAME_PREFIX = "PROCHBT"

        /**
         * Whether a scale gets the heartbeat command. See section 5.1 of the Acaia Open Protocol.
         *
         * Only the original Pearl needs it. A Lunar can advertise the same prefix and gets it too,
         * because the name does not tell the two apart. The name decides, not the model: the prefix
         * identifies the same model as a prefix whose scales get no heartbeat.
         *
         * @param advertisedName The local name from the scale's advertisement.
         * @return `true` when the name is that of a supported scale and begins with `PROCHBT`.
         */
        fun needsHeartbeat(advertisedName: String): Boolean =
            match(advertisedName)?.second == HEARTBEAT_NAME_PREFIX

        /**
         * Finds the longest prefix that begins a name, and its model.
         *
         * @param advertisedName The local name from the scale's advertisement.
         * @return The model and the prefix, or `null` when no prefix matches.
         */
        private fun match(advertisedName: String): Pair<ScaleModel, String>? {
            val name = utf8(advertisedName).map(::asciiUppercased)
            return entries
                .flatMap { model -> model.namePrefixes.map { model to it } }
                .filter { (_, prefix) -> startsWith(name, utf8(prefix)) }
                .maxByOrNull { (_, prefix) -> utf8(prefix).size }
        }

        /** The UTF-8 bytes of a string. */
        private fun utf8(text: String): Bytes = text.toByteArray(Charsets.UTF_8).toBytes()

        /** Whether [name] begins with [prefix], byte for byte. */
        private fun startsWith(name: Bytes, prefix: Bytes): Boolean =
            name.size >= prefix.size && name.subList(0, prefix.size) == prefix

        /**
         * Converts an ASCII lowercase letter to uppercase and returns every other byte unchanged.
         *
         * Comparing bytes keeps the match independent of locale and of how Unicode groups
         * characters.
         */
        private fun asciiUppercased(byte: Int): Int =
            if (byte in 'a'.code..'z'.code) byte - ASCII_CASE_OFFSET else byte
    }
}
