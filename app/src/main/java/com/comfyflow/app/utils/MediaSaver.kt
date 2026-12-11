package com.comfyflow.app.utils

import android.Manifest
import android.app.PendingIntent
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import com.comfyflow.app.ComfyFlowApp
import com.comfyflow.app.MainActivity
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

object MediaSaver {

    suspend fun saveImageToGallery(
        context: Context,
        bytes: ByteArray,
        filename: String
    ): Result<String> = withContext(Dispatchers.IO) {
        try {
            val cleanName = filename.ifBlank { "ComfyEverywhere_${System.currentTimeMillis()}.png" }
            val mimeType = when {
                cleanName.endsWith(".jpg", true) || cleanName.endsWith(".jpeg", true) -> "image/jpeg"
                cleanName.endsWith(".webp", true) -> "image/webp"
                cleanName.endsWith(".gif", true) -> "image/gif"
                else -> "image/png"
            }

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                val values = ContentValues().apply {
                    put(MediaStore.Images.Media.DISPLAY_NAME, cleanName)
                    put(MediaStore.Images.Media.MIME_TYPE, mimeType)
                    put(MediaStore.Images.Media.RELATIVE_PATH, "${Environment.DIRECTORY_PICTURES}/ComfyEverywhere")
                    put(MediaStore.Images.Media.IS_PENDING, 1)
                }
                val resolver = context.contentResolver
                val uri = resolver.insert(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, values)
                    ?: return@withContext Result.failure(IllegalStateException("无法创建相册文件"))

                resolver.openOutputStream(uri)?.use { out ->
                    out.write(bytes)
                } ?: return@withContext Result.failure(IllegalStateException("无法写入相册"))

                values.clear()
                values.put(MediaStore.Images.Media.IS_PENDING, 0)
                resolver.update(uri, values, null, null)
                Result.success("已保存到相册 Pictures/ComfyEverywhere/$cleanName")
            } else {
                val dir = File(
                    Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_PICTURES),
                    "ComfyEverywhere"
                )
                if (!dir.exists()) dir.mkdirs()
                val file = File(dir, cleanName)
                file.writeBytes(bytes)
                Result.success("已保存到 ${file.absolutePath}")
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun shareImageBytes(
        context: Context,
        bytes: ByteArray,
        filename: String
    ): Result<Intent> = withContext(Dispatchers.IO) {
        try {
            val sharedDir = File(context.cacheDir, "shared").apply { mkdirs() }
            val safeName = filename.ifBlank { "comfyeverywhere_share_${System.currentTimeMillis()}.png" }
            val file = File(sharedDir, safeName)
            file.writeBytes(bytes)

            val uri = FileProvider.getUriForFile(
                context,
                "${context.packageName}.fileprovider",
                file
            )
            val mime = when {
                safeName.endsWith(".jpg", true) || safeName.endsWith(".jpeg", true) -> "image/jpeg"
                safeName.endsWith(".webp", true) -> "image/webp"
                else -> "image/png"
            }
            val intent = Intent(Intent.ACTION_SEND).apply {
                type = mime
                putExtra(Intent.EXTRA_STREAM, uri)
                addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            }
            Result.success(Intent.createChooser(intent, "分享作品"))
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    fun showGenerationCompleteNotification(context: Context, serverName: String) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            val granted = ContextCompat.checkSelfPermission(
                context,
                Manifest.permission.POST_NOTIFICATIONS
            ) == PackageManager.PERMISSION_GRANTED
            if (!granted) return
        }

        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }
        val pendingIntent = PendingIntent.getActivity(
            context,
            1001,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )

        val notification = NotificationCompat.Builder(context, ComfyFlowApp.CHANNEL_GENERATION)
            .setSmallIcon(android.R.drawable.ic_menu_gallery)
            .setContentTitle("生图已完成")
            .setContentText("$serverName 已完成队列生成，点击查看最新作品")
            .setPriority(NotificationCompat.PRIORITY_DEFAULT)
            .setAutoCancel(true)
            .setContentIntent(pendingIntent)
            .build()

        runCatching {
            NotificationManagerCompat.from(context).notify(1001, notification)
        }
    }
}
