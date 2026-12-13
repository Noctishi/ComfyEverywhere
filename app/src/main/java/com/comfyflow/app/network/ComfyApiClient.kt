package com.comfyflow.app.network

import android.annotation.SuppressLint
import android.content.Context
import android.net.Uri
import coil.ImageLoader
import coil.request.CachePolicy
import com.comfyflow.app.data.ConnectionTestResult
import com.comfyflow.app.data.GalleryItem
import com.comfyflow.app.data.GallerySourceConfig
import com.comfyflow.app.data.GallerySourceType
import com.comfyflow.app.data.GeneratedImageRef
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.WorkflowEntry
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.MultipartBody
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.net.URLEncoder
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLContext
import javax.net.ssl.TrustManager
import javax.net.ssl.X509TrustManager

class ComfyApiClient {

    private val json = Json {
        ignoreUnknownKeys = true
        isLenient = true
    }

    fun buildOkHttpClient(profile: ServerProfile?, timeoutSeconds: Long = 15L): OkHttpClient {
        val builder = OkHttpClient.Builder()
            .connectTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .readTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .writeTimeout(timeoutSeconds, TimeUnit.SECONDS)
            .retryOnConnectionFailure(true)

        if (profile != null) {
            val headers = profile.buildAuthHeaders()
            if (headers.isNotEmpty()) {
                builder.addInterceptor { chain ->
                    val reqBuilder = chain.request().newBuilder()
                    headers.forEach { (k, v) -> reqBuilder.header(k, v) }
                    chain.proceed(reqBuilder.build())
                }
            }
            if (profile.trustSelfSignedSsl) {
                applyTrustAllSsl(builder)
            }
        }
        return builder.build()
    }

    fun buildCoilImageLoader(
        context: Context,
        profile: ServerProfile?,
        remoteGalleryClient: RemoteGalleryClient,
        galleryConfigProvider: () -> GallerySourceConfig
    ): ImageLoader {
        // Strictly disable disk caching so generated images are NEVER stored/cached on phone storage
        return ImageLoader.Builder(context)
            .okHttpClient { buildOkHttpClient(profile, timeoutSeconds = 25L) }
            .diskCachePolicy(CachePolicy.DISABLED)
            .diskCache(null)
            .memoryCachePolicy(CachePolicy.ENABLED)
            .components {
                add(RemoteImageFetcher.Factory(context, remoteGalleryClient, galleryConfigProvider))
            }
            .crossfade(true)
            .build()
    }

    private fun JsonElement?.asStringOrNull(): String? = (this as? JsonPrimitive)?.contentOrNull

    private fun JsonElement?.asLongOrNull(): Long? = (this as? JsonPrimitive)?.longOrNull

    suspend fun testConnection(profile: ServerProfile): ConnectionTestResult = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        if (baseUrl.isBlank()) {
            return@withContext ConnectionTestResult(success = false, errorMessage = "请输入 ComfyUI 服务器地址")
        }

        val client = buildOkHttpClient(profile, timeoutSeconds = 8L)
        val start = System.currentTimeMillis()

