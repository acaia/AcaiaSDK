package co.acaia.sdk

import co.acaia.sdk.protocol.Bytes
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

/**
 * Loads the shared test vectors in `protocol/vectors`.
 *
 * The files are described in `protocol/vectors/README.md`. The Gradle test task passes their
 * directory in the system property `acaia.vectors.dir`.
 */
object Vectors {
    /** The schema version this loader understands. */
    private const val SUPPORTED_SCHEMA = 1

    /** The system property that holds the vector directory. */
    private const val DIRECTORY_PROPERTY = "acaia.vectors.dir"

    /** The `protocol/vectors` directory. */
    private val directory: File
        get() {
            val path = checkNotNull(System.getProperty(DIRECTORY_PROPERTY)) {
                "the system property $DIRECTORY_PROPERTY is not set; run the tests with Gradle"
            }
            return File(path)
        }

    /**
     * Loads the cases of one vector file.
     *
     * @param name The file name, for example `checksum.json`.
     * @return The cases in file order.
     */
    fun load(name: String): List<JSONObject> {
        val file = File(directory, name)
        check(file.isFile) { "vector file not found: ${file.path}" }
        val root = JSONObject(file.readText())
        val schema = root.getInt("schema")
        check(schema == SUPPORTED_SCHEMA) { "unsupported schema $schema in $name" }
        val cases = root.getJSONArray("cases")
        return (0 until cases.length()).map(cases::getJSONObject)
    }

    /**
     * Parses a byte string such as `EF DD 00` into bytes.
     *
     * @param hex Two-digit hexadecimal bytes separated by single spaces. May be empty.
     */
    fun bytes(hex: String): Bytes = hex.split(" ").filter(String::isNotEmpty).map { token ->
        require(token.length == 2) { "invalid hex token: $token" }
        token.toInt(16)
    }

    /** The strings of a JSON array. */
    fun strings(array: JSONArray): List<String> = (0 until array.length()).map(array::getString)

    /** The objects of a JSON array. */
    fun objects(array: JSONArray): List<JSONObject> = (0 until array.length()).map(array::getJSONObject)
}

/** The string at [key], or `null` when the key is absent or holds `null`. */
fun JSONObject.stringOrNull(key: String): String? = if (isNull(key)) null else getString(key)

/** The integer at [key], or `null` when the key is absent or holds `null`. */
fun JSONObject.intOrNull(key: String): Int? = if (isNull(key)) null else getInt(key)
