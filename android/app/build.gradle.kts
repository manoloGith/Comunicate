plugins {
    id("com.android.application")
    kotlin("android")
}

android {
    namespace = "dev.mobilebridge.app"
    compileSdk = 35

    defaultConfig {
        applicationId = "dev.mobilebridge.app"
        // TLS 1.3 está disponible en la plataforma desde Android 10 (API 29).
        minSdk = 29
        targetSdk = 35
        versionCode = 1
        versionName = "0.1.0-phase1"
    }

    buildTypes {
        release {
            isMinifyEnabled = false
            // APK de prueba: firmado con la clave debug para facilitar la instalación manual.
            signingConfig = signingConfigs.getByName("debug")
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
}

dependencies {
    implementation(project(":core"))
}
