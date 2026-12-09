// The plugins of the modules, declared once with their versions. The Kotlin Android plugin is not
// applied anywhere: the Android Gradle plugin compiles Kotlin itself. Declaring it here puts the
// Kotlin compiler of this version on the build classpath.
plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.android.library) apply false
    alias(libs.plugins.kotlin.android) apply false
    alias(libs.plugins.kotlin.compose) apply false
}
