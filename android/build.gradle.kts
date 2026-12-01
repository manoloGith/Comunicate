// Los plugins se cargan en el classpath raíz para que Kotlin y AGP compartan cargador de clases.
// AGP solo se añade cuando hay SDK de Android, para que :core y :test-server compilen en
// entornos sin acceso a Google Maven (p. ej. CI restringido o contenedores).
buildscript {
    val hasAndroidSdk = gradle.extra["mbHasAndroidSdk"] as Boolean
    repositories {
        if (hasAndroidSdk) google()
        mavenCentral()
        gradlePluginPortal()
    }
    dependencies {
        classpath("org.jetbrains.kotlin:kotlin-gradle-plugin:2.0.21")
        classpath("org.jetbrains.kotlin:kotlin-serialization:2.0.21")
        if (hasAndroidSdk) classpath("com.android.tools.build:gradle:8.7.3")
    }
}
