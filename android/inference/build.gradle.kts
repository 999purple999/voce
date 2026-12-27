plugins {
    alias(libs.plugins.android.library)
}

android {
    namespace = "com.voce.mic.inference"
    compileSdk = 37

    defaultConfig {
        minSdk = 37
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
        ndk {
            abiFilters += listOf("arm64-v8a")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlin {
        compilerOptions {
            freeCompilerArgs.add("-Xskip-metadata-version-check")
        }
    }

    androidResources {
        noCompress += "tflite"
    }
}

dependencies {
    implementation(project(":diagnostics"))
    implementation(libs.androidx.core.ktx)
    implementation(libs.litert)
    implementation(libs.litert.qualcomm)
    implementation(libs.qnn.runtime)
    testImplementation(libs.junit)
    androidTestImplementation(libs.androidx.junit)
    androidTestImplementation(libs.androidx.test.runner)
}