        try {
            val statsReq = Request.Builder().url("$baseUrl/system_stats").get().build()
            client.newCall(statsReq).execute().use { resp ->
                val latency = (System.currentTimeMillis() - start).coerceAtLeast(1L)
                if (!resp.isSuccessful) {
                    return@withContext ConnectionTestResult(
                        success = false,
                        latencyMs = latency,
                        errorMessage = when (resp.code) {
                            401, 403 -> "认证失败 (HTTP ${resp.code})，请检查账号密码或请求头"
                            404 -> "目标地址响应 404，请确认填写的是 ComfyUI 根地址"
                            else -> "服务器返回异常状态码 HTTP ${resp.code}"
                        }
                    )
                }

                val bodyStr = resp.body?.string().orEmpty()
                var gpuName: String? = null
                var vramGb: Double? = null
                var comfyVersion: String? = null

                runCatching {
                    val root = json.parseToJsonElement(bodyStr).jsonObject
                    val system = root["system"] as? JsonObject
                    comfyVersion = system?.get("comfyui_version").asStringOrNull()
                    val devices = root["devices"] as? JsonArray
                    val firstDevice = devices?.firstOrNull() as? JsonObject
                    gpuName = firstDevice?.get("name").asStringOrNull()
                        ?.substringAfter(":")?.trim()
                        ?: firstDevice?.get("name").asStringOrNull()
                    val vramBytes = firstDevice?.get("vram_total").asLongOrNull()
                    if (vramBytes != null && vramBytes > 0) {
                        vramGb = vramBytes / (1024.0 * 1024.0 * 1024.0)
                    }
                }

                // Check if ComfyUI-Lora-Manager /loras endpoint is reachable
                val loraOk = runCatching {
                    val loraReq = Request.Builder().url("$baseUrl/loras").get().build()
                    client.newCall(loraReq).execute().use { loraResp ->
                        loraResp.isSuccessful
                    }
                }.getOrDefault(false)

                ConnectionTestResult(
                    success = true,
                    latencyMs = latency,
                    gpuName = gpuName,
                    vramTotalGb = vramGb,
                    comfyVersion = comfyVersion,
                    loraManagerAvailable = loraOk
                )
            }
        } catch (e: Exception) {
            ConnectionTestResult(
                success = false,
                errorMessage = friendlyNetworkError(e)
            )
        }
    }

    suspend fun fetchWorkflows(profile: ServerProfile): Result<List<WorkflowEntry>> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 12L)
        val candidateUrls = listOf(
            "$baseUrl/api/userdata?dir=workflows&recurse=true&full_info=true",
            "$baseUrl/api/userdata?dir=workflows&recurse=true",
            "$baseUrl/userdata?dir=workflows&recurse=true"
        )

        var lastError: Throwable? = null
        for (url in candidateUrls) {
            try {
                val req = Request.Builder().url(url).get().build()
                client.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) {
                        lastError = IllegalStateException("HTTP ${resp.code}")
                        return@use
                    }
                    val body = resp.body?.string().orEmpty()
                    val element = json.parseToJsonElement(body)
                    val entries = parseWorkflowEntries(element)
                    return@withContext Result.success(entries)
                }
            } catch (e: Exception) {
                lastError = e
            }
        }
        Result.failure(lastError ?: IllegalStateException("无法获取工作流列表"))
    }

    suspend fun fetchWorkflowJson(profile: ServerProfile, workflowPath: String): Result<String> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 15L)
        val normalizedPath = if (workflowPath.startsWith("workflows/")) workflowPath else "workflows/$workflowPath"
        val encoded = URLEncoder.encode(normalizedPath, "UTF-8").replace("+", "%20")

        val urls = listOf(
            "$baseUrl/api/userdata/$encoded",
            "$baseUrl/userdata/$encoded"
        )
        var lastError: Throwable? = null
        for (url in urls) {
            try {
                val req = Request.Builder().url(url).get().build()
                client.newCall(req).execute().use { resp ->
                    if (resp.isSuccessful) {
                        val content = resp.body?.string().orEmpty()
                        if (content.isNotBlank()) {
                            return@withContext Result.success(content)
                        }
                    } else {
                        lastError = IllegalStateException("HTTP ${resp.code}")
                    }
                }
            } catch (e: Exception) {
                lastError = e
            }
        }
        Result.failure(lastError ?: IllegalStateException("加载工作流内容失败"))
    }

    suspend fun fetchHistory(profile: ServerProfile, maxItems: Int = 60): Result<List<GalleryItem>> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 15L)
        try {
            val req = Request.Builder().url("$baseUrl/history?max_items=$maxItems").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext Result.failure(IllegalStateException("HTTP ${resp.code}"))
                }
                val body = resp.body?.string().orEmpty()
                val root = json.parseToJsonElement(body).jsonObject
                val items = mutableListOf<GalleryItem>()

                // History JSON keys are prompt_id; iterate reversed so newest appear first
                val entries = root.entries.toList().reversed()
                for ((promptId, entryEl) in entries) {
                    val entryObj = entryEl as? JsonObject ?: continue
                    val outputs = entryObj["outputs"] as? JsonObject ?: continue
                    val meta = extractPromptMetadata(entryObj["prompt"])

                    for ((nodeId, nodeOutEl) in outputs) {
                        val nodeOut = nodeOutEl as? JsonObject ?: continue
                        val mediaLists = listOfNotNull(
                            nodeOut["images"] as? JsonArray,
                            nodeOut["gifs"] as? JsonArray
                        )
                        for (list in mediaLists) {
                            list.forEachIndexed { idx, imgEl ->
                                val imgObj = imgEl as? JsonObject ?: return@forEachIndexed
                                val filename = imgObj["filename"].asStringOrNull() ?: return@forEachIndexed
                                val subfolder = imgObj["subfolder"].asStringOrNull().orEmpty()
                                val type = imgObj["type"].asStringOrNull() ?: "output"

                                // Skip temporary previews if real output images exist, or include all output/temp cleanly
                                if (type == "temp") return@forEachIndexed

                                val url = Uri.parse("$baseUrl/view").buildUpon()
                                    .appendQueryParameter("filename", filename)
                                    .appendQueryParameter("subfolder", subfolder)
                                    .appendQueryParameter("type", type)
                                    .build()
                                    .toString()

                                items.add(
                                    GalleryItem(
                                        id = "${promptId}_${nodeId}_${idx}_$filename",
                                        promptId = promptId,
                                        filename = filename,
                                        subfolder = subfolder,
                                        type = type,
                                        imageUrl = url,
                                        sourceType = GallerySourceType.COMFY_HISTORY,
                                        positivePrompt = meta.positivePrompt,
                                        negativePrompt = meta.negativePrompt,
                                        modelName = meta.modelName,
                                        lorasUsed = meta.lorasUsed,
                                        steps = meta.steps,
                                        cfg = meta.cfg,
                                        sampler = meta.sampler,
                                        seed = meta.seed,
                                        nodeCount = meta.nodeCount
                                    )
                                )
                            }
                        }
                    }
                }
                Result.success(items)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun interruptGeneration(profile: ServerProfile): Boolean = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 8L)
        runCatching {
            val emptyBody = "{}".toRequestBody("application/json".toMediaType())
            val req = Request.Builder().url("$baseUrl/interrupt").post(emptyBody).build()
            client.newCall(req).execute().use { it.isSuccessful }
        }.getOrDefault(false)
    }

    suspend fun clearQueue(profile: ServerProfile): Boolean = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 8L)
        runCatching {
            val body = """{"clear":true}""".toRequestBody("application/json".toMediaType())
            val req = Request.Builder().url("$baseUrl/queue").post(body).build()
            client.newCall(req).execute().use { it.isSuccessful }
        }.getOrDefault(false)
    }

    suspend fun getQueueCounts(profile: ServerProfile): Pair<Int, Int> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 6L)
        runCatching {
            val req = Request.Builder().url("$baseUrl/queue").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@use -1 to -1
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()) as? JsonObject
                    ?: return@use -1 to -1
                val running = (root["queue_running"] as? JsonArray)?.size ?: 0
                val pending = (root["queue_pending"] as? JsonArray)?.size ?: 0
                running to pending
            }
        }.getOrDefault(-1 to -1)
    }

    suspend fun fetchRecentHistoryPromptIds(profile: ServerProfile, maxItems: Int = 10): Set<String> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 8L)
        runCatching {
            val req = Request.Builder().url("$baseUrl/history?max_items=$maxItems").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@use emptySet()
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()) as? JsonObject
                    ?: return@use emptySet()
                root.keys.toSet()
            }
        }.getOrDefault(emptySet())
    }

    suspend fun fetchPromptOutputImages(
        profile: ServerProfile,
        promptId: String?,
        ignorePromptIds: Set<String>? = null
    ): List<GeneratedImageRef> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 10L)
        val images = mutableListOf<GeneratedImageRef>()
        runCatching {
            val url = if (!promptId.isNullOrBlank()) {
                "$baseUrl/history/${URLEncoder.encode(promptId, "UTF-8")}"
            } else {
                "$baseUrl/history?max_items=6"
            }
            val req = Request.Builder().url(url).get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@use
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()) as? JsonObject ?: return@use
                val entries = root.entries.toList()
                if (entries.isEmpty()) return@use

                val chosen = (if (!promptId.isNullOrBlank()) {
                    entries.firstOrNull { it.key.equals(promptId, ignoreCase = true) }
                } else null)
                    ?: entries.lastOrNull { ignorePromptIds == null || !ignorePromptIds.contains(it.key) }
                    ?: return@use

                val entryObj = chosen.value as? JsonObject ?: return@use
                val outputs = entryObj["outputs"] as? JsonObject ?: return@use
                for ((_, nodeOutEl) in outputs) {
                    val nodeOut = nodeOutEl as? JsonObject ?: continue
                    listOfNotNull(nodeOut["images"] as? JsonArray, nodeOut["gifs"] as? JsonArray).forEach { arr ->
                        arr.forEach { el ->
                            val imgObj = el as? JsonObject ?: return@forEach
                            val fn = imgObj["filename"].asStringOrNull() ?: return@forEach
                            val sub = imgObj["subfolder"].asStringOrNull().orEmpty()
                            val tp = imgObj["type"].asStringOrNull() ?: "output"
                            images.add(GeneratedImageRef(fn, sub, tp))
                        }
                    }
                }
            }
        }
        images
    }

    fun buildViewImageUrl(profile: ServerProfile, filename: String, subfolder: String, type: String): String {
        val baseUrl = profile.baseUrl.trimEnd('/')
        return Uri.parse("$baseUrl/view").buildUpon()
            .appendQueryParameter("filename", filename)
            .appendQueryParameter("subfolder", subfolder)
            .appendQueryParameter("type", type.ifBlank { "output" })
            .build()
            .toString()
    }

    suspend fun fetchNodeObjectInfo(profile: ServerProfile, classType: String): Result<JsonObject> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 10L)
        try {
            val encoded = URLEncoder.encode(classType, "UTF-8").replace("+", "%20")
            val req = Request.Builder().url("$baseUrl/object_info/$encoded").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext Result.failure(IllegalStateException("HTTP ${resp.code}"))
                }
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()) as? JsonObject
                    ?: return@withContext Result.failure(IllegalStateException("Invalid object_info"))
                val nodeObj = (root[classType] as? JsonObject)
                    ?: (root.values.firstOrNull() as? JsonObject)
                    ?: return@withContext Result.failure(IllegalStateException("Missing node def"))
                Result.success(nodeObj)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun queuePrompt(
        profile: ServerProfile,
        promptObject: JsonObject,
        clientId: String
    ): Result<String> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 20L)
        try {
            val payload = buildJsonObject {
                put("prompt", promptObject)
                put("client_id", clientId)
            }.toString()
            val req = Request.Builder()
                .url("$baseUrl/prompt")
                .post(payload.toRequestBody("application/json; charset=utf-8".toMediaType()))
                .build()
            client.newCall(req).execute().use { resp ->
                val bodyStr = resp.body?.string().orEmpty()
                val root = runCatching { json.parseToJsonElement(bodyStr) as? JsonObject }.getOrNull()
                if (!resp.isSuccessful) {
                    val errMsg = (root?.get("error") as? JsonObject)?.get("message").asStringOrNull()
                        ?: root?.get("error").asStringOrNull()
                        ?: "提交生成失败 (HTTP ${resp.code})"
                    return@withContext Result.failure(IllegalStateException(errMsg))
                }
                val promptId = root?.get("prompt_id").asStringOrNull().orEmpty()
                if (promptId.isBlank()) {
                    return@withContext Result.failure(IllegalStateException("服务器未返回 prompt_id"))
                }
                Result.success(promptId)
            }
        } catch (e: Exception) {
            Result.failure(IllegalStateException(friendlyNetworkError(e), e))
        }
    }

    suspend fun uploadImage(
        profile: ServerProfile,
        bytes: ByteArray,
        filename: String
    ): Result<String> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 25L)
        try {
            val safeName = filename.ifBlank { "upload_${System.currentTimeMillis()}.png" }
            val mime = when {
                safeName.endsWith(".jpg", true) || safeName.endsWith(".jpeg", true) -> "image/jpeg"
                safeName.endsWith(".webp", true) -> "image/webp"
                else -> "image/png"
            }
            val multipart = MultipartBody.Builder()
                .setType(MultipartBody.FORM)
                .addFormDataPart("image", safeName, bytes.toRequestBody(mime.toMediaType()))
                .addFormDataPart("overwrite", "true")
                .build()
            val req = Request.Builder()
                .url("$baseUrl/upload/image")
                .post(multipart)
                .build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext Result.failure(IllegalStateException("上传图片失败 HTTP ${resp.code}"))
                }
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()) as? JsonObject
                val name = root?.get("name").asStringOrNull() ?: safeName
                val subfolder = root?.get("subfolder").asStringOrNull().orEmpty()
                val full = if (subfolder.isNotBlank()) "$subfolder/$name" else name
                Result.success(full)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun fetchPromptOutputUrls(profile: ServerProfile, promptId: String): Result<List<String>> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            val req = Request.Builder().url("$baseUrl/history/$promptId").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@withContext Result.failure(IllegalStateException("HTTP ${resp.code}"))
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()) as? JsonObject
                    ?: return@withContext Result.success(emptyList())
                val entry = root[promptId] as? JsonObject ?: return@withContext Result.success(emptyList())
                val outputs = entry["outputs"] as? JsonObject ?: return@withContext Result.success(emptyList())
                val urls = mutableListOf<String>()
                for ((_, nodeOutEl) in outputs) {
                    val nodeOut = nodeOutEl as? JsonObject ?: continue
                    val list = (nodeOut["images"] as? JsonArray) ?: (nodeOut["gifs"] as? JsonArray) ?: continue
                    for (imgEl in list) {
                        val imgObj = imgEl as? JsonObject ?: continue
                        val filename = imgObj["filename"].asStringOrNull() ?: continue
                        val subfolder = imgObj["subfolder"].asStringOrNull().orEmpty()
                        val type = imgObj["type"].asStringOrNull() ?: "output"
                        val url = Uri.parse("$baseUrl/view").buildUpon()
                            .appendQueryParameter("filename", filename)
                            .appendQueryParameter("subfolder", subfolder)
                            .appendQueryParameter("type", type)
                            .build()
                            .toString()
                        urls.add(url)
                    }
                }
                Result.success(urls)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun downloadBytes(profile: ServerProfile, url: String): Result<ByteArray> = withContext(Dispatchers.IO) {
        val client = buildOkHttpClient(profile, timeoutSeconds = 30L)
        try {
            val req = Request.Builder().url(url).get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext Result.failure(IllegalStateException("下载失败 HTTP ${resp.code}"))
                }
                val bytes = resp.body?.bytes() ?: return@withContext Result.failure(IllegalStateException("空图片数据"))
                Result.success(bytes)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private fun parseWorkflowEntries(element: JsonElement): List<WorkflowEntry> {
        val list = mutableListOf<WorkflowEntry>()
        val array = element as? JsonArray ?: return emptyList()
        for (item in array) {
            when (item) {
                is JsonPrimitive -> {
                    val path = item.contentOrNull ?: continue
                    if (path.endsWith(".json", ignoreCase = true)) {
                        list.add(buildWorkflowEntry(path = path))
                    }
                }
                is JsonObject -> {
                    val path = item["path"].asStringOrNull()
                        ?: item["name"].asStringOrNull()
                        ?: continue
                    if (path.endsWith(".json", ignoreCase = true)) {
                        val size = item["size"].asLongOrNull() ?: 0L
                        val modified = item["modified"].asLongOrNull() ?: 0L
                        list.add(buildWorkflowEntry(path = path, size = size, modified = modified))
                    }
                }
                else -> Unit
            }
        }
        // Sort: Native ComfyUI App Builder apps first, then newest modified, then alphabetically
        return list.sortedWith(
            compareByDescending<WorkflowEntry> { it.isNativeApp }
                .thenByDescending { it.modifiedAt }
                .thenBy { it.displayName.lowercase() }
        )
    }

    private fun buildWorkflowEntry(path: String, size: Long = 0L, modified: Long = 0L): WorkflowEntry {
        val cleanPath = path.removePrefix("workflows/").removePrefix("/")
        val isApp = cleanPath.endsWith(".app.json", ignoreCase = true) ||
            cleanPath.contains("/apps/", ignoreCase = true) ||
            cleanPath.startsWith("apps/", ignoreCase = true)
        val folder = cleanPath.substringBeforeLast('/', "")
        val fileName = cleanPath.substringAfterLast('/')
        val display = fileName
            .removeSuffix(".app.json")
            .removeSuffix(".json")
        return WorkflowEntry(
            path = cleanPath,
            displayName = display,
            folder = folder,
            isNativeApp = isApp,
            sizeBytes = size,
            modifiedAt = modified
        )
    }

    private data class ExtractedMeta(
        val positivePrompt: String = "",
        val negativePrompt: String = "",
        val modelName: String = "",
        val lorasUsed: List<String> = emptyList(),
        val steps: String = "",
        val cfg: String = "",
        val sampler: String = "",
        val seed: String = "",
        val nodeCount: Int = 0
    )

    private fun extractPromptMetadata(promptElement: JsonElement?): ExtractedMeta {
        // ComfyUI history prompt is a tuple array: [number, prompt_id, prompt_graph_obj, extra_data, outputs_to_execute]
        val promptTuple = promptElement as? JsonArray ?: return ExtractedMeta()
        val graphObj = promptTuple.getOrNull(2) as? JsonObject ?: return ExtractedMeta()

        val prompts = mutableListOf<String>()
        var modelName = ""
        val loras = linkedSetOf<String>()
        var steps = ""
        var cfg = ""
        var sampler = ""
        var seed = ""

        for ((_, nodeEl) in graphObj) {
            val node = nodeEl as? JsonObject ?: continue
            val classType = node["class_type"].asStringOrNull().orEmpty()
            val inputs = node["inputs"] as? JsonObject ?: continue

            // Extract model name (safely ignore linked JsonArray inputs like ["12", 0]!)
            if (modelName.isEmpty()) {
                val ckpt = inputs["ckpt_name"].asStringOrNull()
                    ?: inputs["unet_name"].asStringOrNull()
                    ?: inputs["model_name"].asStringOrNull()
                if (!ckpt.isNullOrBlank()) {
                    modelName = ckpt.substringAfterLast('/').substringAfterLast('\\')
                }
            }

            // Extract prompt texts
            if (classType.contains("CLIPTextEncode", ignoreCase = true) ||
                classType.contains("Prompt", ignoreCase = true) ||
                classType.contains("Text", ignoreCase = true)
            ) {
                val text = inputs["text"].asStringOrNull()
                    ?: inputs["prompt"].asStringOrNull()
                    ?: inputs["string"].asStringOrNull()
                if (!text.isNullOrBlank() && text.length > 2) {
                    prompts.add(text.trim())
                }
            }

            // Extract LoRAs (Standard LoraLoader & ComfyUI-Lora-Manager nodes!)
            if (classType.contains("Lora", ignoreCase = true)) {
                val singleLora = inputs["lora_name"].asStringOrNull()
                if (!singleLora.isNullOrBlank() && singleLora != "None") {
                    loras.add(singleLora.substringAfterLast('/').substringAfterLast('\\'))
                }
                val loraText = inputs["text"].asStringOrNull()
                if (!loraText.isNullOrBlank()) {
                    Regex("<lora:([^:>]+)").findAll(loraText).forEach { m ->
                        loras.add(m.groupValues[1])
                    }
                }
                val lorasField = inputs["loras"]
                if (lorasField is JsonObject) {
                    val inner = lorasField["__value__"] as? JsonArray
                    inner?.forEach { item ->
                        val obj = item as? JsonObject ?: return@forEach
                        val active = obj["active"].asStringOrNull() != "false"
                        val name = obj["name"].asStringOrNull()
                        if (active && !name.isNullOrBlank()) loras.add(name)
                    }
                } else if (lorasField is JsonArray) {
                    lorasField.forEach { item ->
                        val obj = item as? JsonObject ?: return@forEach
                        val active = obj["active"].asStringOrNull() != "false"
                        val name = obj["name"].asStringOrNull()
                        if (active && !name.isNullOrBlank()) loras.add(name)
                    }
                }
            }

            // Extract KSampler params (safely ignore linked JsonArray inputs!)
            if (classType.contains("Sampler", ignoreCase = true)) {
                if (steps.isEmpty()) steps = inputs["steps"].asStringOrNull().orEmpty()
                if (cfg.isEmpty()) cfg = inputs["cfg"].asStringOrNull().orEmpty()
                if (sampler.isEmpty()) sampler = inputs["sampler_name"].asStringOrNull().orEmpty()
                if (seed.isEmpty()) {
                    seed = inputs["seed"].asStringOrNull()
                        ?: inputs["noise_seed"].asStringOrNull()
                        ?: ""
                }
            }
        }

        val positive = prompts.firstOrNull().orEmpty()
        val negative = prompts.getOrNull(1).orEmpty()

        return ExtractedMeta(
            positivePrompt = positive,
            negativePrompt = negative,
            modelName = modelName,
            lorasUsed = loras.toList(),
            steps = steps,
            cfg = cfg,
            sampler = sampler,
            seed = seed,
            nodeCount = graphObj.size
        )
    }

    private fun friendlyNetworkError(e: Exception): String {
        val msg = e.message.orEmpty()
        return when {
            msg.contains("ECONNREFUSED", true) || msg.contains("Connection refused", true) ->
                "连接被拒绝：请确认电脑已启动 ComfyUI，且启动参数包含 --listen 0.0.0.0"
            msg.contains("timeout", true) || msg.contains("timed out", true) ->
                "连接超时：请检查手机与电脑是否在同一局域网，以及 Windows 防火墙是否放行 8188 端口"
            msg.contains("UnknownHost", true) || msg.contains("Unable to resolve host", true) ->
                "无法解析域名或 IP，请检查 URL 拼写"
            msg.contains("SSL", true) || msg.contains("CertPath", true) || msg.contains("Handshake", true) ->
                "HTTPS 证书校验失败：如使用自签名证书，请开启「信任自签名证书」"
            else -> "连接失败：${msg.ifBlank { e.javaClass.simpleName }}"
        }
    }

    @SuppressLint("TrustAllX509TrustManager", "CustomX509TrustManager")
    private fun applyTrustAllSsl(builder: OkHttpClient.Builder) {
        val trustManager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) = Unit
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        val sslContext = SSLContext.getInstance("TLS").apply {
            init(null, arrayOf<TrustManager>(trustManager), SecureRandom())
        }
        builder.sslSocketFactory(sslContext.socketFactory, trustManager)
        builder.hostnameVerifier { _, _ -> true }
    }
}
