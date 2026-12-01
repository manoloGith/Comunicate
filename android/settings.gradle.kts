pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}
dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
    }
}

rootProject.name = "mobile-bridge-android"

// Núcleo JVM puro (protocolo, TLS, descubrimiento): compila y se prueba sin SDK de Android.
include(":core")
// Servidor de pruebas para PC que reutiliza el núcleo (pruebas de interoperabilidad).
include(":test-server")
project(":test-server").projectDir = file("../tools/test-server")

// La app Android solo se incluye si hay un SDK disponible (local.properties o ANDROID_HOME).
val localProps = java.util.Properties().apply {
    val f = file("local.properties"); if (f.exists()) f.inputStream().use { load(it) }
}
val sdkDir = localProps.getProperty("sdk.dir") ?: System.getenv("ANDROID_HOME") ?: System.getenv("ANDROID_SDK_ROOT")
val hasAndroidSdk = sdkDir != null && file(sdkDir).isDirectory
gradle.extra["mbHasAndroidSdk"] = hasAndroidSdk
if (hasAndroidSdk) {
    include(":app")
} else {
    logger.warn("Android SDK no encontrado: se omite :app; se incluye :app-typecheck (solo verificación de tipos).")
    include(":app-typecheck")
}
