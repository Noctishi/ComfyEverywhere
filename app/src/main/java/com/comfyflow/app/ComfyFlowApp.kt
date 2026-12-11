package com.comfyflow.app

import android.app.Application
import android.app.NotificationChannel
import android.app.NotificationManager
import android.os.Build

import java.io.File

class ComfyFlowApp : Application() {

    override fun onCreate() {
        super.onCreate()
        createNotificationChannels()
        // Ensure zero generated image disk cache remains on phone storage
        runCatching {
            File(cacheDir, "image_cache").deleteRecursively()
            File(cacheDir, "shared").deleteRecursively()
        }
    }

    private fun createNotificationChannels() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_GENERATION,
                "生图任务通知",
                NotificationManager.IMPORTANCE_DEFAULT
            ).apply {
                description = "ComfyUI 生图任务完成或出错时通知提醒"
            }
            val manager = getSystemService(NotificationManager::class.java)
            manager?.createNotificationChannel(channel)
        }
    }

    companion object {
        const val CHANNEL_GENERATION = "comfyflow_generation"
    }
}
