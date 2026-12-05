plugins {
    kotlin("jvm") version "2.0.21" apply false
}

allprojects {
    group = "com.reapdeep"
    version = providers.gradleProperty("version").get()
}

subprojects {
    tasks.withType<Test>().configureEach {
        testLogging {
            events("passed", "failed", "skipped")
        }
    }
}
