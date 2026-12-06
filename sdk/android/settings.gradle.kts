pluginManagement {
    repositories {
        gradlePluginPortal()
        mavenCentral()
        google()
    }
}

dependencyResolutionManagement {
    repositories {
        mavenCentral()
        google()
    }
}

rootProject.name = "reapdeep-android"

include(":reapdeep-core")
include(":sample")

if (providers.gradleProperty("reapdeep.android").getOrNull() == "true") {
    include(":reapdeep-android")
}
