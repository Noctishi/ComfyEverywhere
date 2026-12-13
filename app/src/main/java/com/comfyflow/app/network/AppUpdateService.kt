package com.comfyflow.app.network

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import com.comfyflow.app.BuildConfig
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONObject
import java.io.File
import java.io.FileOutputStream
import java.util.concurrent.TimeUnit

data class AppUpdateInfo(
    val success: Boolean,
    val hasUpdate: Boolean = false,
    val currentVersion: String = BuildConfig.VERSION_NAME,
    val latestVersion: String = "",
    val releaseName: String = "",
    val releaseNotes: String = "",
    val releasePageUrl: String = "https://github.com/Noctishi/ComfyEverywhere/releases",
    val apkName: String = "",
    val apkDownloadUrl: String = "",
    val apkSizeBytes: Long = 0L,
    val errorMessage: String? = null
) {
    fun formattedSize(): String = when {
        apkSizeBytes <= 0L -> ""
        apkSizeBytes >= 1024L * 1024L -> String.format("%.2f MB", apkSizeBytes / (1024.0 * 1024.0))
        else -> "${(apkSizeBytes / 1024L).coerceAtLeast(1)} KB"
    }
}

object AppUpdateService {
    private const val REPO = "Noctishi/ComfyEverywhere"
    private const val LATEST_RELEASE_API = "https://api.github.com/repos/$REPO/releases/latest"
    private const val LATEST_RELEASE_WEB = "https://github.com/$REPO/releases/latest"

    private val MANIFEST_FALLBACK_URLS = listOf(
        "https://raw.githubusercontent.com/$REPO/main/version.json",
        "https://cdn.jsdelivr.net/gh/$REPO@main/version.json",
        "https://gh-proxy.com/https://raw.githubusercontent.com/$REPO/main/version.json"
    )

    private val apiClient = OkHttpClient.Builder()
        .connectTimeout(12, TimeUnit.SECONDS)
        .readTimeout(15, TimeUnit.SECONDS)
        .build()

    private val noRedirectClient = OkHttpClient.Builder()
        .connectTimeout(10, TimeUnit.SECONDS)
        .readTimeout(12, TimeUnit.SECONDS)
        .followRedirects(false)
        .followSslRedirects(false)
        .build()

    private val downloadClient = OkHttpClient.Builder()
        .connectTimeout(15, TimeUnit.SECONDS)
        .readTimeout(120, TimeUnit.SECONDS)
        .followRedirects(true)
        .build()

    fun getCurrentVersionName(context: Context): String {
        return try {
            val info = context.packageManager.getPackageInfo(context.packageName, 0)
            info.versionName ?: BuildConfig.VERSION_NAME
        } catch (_: Throwable) {
            BuildConfig.VERSION_NAME
        }
    }

    fun isNewerVersion(candidate: String, current: String): Boolean {
        val cParts = parseSemVer(candidate) ?: return false
        val curParts = parseSemVer(current) ?: return false
        for (i in 0..2) {
            if (cParts[i] != curParts[i]) return cParts[i] > curParts[i]
        }
        return false
    }

    private fun parseSemVer(raw: String): IntArray? {
        val clean = raw.trim().removePrefix("v").removePrefix("V").substringBefore('-')
        val parts = clean.split('.')
        if (parts.size < 2) return null
        val major = parts[0].toIntOrNull() ?: return null
        val minor = parts[1].toIntOrNull() ?: return null
        val patch = if (parts.size >= 3) parts[2].toIntOrNull() ?: 0 else 0
        return intArrayOf(major, minor, patch)
    }

