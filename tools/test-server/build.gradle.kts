plugins {
    kotlin("jvm")
    application
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}
kotlin { compilerOptions { jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17) } }

dependencies {
    implementation(project(":core"))
    // Solo en la herramienta de PC: genera un certificado autofirmado de prueba.
    // En Android se usa AndroidKeyStore y no hace falta.
    implementation("org.bouncycastle:bcpkix-jdk18on:1.79")
}

application {
    mainClass.set("dev.mobilebridge.testserver.MainKt")
}
