import org.jetbrains.kotlin.gradle.dsl.JvmTarget

plugins {
    alias(libs.plugins.kotlin.jvm)
    alias(libs.plugins.kotlin.serialization)
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    api(libs.kotlinx.coroutines.core)
    api(libs.kotlinx.serialization.json)

    testImplementation(kotlin("test"))
    testImplementation(platform(libs.junit.bom))
    testImplementation(libs.junit.jupiter)
    testRuntimeOnly(libs.junit.platform.launcher)
}

tasks.test {
    useJUnitPlatform()
    systemProperty("nearclip.vectors", rootProject.file("../spec/test-vectors.json").absolutePath)
    systemProperty("nearclip.otpVectors", rootProject.file("../spec/otp-vectors.json").absolutePath)
    systemProperty("nearclip.sensitiveVectors", rootProject.file("../spec/sensitive-vectors.json").absolutePath)
    systemProperty("nearclip.textTools", rootProject.file("../spec/text-tools.json").absolutePath)
    systemProperty("nearclip.imageLocationVectors", rootProject.file("../spec/image-location-vectors.json").absolutePath)
    systemProperty("nearclip.groupRules", rootProject.file("../spec/group-rules.json").absolutePath)
    systemProperty("nearclip.linkTitles", rootProject.file("../spec/link-titles.json").absolutePath)
    systemProperty("nearclip.search", rootProject.file("../spec/search.json").absolutePath)
    systemProperty("nearclip.backupVectors", rootProject.file("../spec/backup-vectors.json").absolutePath)
    systemProperty("nearclip.kinds", rootProject.file("../spec/kinds.json").absolutePath)
    systemProperty("nearclip.meaning", rootProject.file("../spec/meaning.json").absolutePath)
    systemProperty("nearclip.devices", rootProject.file("../spec/devices.json").absolutePath)
    testLogging {
        events("passed", "failed", "skipped")
        exceptionFormat = org.gradle.api.tasks.testing.logging.TestExceptionFormat.FULL
    }
}
