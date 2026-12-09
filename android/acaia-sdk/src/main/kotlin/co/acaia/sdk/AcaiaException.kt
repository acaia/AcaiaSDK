package co.acaia.sdk

/**
 * An error reported by the SDK. Its message is a short description in English.
 *
 * Two errors are equal when they are of the same kind and, for [BluetoothUnavailable], have the
 * same [BluetoothUnavailable.issue].
 */
public sealed class AcaiaException(message: String) : Exception(message) {
    /** Why Bluetooth cannot be used. */
    public enum class BluetoothIssue {
        /** Bluetooth is switched off. */
        POWERED_OFF,

        /** The application is not allowed to use Bluetooth. */
        UNAUTHORIZED,

        /** The device does not support Bluetooth Low Energy. */
        UNSUPPORTED,

        /**
         * Location services are switched off. Before Android 12, a scan finds no device while they
         * are off.
         */
        LOCATION_OFF,
    }

    /**
     * Bluetooth cannot be used.
     *
     * @property issue Why.
     */
    public class BluetoothUnavailable(public val issue: BluetoothIssue) : AcaiaException(describe(issue)) {
        override fun equals(other: Any?): Boolean = other is BluetoothUnavailable && other.issue == issue

        override fun hashCode(): Int = issue.hashCode()
    }

    /** The scale is not known. Connect to a scale that the current scan reported. */
    public class ScaleNotFound : AcaiaException("The scale was not found. Scan again.")

    /** The connection could not be established. */
    public class ConnectionFailed : AcaiaException("The connection could not be established.")

    /** The scale did not accept the connection in time. */
    public class ConnectionTimedOut : AcaiaException("The scale did not respond in time.")

    /** The device does not offer the service this SDK uses. */
    public class ServiceNotFound : AcaiaException("The device is not a supported scale.")

    /** The link dropped, or the scale stopped sending data. */
    public class ConnectionLost : AcaiaException("The connection to the scale was lost.")

    /** The scale is no longer connected. */
    public class NotConnected : AcaiaException("The scale is not connected.")

    override fun equals(other: Any?): Boolean = other != null && other::class == this::class

    override fun hashCode(): Int = this::class.hashCode()

    override fun toString(): String = "${this::class.simpleName}: $message"

    private companion object {
        /** The message for a Bluetooth issue. */
        fun describe(issue: BluetoothIssue): String = when (issue) {
            BluetoothIssue.POWERED_OFF -> "Bluetooth is switched off."
            BluetoothIssue.UNAUTHORIZED -> "This app is not allowed to use Bluetooth."
            BluetoothIssue.UNSUPPORTED -> "This device does not support Bluetooth Low Energy."
            BluetoothIssue.LOCATION_OFF -> "Location services are switched off. Scanning needs them on this device."
        }
    }
}
