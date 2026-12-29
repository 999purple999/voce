import groovy.json.JsonSlurper
import java.security.MessageDigest

plugins {
    alias(libs.plugins.android.library)
}

val repoRoot = rootProject.projectDir.parentFile
val modelManifestFile = repoRoot.resolve("ml/model_manifest.json")
val modelCacheDir = repoRoot.resolve("ml/.cache/models")
val modelBootstrapDir = repoRoot.resolve("ml/runtime/models")
val generatedAssetsRoot = layout.buildDirectory.dir("generated/voceModels/assets").get().asFile
val generatedModelsDir = generatedAssetsRoot.resolve("models")

fun sha256Hex(file: File): String {
    val digest = MessageDigest.getInstance("SHA-256")
    file.inputStream().use { input ->
        val buffer = ByteArray(1 shl 20)
        while (true) {
            val read = input.read(buffer)
            if (read <= 0) break
            digest.update(buffer, 0, read)
        }
    }
    return digest.digest().joinToString("") { "%02x".format(it) }
}

val prepareVoceModels = tasks.register("prepareVoceModels") {
    description = "Verifica e copia i tre modelli TFLite runtime nella directory asset generata."
    inputs.file(modelManifestFile)
    if (modelCacheDir.exists()) inputs.dir(modelCacheDir)
    if (modelBootstrapDir.exists()) inputs.dir(modelBootstrapDir)
    outputs.dir(generatedAssetsRoot)
    doLast {
        val manifest = JsonSlurper().parse(modelManifestFile, "UTF-8") as Map<*, *>
        val assets = manifest["runtimeAssets"] as? Map<*, *>
            ?: throw GradleException("ml/model_manifest.json non contiene runtimeAssets")
        val selected = linkedMapOf<String, File>()
        val errors = mutableListOf<String>()
        for ((rawName, rawMeta) in assets) {
            val name = rawName.toString()
            val meta = rawMeta as? Map<*, *> ?: continue
            val expectedSha = meta["sha256"]?.toString()?.lowercase() ?: ""
            val expectedBytes = (meta["bytes"] ?: meta["size_bytes"])?.toString()?.toLongOrNull()
            val candidates = listOf(modelCacheDir.resolve(name), modelBootstrapDir.resolve(name))
            var found: File? = null
            for (candidate in candidates) {
                if (!candidate.isFile) continue
                if (expectedBytes != null && candidate.length() != expectedBytes) continue
                if (sha256Hex(candidate).equals(expectedSha, ignoreCase = true)) {
                    found = candidate
                    break
                }
            }
            if (found == null) {
                errors += "$name (atteso $expectedBytes bytes, sha256=$expectedSha)"
            } else {
                selected[name] = found
            }
        }
        if (errors.isNotEmpty()) {
            throw GradleException(
                "Modelli TFLite runtime mancanti o corrotti: ${errors.joinToString("; ")}. " +
                    "Esegui 'just download-models' (cache: $modelCacheDir, bootstrap: $modelBootstrapDir) " +
                    "oppure 'just export-models' in un ambiente ML verificato."
            )
        }
        generatedModelsDir.mkdirs()
        val stale = generatedModelsDir.listFiles { file -> file.isFile && file.name.endsWith(".tflite") } ?: emptyArray()
        for (file in stale) {
            if (!selected.containsKey(file.name)) file.delete()
        }
        for ((name, source) in selected) {
            source.copyTo(generatedModelsDir.resolve(name), overwrite = true)
        }
        logger.lifecycle("prepareVoceModels: ${selected.size} modelli verificati -> $generatedModelsDir")
    }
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

    sourceSets {
        getByName("main") {
            assets.srcDir(generatedAssetsRoot)
        }
    }

    androidResources {
        noCompress += "tflite"
    }
}

tasks.matching { it.name == "preBuild" || (it.name.startsWith("merge") && it.name.endsWith("Assets")) }.configureEach {
    dependsOn(prepareVoceModels)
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