    suspend fun checkForUpdate(context: Context): AppUpdateInfo = withContext(Dispatchers.IO) {
        val currentVer = getCurrentVersionName(context)
        var lastErr: String? = null

        // Tier 1: GitHub Releases API
        try {
            val req = Request.Builder()
                .url(LATEST_RELEASE_API)
                .header("Accept", "application/vnd.github+json")
                .header("User-Agent", "ComfyEverywhere-Android/$currentVer")
                .build()

            apiClient.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) {
                    val bodyStr = resp.body?.string().orEmpty()
                    return@withContext parseGitHubApiRelease(bodyStr, currentVer)
                }
                lastErr = "GitHub API HTTP ${resp.code}"
            }
        } catch (t: Throwable) {
            lastErr = t.message
        }

        // Tier 2: Static version.json manifest (raw GitHub / jsDelivr CDN / gh-proxy — ZERO rate limit!)
        tryCheckViaManifest(currentVer)?.let { return@withContext it }

        // Tier 3: GitHub web /releases/latest 302 redirect (ZERO rate limit!)
        tryCheckViaWebRedirect(currentVer)?.let { return@withContext it }

        AppUpdateInfo(
            success = false,
            currentVersion = currentVer,
            errorMessage = "检测更新失败（${lastErr ?: "网络异常"}），请检查网络或代理设置"
        )
    }

    private fun parseGitHubApiRelease(bodyStr: String, currentVer: String): AppUpdateInfo {
        val json = JSONObject(bodyStr)
        val tag = json.optString("tag_name", "").trim()
        val latestVer = tag.removePrefix("v").removePrefix("V")
        val relName = json.optString("name", "ComfyEverywhere v$latestVer")
        val notes = json.optString("body", "").trim().ifBlank { "包含新功能与体验优化。" }
        val htmlUrl = json.optString("html_url", "https://github.com/$REPO/releases")

        var apkName = ""
        var apkUrl = ""
        var apkSize = 0L
        val assets = json.optJSONArray("assets")
        if (assets != null) {
            for (i in 0 until assets.length()) {
                val a = assets.optJSONObject(i) ?: continue
                val name = a.optString("name", "")
                if (name.endsWith(".apk", ignoreCase = true)) {
                    apkName = name
                    apkUrl = a.optString("browser_download_url", "")
                    apkSize = a.optLong("size", 0L)
                    break
                }
            }
        }

        return AppUpdateInfo(
            success = true,
            hasUpdate = isNewerVersion(latestVer, currentVer),
            currentVersion = currentVer,
            latestVersion = latestVer.ifBlank { currentVer },
            releaseName = relName,
            releaseNotes = notes,
            releasePageUrl = htmlUrl,
            apkName = apkName,
            apkDownloadUrl = apkUrl,
            apkSizeBytes = apkSize
        )
    }

    private fun tryCheckViaManifest(currentVer: String): AppUpdateInfo? {
        for (url in MANIFEST_FALLBACK_URLS) {
            try {
                val req = Request.Builder()
                    .url(url)
                    .header("User-Agent", "ComfyEverywhere-Android/$currentVer")
                    .build()
                apiClient.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) return@use
                    val json = JSONObject(resp.body?.string().orEmpty())
                    val latestVer = json.optString("version", "").trim().removePrefix("v").removePrefix("V")
                    if (latestVer.isBlank()) return@use
                    val tag = json.optString("tag", "v$latestVer").ifBlank { "v$latestVer" }
                    val relName = json.optString("name", "ComfyEverywhere v$latestVer")
                    val notes = json.optString("notes", "").trim().ifBlank { "包含新功能与体验优化。" }
                    val relUrl = json.optString("release_url", "https://github.com/$REPO/releases/tag/$tag")
                    val apkName = json.optString("android_apk_name", "ComfyEverywhere-Android-v$latestVer.apk")
                    val apkUrl = json.optString(
                        "android_apk_url",
                        "https://github.com/$REPO/releases/download/$tag/$apkName"
                    )
                    return AppUpdateInfo(
                        success = true,
                        hasUpdate = isNewerVersion(latestVer, currentVer),
                        currentVersion = currentVer,
                        latestVersion = latestVer,
                        releaseName = relName,
                        releaseNotes = notes,
                        releasePageUrl = relUrl,
                        apkName = apkName,
                        apkDownloadUrl = apkUrl
                    )
                }
            } catch (_: Throwable) { }
        }
        return null
    }

    private fun tryCheckViaWebRedirect(currentVer: String): AppUpdateInfo? {
        return try {
            val req = Request.Builder()
                .url(LATEST_RELEASE_WEB)
                .header("User-Agent", "ComfyEverywhere-Android/$currentVer")
                .build()
            noRedirectClient.newCall(req).execute().use { resp ->
                val loc = resp.header("Location").orEmpty()
                val marker = "/releases/tag/"
                val idx = loc.indexOf(marker, ignoreCase = true)
                if (idx < 0) return@use null
                val tag = loc.substring(idx + marker.length).trim().trimEnd('/')
                val latestVer = tag.removePrefix("v").removePrefix("V")
                if (latestVer.isBlank()) return@use null
                val apkName = "ComfyEverywhere-Android-v$latestVer.apk"
                val apkUrl = "https://github.com/$REPO/releases/download/$tag/$apkName"
                AppUpdateInfo(
                    success = true,
                    hasUpdate = isNewerVersion(latestVer, currentVer),
                    currentVersion = currentVer,
                    latestVersion = latestVer,
                    releaseName = "ComfyEverywhere v$latestVer",
                    releaseNotes = "检测到 GitHub 最新发布版本 $tag（无速率限制通道）。点击下方按钮可直接下载安装升级。",
                    releasePageUrl = "https://github.com/$REPO/releases/tag/$tag",
                    apkName = apkName,
                    apkDownloadUrl = apkUrl
                )
            }
        } catch (_: Throwable) {
            null
        }
    }

    suspend fun downloadApk(
        context: Context,
        info: AppUpdateInfo,
        onProgress: (downloaded: Long, total: Long) -> Unit
    ): File = withContext(Dispatchers.IO) {
        require(info.apkDownloadUrl.isNotBlank()) { "当前版本未附带 Android APK 文件" }
        val updatesDir = File(context.cacheDir, "updates").apply { mkdirs() }
        updatesDir.listFiles()?.forEach { runCatching { it.delete() } }

        val target = File(updatesDir, info.apkName.ifBlank { "ComfyEverywhere-v${info.latestVersion}.apk" })
        val urls = listOf(info.apkDownloadUrl, "https://gh-proxy.com/${info.apkDownloadUrl}")

        var lastError: Throwable? = null
        for (url in urls) {
            try {
                val req = Request.Builder()
                    .url(url)
                    .header("User-Agent", "ComfyEverywhere-Android/${info.currentVersion}")
                    .build()
                downloadClient.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) throw IllegalStateException("HTTP ${resp.code}")
                    val body = resp.body ?: throw IllegalStateException("响应为空")
                    val total = body.contentLength().takeIf { it > 0L } ?: info.apkSizeBytes
                    body.byteStream().use { input ->
                        FileOutputStream(target).use { output ->
                            val buffer = ByteArray(65536)
                            var downloaded = 0L
                            var lastEmit = 0L
                            while (true) {
                                val read = input.read(buffer)
                                if (read <= 0) break
                                output.write(buffer, 0, read)
                                downloaded += read
                                val now = System.currentTimeMillis()
                                if (now - lastEmit >= 120L || downloaded == total) {
                                    lastEmit = now
                                    onProgress(downloaded, total)
                                }
                            }
                            output.flush()
                        }
                    }
                    onProgress(target.length(), total.coerceAtLeast(target.length()))
                    return@withContext target
                }
            } catch (t: Throwable) {
                lastError = t
                runCatching { target.delete() }
            }
        }
        throw IllegalStateException("APK 下载失败：${lastError?.message ?: "请检查网络"}", lastError)
    }

    fun launchApkInstall(context: Context, apkFile: File): Boolean {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !context.packageManager.canRequestPackageInstalls()) {
            val permIntent = Intent(
                Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.parse("package:${context.packageName}")
            ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            context.startActivity(permIntent)
            return false
        }

        val uri = FileProvider.getUriForFile(context, "${context.packageName}.fileprovider", apkFile)
        val intent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        context.startActivity(intent)
        return true
    }
}
