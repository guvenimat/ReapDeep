plugins {
    kotlin("jvm")
    application
}

dependencies {
    implementation(project(":reapdeep-core"))
    implementation("org.json:json:20240303")
}

application {
    mainClass.set("com.reapdeep.sample.SampleKt")
}
