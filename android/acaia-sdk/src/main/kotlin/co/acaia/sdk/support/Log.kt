package co.acaia.sdk.support

/**
 * Writes the SDK's log messages to the Android log.
 *
 * On a plain JVM, as in unit tests, there is no Android log, and the messages are dropped.
 *
 * @property tag The tag shown with each message.
 */
internal class SdkLog(private val tag: String) {
    /** Records a normal operation. */
    fun info(message: String) {
        if (isAndroid) {
            android.util.Log.i(tag, message)
        }
    }

    /** Records a failure, with the exception that caused it, if any. */
    fun error(message: String, cause: Throwable? = null) {
        if (isAndroid) {
            android.util.Log.e(tag, message, cause)
        }
    }

    private companion object {
        /** The vendor the Android runtime reports for itself. */
        private const val ANDROID_VENDOR = "The Android Project"

        /** Whether the code runs on Android, where `android.util.Log` works. */
        val isAndroid: Boolean = System.getProperty("java.vendor") == ANDROID_VENDOR
    }
}

/** The logs of the SDK. */
internal object Log {
    /** Scanning and connecting. */
    val central: SdkLog = SdkLog("AcaiaSDK.central")

    /** One connection to a scale. */
    val session: SdkLog = SdkLog("AcaiaSDK.session")

    /** The Bluetooth transport. */
    val bluetooth: SdkLog = SdkLog("AcaiaSDK.bluetooth")
}
