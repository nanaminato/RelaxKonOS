import java.util.Properties

plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.plugin.compose")
}

val componentReview = providers.gradleProperty("relaxkonComponentReview")
    .map { it.toBooleanStrict() }.getOrElse(false)

val isolatedReview = providers.gradleProperty("relaxkonIsolatedReview")
    .map { it.toBooleanStrict() }.getOrElse(false)

val tabletReview = providers.gradleProperty("relaxkonTabletReview")
    .map { it.toBooleanStrict() }.getOrElse(false)
require(!tabletReview || isolatedReview) { "Tablet handoff requires an isolated debug build." }

val processReview = providers.gradleProperty("relaxkonProcessReview")
    .map { it.toBooleanStrict() }.getOrElse(false)
require(!processReview || (isolatedReview && !tabletReview && !componentReview)) {
    "Process recovery requires a dedicated isolated full application runner."
}

val releaseSigningPropertiesPath = providers.gradleProperty("relaxkonSigningProperties").orNull
val releaseSigningProperties = releaseSigningPropertiesPath?.let { path ->
    val file = file(path)
    require(file.isFile) { "The local Android signing properties file does not exist." }
    Properties().also { properties -> file.inputStream().use(properties::load) }
}

fun Properties.requiredSigningValue(name: String): String =
    getProperty(name)?.takeIf(String::isNotBlank)
        ?: error("The local Android signing properties file is missing '$name'.")

// Ship only the reader's supported articles from the shared Help Center catalog.
val generateGuideAssets = tasks.register<Sync>("generateGuideAssets") {
    val catalog = rootProject.layout.projectDirectory.dir("../../examples/HelpCenter/content")
    val articles = listOf("en", "zh-CN", "ja-JP").flatMap { locale ->
        listOf("install", "uninstall").map { "guides/$locale/docker/$it.md" }
    }
    from(catalog) { into("guides") }
    include("*/docker/install.md", "*/docker/uninstall.md")
    into(layout.buildDirectory.dir("generated/guideAssets"))
    doLast {
        articles.forEach { check(destinationDir.resolve(it).isFile) { "Missing help article: $it" } }
    }
}

// Package the canonical notices without maintaining a second copy in Android sources.
val generateLicenseAssets = tasks.register<Copy>("generateLicenseAssets") {
    from(rootProject.layout.projectDirectory.file("../../THIRD_PARTY_NOTICES.md"))
    into(layout.buildDirectory.dir("generated/licenseAssets"))
}

// Keep only the composed, standalone launchers in the APK, never the source fragments.
val launcherSource = rootProject.layout.projectDirectory.dir("../../deployment/launcher/src")
val launcherAssets = layout.buildDirectory.dir("generated/deploymentAssets")
val generateDeploymentAssets = tasks.register("generateDeploymentAssets") {
    inputs.dir(launcherSource)
    outputs.dir(launcherAssets)
    doLast {
        val source = launcherSource.asFile
        val output = launcherAssets.get().asFile.apply { mkdirs() }
        mapOf("windows" to "RelaxKonOS-Deploy.ps1", "linux" to "relaxkonos-deploy.sh").forEach { (platform, name) ->
            val text = source.resolve("$platform.txt").readLines(Charsets.UTF_8).joinToString("") { part ->
                require(Regex("$platform/[a-z-]+\\.inc\\.(ps1|sh)").matches(part)) {
                    "Invalid launcher fragment: $part"
                }
                source.resolve(part).readText(Charsets.UTF_8).replace("\r\n", "\n")
            }
            val bom = if (platform == "windows") byteArrayOf(0xEF.toByte(), 0xBB.toByte(), 0xBF.toByte()) else byteArrayOf()
            output.resolve(name).writeBytes(bom + text.toByteArray(Charsets.UTF_8))
        }
    }
}

