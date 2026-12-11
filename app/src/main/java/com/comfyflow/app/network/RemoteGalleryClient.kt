package com.comfyflow.app.network

import android.content.Context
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
import okio.Buffer
import org.apache.commons.net.ftp.FTP
import org.apache.commons.net.ftp.FTPClient
import org.apache.commons.net.ftp.FTPReply
import java.io.ByteArrayOutputStream
import java.util.EnumSet
import java.util.concurrent.TimeUnit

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
