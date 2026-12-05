plugins {
    id("com.android.library") version "8.5.2"
    kotlin("android") version "2.0.21"
}

android {
    namespace = "com.reapdeep.android"
    compileSdk = 34

    defaultConfig {
        minSdk = 24
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_1_8
        targetCompatibility = JavaVersion.VERSION_1_8
    }

    kotlinOptions {
        jvmTarget = "1.8"
    }
}

dependencies {
    api(project(":reapdeep-core"))
}