android {
    namespace = "app.relaxkonos.mobile"
    // Manual, separately orchestrated process-death checks are excluded from ordinary connected tests.
    if (processReview) sourceSets.getByName("androidTest").kotlin.srcDir("src/processReview/java")
    for (suite in listOf("test", "androidTest")) {
        sourceSets.getByName(suite).kotlin.srcDir("src/sharedTest/java")
    }
    sourceSets.getByName("test").resources.srcDir("../../../Tests/Protocol/Fixtures/Components")
    compileSdk = 36

    sourceSets.getByName("main").assets.srcDir(layout.buildDirectory.dir("generated/guideAssets").get().asFile)
    sourceSets.getByName("main").assets.srcDir(launcherAssets.get().asFile)
    sourceSets.getByName("main").assets.srcDir(layout.buildDirectory.dir("generated/licenseAssets").get().asFile)

    defaultConfig {
        applicationId = "app.relaxkonos.mobile"
        minSdk = 29
        targetSdk = 36
        versionCode = 1
        versionName = "0.2.0-v1a"
        testInstrumentationRunner = if (componentReview) "app.relaxkonos.mobile.testing.ComponentReviewRunner"
            else "androidx.test.runner.AndroidJUnitRunner"
    }

    androidResources {
        // Language-level, not region-level: the app ships one Chinese translation, and `zh` matches
        // every Chinese variant the platform may report, including Traditional-script ones.
        localeFilters += listOf("en", "zh", "ja")
    }

    buildTypes {
        debug {
            if (isolatedReview) applicationIdSuffix = when {
                processReview -> ".statelesscheck.recovery"
                tabletReview -> ".statelesscheck.tablet"
                else -> ".statelesscheck"
            }
        }
        release {
            isMinifyEnabled = false
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"), "proguard-rules.pro")
            if (releaseSigningProperties != null) {
                signingConfig = signingConfigs.create("release") {
                    storeFile = project.file(releaseSigningProperties.requiredSigningValue("storeFile"))
                    storePassword = releaseSigningProperties.requiredSigningValue("storePassword")
                    keyAlias = releaseSigningProperties.requiredSigningValue("keyAlias")
                    keyPassword = releaseSigningProperties.requiredSigningValue("keyPassword")
                }
            }
        }
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }
}

tasks.named("preBuild") { dependsOn(generateLicenseAssets, generateDeploymentAssets, generateGuideAssets) }

tasks.matching { it.name == "preReleaseBuild" }.configureEach {
    doFirst {
        check(releaseSigningProperties != null) {
            "Release artifacts must be signed. Supply -PrelaxkonSigningProperties=<local, untracked properties file>."
        }
    }
}

dependencies {
    implementation(platform("androidx.compose:compose-bom:2025.12.01"))
    implementation("androidx.activity:activity-compose:1.12.2")
    implementation("androidx.appcompat:appcompat:1.7.1")
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.ui:ui-tooling-preview")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.compose.material:material-icons-core")
    implementation("androidx.fragment:fragment:1.9.0")
    implementation("androidx.biometric:biometric:1.1.0")
    // 2.11.0 and later declare minCompileSdk 37; this module compiles against 36, so the newest
    // release that still declares minCompileSdk 35 is pinned. Revisit when compileSdk moves to 37.
    implementation("androidx.lifecycle:lifecycle-viewmodel-compose:2.10.0")
    implementation("androidx.lifecycle:lifecycle-runtime-compose:2.10.0")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.10.2")
    implementation("com.microsoft.signalr:signalr:10.0.6")
    // SignalR declares Gson as runtime-only; raw metric events need its JsonElement type at compile time.
    implementation("com.google.code.gson:gson:2.8.9")
    implementation("com.squareup.okhttp3:okhttp:4.12.0")
    implementation("com.google.zxing:core:3.5.4")

    // QR pairing: the system scanner handles live camera capture without a CAMERA permission; the
    // bundled ML Kit reader also handles a user-selected local image without waiting for a model download.
    implementation("com.google.android.gms:play-services-code-scanner:16.1.0")
    implementation("com.google.mlkit:barcode-scanning:17.3.0")

    // 服务器中心：内置 SSH/SFTP 传输，替代对系统 ssh/scp/sftp 工具的依赖。
    // mwiede/jsch 是 com.jcraft:jsch 的维护分支，支持 rsa-sha2-256/512 等现代算法；
    // bcprov 提供 ed25519 / curve25519 / chacha20-poly1305 所需的密码学原语（jsch 直接调用其轻量 API）。
    implementation("com.github.mwiede:jsch:2.28.7")
    implementation("org.bouncycastle:bcprov-jdk18on:1.80.2")

    debugImplementation("androidx.compose.ui:ui-tooling")
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.bouncycastle:bcpkix-jdk18on:1.80.2")
    // Real JSON parsing for wire contract tests instead of android.jar stubs.
    testImplementation("org.json:json:20250517")
    testImplementation("org.jetbrains.kotlinx:kotlinx-coroutines-test:1.10.2")
    androidTestImplementation(platform("androidx.compose:compose-bom:2025.12.01"))
    androidTestImplementation("androidx.test.ext:junit:1.3.0")
    androidTestImplementation("androidx.test.espresso:espresso-core:3.7.0")
    androidTestImplementation("androidx.compose.ui:ui-test-junit4")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
}
