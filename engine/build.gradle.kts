/**
 * 闭源网络层模块（**不进公开仓**，见根目录 .gitignore 的 `engine/`）。
 *
 * 这里承载两类不适合公开的实现细节：
 * 1. 学校侧接口的域名与路径表（[com.lanhang.lite.engine.Endpoints]）；
 * 2. 校园网（深澜 Srun）认证协议实现与 RSA 公钥。
 *
 * 公开仓只保留业务请求编排与数据模型，通过 `project(":engine")` 引用这里。
 * 克隆公开仓但没有本模块时，构建会退回到 `app/libs/engine.aar`（同样不入库）。
 */
plugins {
    id("com.android.library")
    id("org.jetbrains.kotlin.android")
}

android {
    namespace = "com.lanhang.lite.engine"
    compileSdk = 36

    defaultConfig {
        minSdk = 26
        consumerProguardFiles("consumer-rules.pro")
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
    }
}

dependencies {
    // api 而非 implementation：`ApiClient.http` 对外暴露 OkHttpClient，调用方要能解析该类型
    api("com.squareup.okhttp3:okhttp:4.12.0")
    api("com.google.code.gson:gson:2.11.0")
    // TextRef.Res 的 @StringRes 注解由 module 自己声明，不指望 app 传递
    implementation("androidx.annotation:annotation:1.9.1")
    // 网络自检（NetworkDoctor）要用协程并行跑三项探测；版本与 app 一致
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.8.1")
}
