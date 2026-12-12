package com.comfyflow.app.network

import android.annotation.SuppressLint
import android.content.Context
import android.util.Base64
import android.util.Xml
import coil.ImageLoader
import coil.decode.DataSource
import coil.decode.ImageSource
import coil.fetch.FetchResult
import coil.fetch.Fetcher
import coil.fetch.SourceResult
import coil.request.Options
import com.comfyflow.app.data.GalleryItem
import com.comfyflow.app.data.GallerySourceConfig
import com.comfyflow.app.data.GallerySourceType
import com.comfyflow.app.data.RemoteDirectoryEntry
import com.comfyflow.app.data.RemoteGalleryListing
import com.hierynomus.msdtyp.AccessMask
import com.hierynomus.msfscc.FileAttributes
import com.hierynomus.mssmb2.SMB2CreateDisposition
import com.hierynomus.mssmb2.SMB2ShareAccess
import com.hierynomus.smbj.SMBClient
import com.hierynomus.smbj.SmbConfig
import com.hierynomus.smbj.auth.AuthenticationContext
import com.hierynomus.smbj.share.DiskShare
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Protocol
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okio.Buffer
import org.apache.commons.net.ftp.FTP
import org.apache.commons.net.ftp.FTPClient
import org.apache.commons.net.ftp.FTPReply
import org.xmlpull.v1.XmlPullParser
import java.io.ByteArrayOutputStream
import java.io.StringReader
import java.net.URI
import java.net.URLDecoder
import java.net.URLEncoder
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.text.SimpleDateFormat
import java.util.EnumSet
import java.util.Locale
import java.util.TimeZone
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

data class RemoteImageRequest(
    val sourceType: GallerySourceType,
    val remotePath: String,
    val cacheKey: String
)

class RemoteGalleryClient {

    private val imageExtensions = setOf("png", "jpg", "jpeg", "webp", "gif", "bmp")

    private fun isImageFile(name: String): Boolean {
        val ext = name.substringAfterLast('.', "").lowercase()
        return ext in imageExtensions
    }

    private fun buildSmbConfig(): SmbConfig = SmbConfig.builder()
        .withTimeout(12, TimeUnit.SECONDS)
        .withSoTimeout(15, TimeUnit.SECONDS)
        .build()

    private fun buildAuthContext(config: GallerySourceConfig): AuthenticationContext {
        val user = config.smbUsername.trim()
        return when {
            user.isEmpty() -> AuthenticationContext.guest()
            else -> AuthenticationContext(user, config.smbPassword.toCharArray(), config.smbDomain.trim())
        }
    }

    suspend fun testSmb(config: GallerySourceConfig): Result<String> = withContext(Dispatchers.IO) {
        runCatching {
            val listing = listSmbDirectory(config, "").getOrThrow()
            "SMB 连接成功：检测到 ${listing.folders.size} 个子目录，${listing.images.size} 张图片"
        }
    }

    suspend fun testFtp(config: GallerySourceConfig): Result<String> = withContext(Dispatchers.IO) {
        runCatching {
            val listing = listFtpDirectory(config, "").getOrThrow()
            "FTP 连接成功：检测到 ${listing.folders.size} 个子目录，${listing.images.size} 张图片"
        }
    }

    suspend fun testWebDav(config: GallerySourceConfig): Result<String> = withContext(Dispatchers.IO) {
        runCatching {
            val listing = listWebDavDirectory(config, "").getOrThrow()
            "WebDAV 连接成功：检测到 ${listing.folders.size} 个子目录，${listing.images.size} 张图片"
        }
    }

    @Volatile
    private var cachedWebDavKey: String? = null
    @Volatile
    private var cachedWebDavClient: OkHttpClient? = null

