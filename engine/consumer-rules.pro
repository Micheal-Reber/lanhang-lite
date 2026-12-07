# Gson 反射解析的数据模型：字段名即 JSON 键名，混淆后解析会全部失效。
# 本模块内的模型都在 com.lanhang.lite.* 下，由 app 的 proguard-rules.pro 统一保留；
# 这里只兜底声明，避免被单独作为 aar 消费时漏掉。
-keep class com.lanhang.lite.engine.** { *; }
