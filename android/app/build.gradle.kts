plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "studio.ivlis.nearclip"
    compileSdk = 37
    // Strips the native libraries for the APKs and extracts their symbol tables for the bundle (see release below).
    ndkVersion = "30.0.16248370"

    defaultConfig {
        applicationId = "studio.ivlis.nearclip"
        minSdk = 26
        targetSdk = 37
        versionCode = 16
        versionName = "1.10.0"
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"

        // CameraX also ships x86 libraries, but the embedded Tailscale JNI supports these three ABIs.
        // Filter the bundle so Play never offers an x86 APK without libnctailnet.so.
        ndk {
            abiFilters += setOf("arm64-v8a", "armeabi-v7a", "x86_64")
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            // The embedded Tailscale library keeps its ELF symbol table (tailnet/build.sh android); the bundle carries
            // it as native debug symbols so Google Play can symbolicate native crashes.
            ndk { debugSymbolLevel = "SYMBOL_TABLE" }
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
        aidl = true
        buildConfig = true
    }

    androidResources {
        generateLocaleConfig = true
    }

    // Licenses of the embedded Tailscale node (tailnet/build.sh notices) for Settings › Open-source licenses.
    sourceSets.getByName("main").assets.srcDir(rootProject.file("../tailnet/notices"))
    // The cases of spec/ for TextToolsOnDeviceTest: Android has its own regular expressions.
    sourceSets.getByName("androidTest").assets.srcDir(rootProject.file("../spec"))

    packaging {
        resources {
            excludes += "/META-INF/{AL2.0,LGPL2.1}"
        }
        // The embedded Tailscale node (tailnet/build.sh android) is ~21 MB per ABI; compressing it in the APK
        // keeps the download small (the installer extracts only the device's ABI).
        jniLibs {
            useLegacyPackaging = true
        }
    }

    testOptions {
        unitTests.all { it.useJUnitPlatform() }
    }
}

// The native library is built outside Gradle (Go + NDK): fail early with a clear message when it is missing.
val tailnetLib = rootProject.file("app/src/main/jniLibs/arm64-v8a/libnctailnet.so")
tasks.named("preBuild") {
    doFirst {
        check(tailnetLib.exists()) { "Missing ${tailnetLib.path} — run tailnet/build.sh android first." }
    }
}

dependencies {
    implementation(project(":core"))
    implementation(libs.kotlinx.coroutines.android)

    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.core.splashscreen)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.lifecycle.process)
    implementation(libs.androidx.lifecycle.service)
    implementation(libs.androidx.navigation.compose)
    implementation(libs.androidx.camera.camera2)
    implementation(libs.androidx.camera.lifecycle)
    implementation(libs.androidx.camera.view)

    implementation(platform(libs.compose.bom))
    implementation(libs.compose.ui)
    implementation(libs.compose.ui.graphics)
    implementation(libs.compose.foundation)
    implementation(libs.compose.animation)
    implementation(libs.compose.material3)
    implementation(libs.compose.ui.tooling.preview)
    debugImplementation(libs.compose.ui.tooling)

    implementation(libs.zxing.core)

    // Opt-in instant capture (runtime/InstantCapture.kt): clipboard reads as the shell user through Shizuku.
    implementation(libs.shizuku.api)
    implementation(libs.shizuku.provider)

    // App lock (runtime/AppLock.kt) and Copy text on image clips (runtime/Ocr.kt, tessdata in assets/tessdata).
    implementation(libs.androidx.biometric)
    implementation(libs.tesseract4android)

    testImplementation(platform(libs.junit.bom))
    testImplementation(libs.junit.jupiter)
    testImplementation(libs.kotlinx.coroutines.test)
    testRuntimeOnly(libs.junit.platform.launcher)

    androidTestImplementation(libs.androidx.test.core)
    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.androidx.test.ext.junit)
}