    @SuppressLint("TrustAllX509TrustManager", "CustomX509TrustManager")
    private fun buildWebDavClient(config: GallerySourceConfig, baseHost: String, timeoutSeconds: Long = 20L): OkHttpClient {
        val user = config.webdavUsername.trim()
        val pass = config.webdavPassword
        val cacheKey = "$baseHost|$user|$pass|${config.webdavTrustSelfSignedSsl}"
        cachedWebDavClient?.let { existing ->
            if (cachedWebDavKey == cacheKey) return existing
        }

        val builder = OkHttpClient.Builder()
            .connectTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .readTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .writeTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .protocols(listOf(Protocol.HTTP_1_1))
            .retryOnConnectionFailure(true)
            .followRedirects(true)
            .followSslRedirects(true)

        val cred = if (user.isNotEmpty() || pass.isNotEmpty()) {
            Base64.encodeToString("$user:$pass".toByteArray(Charsets.UTF_8), Base64.NO_WRAP)
        } else null

        // Network interceptor ensures Basic Auth is ONLY sent to the WebDAV origin host
        // and NEVER leaked to cross-host 302 CDN redirects (e.g. PikPak download CDN)!
        builder.addNetworkInterceptor { chain ->
            val orig = chain.request()
            val b = orig.newBuilder()
                .header("User-Agent", "Mozilla/5.0 (Android) ComfyEverywhere/1.1")
            if (cred != null && orig.url.host.equals(baseHost, ignoreCase = true)) {
                b.header("Authorization", "Basic $cred")
            } else if (!orig.url.host.equals(baseHost, ignoreCase = true)) {
                b.removeHeader("Authorization")
            }
            chain.proceed(b.build())
        }

        if (config.webdavTrustSelfSignedSsl) {
            val tm = object : X509TrustManager {
                override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
                override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
                override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
            }
            val ssl = SSLContext.getInstance("TLS").apply {
                init(null, arrayOf<TrustManager>(tm), SecureRandom())
            }
            builder.sslSocketFactory(ssl.socketFactory, tm)
            builder.hostnameVerifier { _, _ -> true }
        }
        val built = builder.build()
        cachedWebDavKey = cacheKey
        cachedWebDavClient = built
        return built
    }

    private fun encodePathSegments(path: String): String {
        return path.trim('/').split('/')
            .filter { it.isNotBlank() }
            .joinToString("/") { seg ->
                URLEncoder.encode(seg, "UTF-8").replace("+", "%20")
            }
    }

    private fun parseHttpDateToMillis(raw: String): Long {
        val s = raw.trim()
        if (s.isEmpty()) return 0L
        val patterns = listOf(
            "EEE, dd MMM yyyy HH:mm:ss zzz",
            "EEE, dd-MMM-yy HH:mm:ss zzz",
            "yyyy-MM-dd'T'HH:mm:ss'Z'",
            "yyyy-MM-dd'T'HH:mm:ssXXX"
        )
        for (pat in patterns) {
            runCatching {
                val sdf = SimpleDateFormat(pat, Locale.US)
                sdf.timeZone = TimeZone.getTimeZone("GMT")
                return sdf.parse(s)?.time ?: 0L
            }
        }
        return 0L
    }

