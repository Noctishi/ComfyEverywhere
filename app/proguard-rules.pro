# Keep serialization & JS bridge classes
-keep class com.comfyflow.app.data.** { *; }
-keepclassmembers class * {
    @android.webkit.JavascriptInterface <methods>;
}
