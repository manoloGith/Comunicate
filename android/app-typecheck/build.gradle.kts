// Verificación de tipos del código de :app SIN SDK de Android ni AGP.
// Compila app/src/main/java contra el framework de Android 14 publicado en Maven Central
// por Robolectric (android-all). NO genera APK y no valida manifiesto ni recursos:
// solo sirve para detectar errores de compilación en entornos sin acceso a Google Maven.
plugins { kotlin("jvm") }

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}
kotlin { compilerOptions { jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17) } }

sourceSets { main { kotlin.srcDir("../app/src/main/java") } }

dependencies {
    compileOnly("org.robolectric:android-all:14-robolectric-10818077")
    implementation(project(":core"))
}