    suspend fun listWebDavDirectory(
        config: GallerySourceConfig,
        subPath: String
    ): Result<RemoteGalleryListing> = withContext(Dispatchers.IO) {
        val rawUrl = config.webdavUrl.trim().trimEnd('/')
        if (rawUrl.isEmpty()) {
            return@withContext Result.failure(IllegalArgumentException("请填写 WebDAV 服务地址（如 https://dav.example.com/dav）"))
        }
        val normalizedBase = if (rawUrl.startsWith("http://", true) || rawUrl.startsWith("https://", true)) {
            rawUrl
        } else {
            "http://$rawUrl"
        }

        val baseSub = config.webdavPath.trim().replace('\\', '/').trim('/')
        val extraSub = subPath.trim().replace('\\', '/').trim('/')
        val combinedSub = listOf(baseSub, extraSub).filter { it.isNotEmpty() }.joinToString("/")
        val targetUrl = if (combinedSub.isEmpty()) {
            "$normalizedBase/"
        } else {
            "$normalizedBase/${encodePathSegments(combinedSub)}/"
        }

        val propfindXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <d:propfind xmlns:d="DAV:">
              <d:prop>
                <d:resourcetype/>
                <d:getcontentlength/>
                <d:getlastmodified/>
                <d:displayname/>
              </d:prop>
            </d:propfind>
        """.trimIndent()

        try {
            val baseHost = runCatching { URI(normalizedBase).host.orEmpty() }.getOrDefault("")
            val client = buildWebDavClient(config, baseHost = baseHost, timeoutSeconds = 18L)
            val req = Request.Builder()
                .url(targetUrl)
                .header("Depth", "1")
                .method("PROPFIND", propfindXml.toRequestBody("application/xml; charset=utf-8".toMediaType()))
                .build()

            client.newCall(req).execute().use { resp ->
                if (resp.code == 401 || resp.code == 403) {
                    return@withContext Result.failure(IllegalStateException("WebDAV 认证失败 (HTTP ${resp.code})，请检查用户名与密码"))
                }
                if (resp.code !in 200..299) {
                    return@withContext Result.failure(IllegalStateException("WebDAV 请求失败 (HTTP ${resp.code})，请检查目录路径与服务状态"))
                }

                val xmlStr = resp.body?.string().orEmpty()
                val reqUri = URI(targetUrl)
                val reqPathDecoded = runCatching {
                    URLDecoder.decode(reqUri.rawPath.orEmpty(), "UTF-8")
                }.getOrDefault(reqUri.path.orEmpty()).trimEnd('/')

                val folders = mutableListOf<RemoteDirectoryEntry>()
                val images = mutableListOf<GalleryItem>()

                val parser = Xml.newPullParser()
                parser.setFeature(XmlPullParser.FEATURE_PROCESS_NAMESPACES, true)
                parser.setInput(StringReader(xmlStr))

                var inResponse = false
                var inResourceType = false
                var href = ""
                var displayName = ""
                var isCollection = false
                var contentLength = 0L
                var lastModified = 0L
                var currentTag = ""

                var event = parser.eventType
                while (event != XmlPullParser.END_DOCUMENT) {
                    when (event) {
                        XmlPullParser.START_TAG -> {
                            val local = parser.name.orEmpty().lowercase(Locale.US)
                            when (local) {
                                "response" -> {
                                    inResponse = true
                                    inResourceType = false
                                    href = ""
                                    displayName = ""
                                    isCollection = false
                                    contentLength = 0L
                                    lastModified = 0L
                                    currentTag = ""
                                }
                                "resourcetype" -> if (inResponse) inResourceType = true
                                "collection" -> if (inResponse && inResourceType) isCollection = true
                                else -> if (inResponse) currentTag = local
                            }
                        }
                        XmlPullParser.TEXT -> {
                            if (inResponse && currentTag.isNotEmpty()) {
                                val text = parser.text?.trim().orEmpty()
                                if (text.isNotEmpty()) {
                                    when (currentTag) {
                                        "href" -> href += text
                                        "displayname" -> displayName += text
                                        "getcontentlength" -> contentLength = text.toLongOrNull() ?: contentLength
                                        "getlastmodified" -> lastModified = parseHttpDateToMillis(text)
                                    }
                                }
                            }
                        }
                        XmlPullParser.END_TAG -> {
                            val local = parser.name.orEmpty().lowercase(Locale.US)
                            if (local == "resourcetype") inResourceType = false
                            if (local == currentTag) currentTag = ""
                            if (local == "response" && inResponse) {
                                inResponse = false
                                val trimmedHref = href.trim()
                                if (trimmedHref.isNotEmpty()) {
                                    val resolvedUri = runCatching { reqUri.resolve(trimmedHref) }.getOrNull()
                                    if (resolvedUri != null) {
                                        val entryPathDecoded = runCatching {
                                            URLDecoder.decode(resolvedUri.rawPath.orEmpty(), "UTF-8")
                                        }.getOrDefault(resolvedUri.path.orEmpty()).trimEnd('/')

                                        // Skip self directory entry
                                        if (!entryPathDecoded.equals(reqPathDecoded, ignoreCase = true)) {
                                            val leaf = entryPathDecoded.substringAfterLast('/').ifBlank { displayName.trim() }
                                            if (leaf.isNotEmpty() && leaf != "." && leaf != "..") {
                                                val relChild = if (extraSub.isEmpty()) leaf else "$extraSub/$leaf"
                                                if (isCollection || trimmedHref.endsWith("/")) {
                                                    folders.add(RemoteDirectoryEntry(name = leaf, fullPath = relChild))
                                                } else if (isImageFile(leaf)) {
                                                    val fullUrl = resolvedUri.toString()
                                                    images.add(
                                                        GalleryItem(
                                                            id = "webdav_${fullUrl}_$lastModified",
                                                            promptId = "",
                                                            filename = leaf,
                                                            subfolder = extraSub,
                                                            type = "webdav",
                                                            imageUrl = fullUrl,
                                                            sourceType = GallerySourceType.WEBDAV,
                                                            remotePath = fullUrl,
                                                            fileSizeBytes = contentLength,
                                                            modifiedAt = lastModified
                                                        )
                                                    )
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    event = parser.next()
                }

                Result.success(
                    RemoteGalleryListing(
                        currentPath = extraSub,
                        folders = folders.distinctBy { it.fullPath }.sortedBy { it.name.lowercase(Locale.US) },
                        images = images.distinctBy { it.id }.sortedByDescending { it.modifiedAt }
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(IllegalStateException("WebDAV 连接失败：${e.message ?: e.javaClass.simpleName}", e))
        }
    }

    suspend fun readWebDavBytes(
        config: GallerySourceConfig,
        remoteUrl: String
    ): ByteArray = withContext(Dispatchers.IO) {
        val rawBase = config.webdavUrl.trim()
        val normalizedBase = if (rawBase.startsWith("http://", true) || rawBase.startsWith("https://", true)) rawBase else "http://$rawBase"
        val baseHost = runCatching { URI(normalizedBase).host.orEmpty() }.getOrDefault("")
        val client = buildWebDavClient(config, baseHost = baseHost, timeoutSeconds = 25L)
        val req = Request.Builder().url(remoteUrl).get().build()
        client.newCall(req).execute().use { resp ->
            if (!resp.isSuccessful) {
                throw IllegalStateException("读取 WebDAV 图片失败 (HTTP ${resp.code})")
            }
            resp.body?.bytes() ?: throw IllegalStateException("空图片数据")
        }
    }

    suspend fun listSmbDirectory(
        config: GallerySourceConfig,
        subPath: String
    ): Result<RemoteGalleryListing> = withContext(Dispatchers.IO) {
        val host = config.smbHost.trim()
        val shareName = config.smbShare.trim().trim('/', '\\')
        if (host.isEmpty() || shareName.isEmpty()) {
            return@withContext Result.failure(IllegalArgumentException("请填写 SMB 主机 IP 与共享名称"))
        }

        val baseSub = config.smbPath.trim().replace('/', '\\').trim('\\')
        val extraSub = subPath.trim().replace('/', '\\').trim('\\')
        val effectivePath = listOf(baseSub, extraSub).filter { it.isNotEmpty() }.joinToString("\\")

        val client = SMBClient(buildSmbConfig())
        try {
            client.connect(host, config.smbPort.coerceIn(1, 65535)).use { connection ->
                val session = connection.authenticate(buildAuthContext(config))
                session.use { sess ->
                    val share = sess.connectShare(shareName) as? DiskShare
                        ?: return@withContext Result.failure(IllegalStateException("共享目录 $shareName 不是文件共享"))
                    share.use { diskShare ->
                        val entries = diskShare.list(effectivePath)
                        val folders = mutableListOf<RemoteDirectoryEntry>()
                        val images = mutableListOf<GalleryItem>()

                        for (info in entries) {
                            val name = info.fileName ?: continue
                            if (name == "." || name == "..") continue
                            val isDir = (info.fileAttributes and FileAttributes.FILE_ATTRIBUTE_DIRECTORY.value) != 0L
                            val relChild = if (extraSub.isEmpty()) name else "$extraSub\\$name"
                            val fullSharePath = if (effectivePath.isEmpty()) name else "$effectivePath\\$name"

                            if (isDir) {
                                folders.add(RemoteDirectoryEntry(name = name, fullPath = relChild.replace('\\', '/')))
                            } else if (isImageFile(name)) {
                                val modTime = runCatching { info.lastWriteTime.toEpochMillis() }.getOrDefault(0L)
                                images.add(
                                    GalleryItem(
                                        id = "smb_${shareName}_${fullSharePath}_$modTime",
                                        promptId = "",
                                        filename = name,
                                        subfolder = extraSub.replace('\\', '/'),
                                        type = "smb",
                                        imageUrl = "smb://$shareName/${fullSharePath.replace('\\', '/')}",
                                        sourceType = GallerySourceType.SMB,
                                        remotePath = fullSharePath,
                                        fileSizeBytes = info.endOfFile,
                                        modifiedAt = modTime
                                    )
                                )
                            }
                        }

                        Result.success(
                            RemoteGalleryListing(
                                currentPath = extraSub.replace('\\', '/'),
                                folders = folders.sortedBy { it.name.lowercase() },
                                images = images.sortedByDescending { it.modifiedAt }
                            )
                        )
                    }
                }
            }
        } catch (e: Exception) {
            Result.failure(IllegalStateException("SMB 连接失败：${e.message ?: e.javaClass.simpleName}", e))
        } finally {
            runCatching { client.close() }
        }
    }

    suspend fun readSmbBytes(
        config: GallerySourceConfig,
        remotePath: String
    ): ByteArray = withContext(Dispatchers.IO) {
        val host = config.smbHost.trim()
        val shareName = config.smbShare.trim().trim('/', '\\')
        val smbPath = remotePath.replace('/', '\\').trimStart('\\')
        val client = SMBClient(buildSmbConfig())
        try {
            client.connect(host, config.smbPort.coerceIn(1, 65535)).use { connection ->
                connection.authenticate(buildAuthContext(config)).use { session ->
                    val share = session.connectShare(shareName) as DiskShare
                    share.use { diskShare ->
                        diskShare.openFile(
                            smbPath,
                            EnumSet.of(AccessMask.GENERIC_READ),
                            null,
                            SMB2ShareAccess.ALL,
                            SMB2CreateDisposition.FILE_OPEN,
                            null
                        ).use { file ->
                            file.inputStream.use { input ->
                                input.readBytes()
                            }
                        }
                    }
                }
            }
        } finally {
            runCatching { client.close() }
        }
    }

    suspend fun listFtpDirectory(
        config: GallerySourceConfig,
        subPath: String
    ): Result<RemoteGalleryListing> = withContext(Dispatchers.IO) {
        val host = config.ftpHost.trim()
        if (host.isEmpty()) {
            return@withContext Result.failure(IllegalArgumentException("请填写 FTP 主机地址"))
        }

        val baseDir = config.ftpPath.trim().ifEmpty { "/" }.trimEnd('/')
        val cleanSub = subPath.trim().trim('/')
        val effectiveDir = when {
            cleanSub.isEmpty() -> if (baseDir.isEmpty()) "/" else baseDir
            baseDir.isEmpty() || baseDir == "/" -> "/$cleanSub"
            else -> "$baseDir/$cleanSub"
        }

        val ftp = FTPClient()
        try {
            ftp.controlEncoding = "UTF-8"
            ftp.connectTimeout = 10_000
            ftp.defaultTimeout = 12_000
            ftp.connect(host, config.ftpPort.coerceIn(1, 65535))
            if (!FTPReply.isPositiveCompletion(ftp.replyCode)) {
                return@withContext Result.failure(IllegalStateException("FTP 拒绝连接 (${ftp.replyCode})"))
            }
            val user = config.ftpUsername.trim().ifEmpty { "anonymous" }
            if (!ftp.login(user, config.ftpPassword)) {
                return@withContext Result.failure(IllegalStateException("FTP 登录失败，请检查用户名与密码"))
            }
            if (config.ftpPassiveMode) {
                ftp.enterLocalPassiveMode()
            }
            ftp.setFileType(FTP.BINARY_FILE_TYPE)

            val entries = ftp.listFiles(effectiveDir) ?: emptyArray()
            val folders = mutableListOf<RemoteDirectoryEntry>()
            val images = mutableListOf<GalleryItem>()

            for (file in entries) {
                val name = file?.name ?: continue
                if (name == "." || name == "..") continue
                val relChild = if (cleanSub.isEmpty()) name else "$cleanSub/$name"
                val fullRemotePath = if (effectiveDir == "/") "/$name" else "$effectiveDir/$name"

                if (file.isDirectory) {
                    folders.add(RemoteDirectoryEntry(name = name, fullPath = relChild))
                } else if (file.isFile && isImageFile(name)) {
                    val modTime = file.timestamp?.timeInMillis ?: 0L
                    images.add(
                        GalleryItem(
                            id = "ftp_${fullRemotePath}_$modTime",
                            promptId = "",
                            filename = name,
                            subfolder = cleanSub,
                            type = "ftp",
                            imageUrl = "ftp://$host$fullRemotePath",
                            sourceType = GallerySourceType.FTP,
                            remotePath = fullRemotePath,
                            fileSizeBytes = file.size,
                            modifiedAt = modTime
                        )
                    )
                }
            }

            Result.success(
                RemoteGalleryListing(
                    currentPath = cleanSub,
                    folders = folders.sortedBy { it.name.lowercase() },
                    images = images.sortedByDescending { it.modifiedAt }
                )
            )
        } catch (e: Exception) {
            Result.failure(IllegalStateException("FTP 连接失败：${e.message ?: e.javaClass.simpleName}", e))
        } finally {
            runCatching { if (ftp.isConnected) { ftp.logout(); ftp.disconnect() } }
        }
    }

    suspend fun readFtpBytes(
        config: GallerySourceConfig,
        remotePath: String
    ): ByteArray = withContext(Dispatchers.IO) {
        val host = config.ftpHost.trim()
        val ftp = FTPClient()
        try {
            ftp.controlEncoding = "UTF-8"
            ftp.connectTimeout = 10_000
            ftp.defaultTimeout = 15_000
            ftp.connect(host, config.ftpPort.coerceIn(1, 65535))
            val user = config.ftpUsername.trim().ifEmpty { "anonymous" }
            if (!ftp.login(user, config.ftpPassword)) {
                throw IllegalStateException("FTP 认证失败")
            }
            if (config.ftpPassiveMode) {
                ftp.enterLocalPassiveMode()
            }
            ftp.setFileType(FTP.BINARY_FILE_TYPE)
            val out = ByteArrayOutputStream()
            val ok = ftp.retrieveFile(remotePath, out)
            if (!ok) {
                throw IllegalStateException("无法读取远程文件：$remotePath")
            }
            out.toByteArray()
        } finally {
            runCatching { if (ftp.isConnected) { ftp.logout(); ftp.disconnect() } }
        }
    }
}

class RemoteImageFetcher(
    private val context: Context,
    private val request: RemoteImageRequest,
    private val client: RemoteGalleryClient,
    private val configProvider: () -> GallerySourceConfig
) : Fetcher {

    override suspend fun fetch(): FetchResult {
        val config = configProvider()
        val bytes = when (request.sourceType) {
            GallerySourceType.SMB -> client.readSmbBytes(config, request.remotePath)
            GallerySourceType.FTP -> client.readFtpBytes(config, request.remotePath)
            GallerySourceType.WEBDAV -> client.readWebDavBytes(config, request.remotePath)
            GallerySourceType.COMFY_HISTORY -> throw IllegalStateException("Unsupported source")
        }
        val mime = when {
            request.remotePath.endsWith(".jpg", true) || request.remotePath.endsWith(".jpeg", true) -> "image/jpeg"
            request.remotePath.endsWith(".webp", true) -> "image/webp"
            request.remotePath.endsWith(".gif", true) -> "image/gif"
            else -> "image/png"
        }
        // Pure in-memory okio Buffer -> ZERO disk cache written to phone storage!
        val buffer = Buffer().write(bytes)
        return SourceResult(
            source = ImageSource(source = buffer, context = context),
            mimeType = mime,
            dataSource = DataSource.NETWORK
        )
    }

    class Factory(
        private val context: Context,
        private val client: RemoteGalleryClient,
        private val configProvider: () -> GallerySourceConfig
    ) : Fetcher.Factory<RemoteImageRequest> {
        override fun create(
            data: RemoteImageRequest,
            options: Options,
            imageLoader: ImageLoader
        ): Fetcher = RemoteImageFetcher(context, data, client, configProvider)
    }
}
