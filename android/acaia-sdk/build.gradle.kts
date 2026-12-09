plugins {
    alias(libs.plugins.android.library)
    `maven-publish`
}

group = "co.acaia"
version = "1.0.0"

android {
    namespace = "co.acaia.sdk"
    compileSdk = 36

    defaultConfig {
        minSdk = 26
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    // The release variant is the one that is published, with the sources and the API documentation
    // that Maven Central requires.
    publishing {
        singleVariant("release") {
            withSourcesJar()
            withJavadocJar()
        }
    }

    testOptions {
        unitTests.all { test ->
            // The shared test vectors live in the protocol directory at the repository root.
            test.systemProperty(
                "acaia.vectors.dir",
                rootProject.layout.projectDirectory.dir("../protocol/vectors").asFile.absolutePath,
            )
        }
    }
}

kotlin {
    explicitApi()
}

dependencies {
    api(libs.kotlinx.coroutines.core)
    implementation(libs.kotlinx.coroutines.android)

    testImplementation(libs.junit)
    testImplementation(libs.kotlin.test.junit)
    testImplementation(libs.kotlinx.coroutines.test)
    testImplementation(libs.org.json)
}

// Publishing writes the files of the release to a directory in Maven repository layout. Signed
// and packed into one archive, they are the bundle that Maven Central takes.
publishing {
    publications {
        register<MavenPublication>("release") {
            afterEvaluate { from(components["release"]) }
            pom {
                name = "Acaia SDK for Android"
                description = "Connects to Acaia scales over Bluetooth Low Energy: weight, tare, timer, and battery."
                url = "https://github.com/acaia/AcaiaSDK"
                licenses {
                    license {
                        name = "Apache License, Version 2.0"
                        url = "https://www.apache.org/licenses/LICENSE-2.0.txt"
                    }
                }
                developers {
                    developer {
                        name = "Acaia Corp."
                        organization = "Acaia Corp."
                        organizationUrl = "https://acaia.co"
                    }
                }
                scm {
                    connection = "scm:git:https://github.com/acaia/AcaiaSDK.git"
                    developerConnection = "scm:git:ssh://git@github.com/acaia/AcaiaSDK.git"
                    url = "https://github.com/acaia/AcaiaSDK"
                }
            }
        }
    }
    repositories {
        maven {
            name = "bundle"
            url = uri(layout.buildDirectory.dir("maven-bundle"))
        }
    }
}
