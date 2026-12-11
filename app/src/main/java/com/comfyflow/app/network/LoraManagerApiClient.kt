package com.comfyflow.app.network

import android.net.Uri
import com.comfyflow.app.data.BaseModelFilterOption
import com.comfyflow.app.data.LoraCategory
import com.comfyflow.app.data.LoraModelItem
import com.comfyflow.app.data.LoraPageResult
import com.comfyflow.app.data.LoraSortOption
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.WorkflowTargetNode
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.buildJsonArray
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.floatOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonArray
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import kotlinx.serialization.json.longOrNull
import kotlinx.serialization.json.put
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import java.net.URLEncoder

class LoraManagerApiClient(
    private val comfyApiClient: ComfyApiClient
) {
    private val json = Json {
        ignoreUnknownKeys = true
        isLenient = true
    }
    private val jsonMediaType = "application/json; charset=utf-8".toMediaType()

    suspend fun fetchModelsPage(
        profile: ServerProfile,
        category: LoraCategory,
        page: Int = 1,
        pageSize: Int = 36,
        sortBy: LoraSortOption = LoraSortOption.DATE_DESC,
        folder: String? = null,
        search: String = "",
        baseModel: String? = null,
        favoritesOnly: Boolean = false
    ): Result<LoraPageResult> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 18L)
        try {
            val uriBuilder = Uri.parse("$baseUrl/api/lm/${category.apiPrefix}/list").buildUpon()
                .appendQueryParameter("page", page.toString())
                .appendQueryParameter("page_size", pageSize.toString())
                .appendQueryParameter("sort_by", sortBy.apiValue)

            if (!folder.isNullOrBlank()) {
                uriBuilder.appendQueryParameter("folder", folder)
                uriBuilder.appendQueryParameter("recursive", "true")
            }
            if (search.isNotBlank()) {
                uriBuilder.appendQueryParameter("search", search.trim())
                uriBuilder.appendQueryParameter("search_filename", "true")
                uriBuilder.appendQueryParameter("search_modelname", "true")
                uriBuilder.appendQueryParameter("search_tags", "true")
                uriBuilder.appendQueryParameter("search_trigger_words", "true")
            }
            if (!baseModel.isNullOrBlank()) {
                uriBuilder.appendQueryParameter("base_model", baseModel)
            }
            if (favoritesOnly) {
                uriBuilder.appendQueryParameter("favorites_only", "true")
            }

            val req = Request.Builder().url(uriBuilder.build().toString()).get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    val hint = if (resp.code == 404) {
                        "未找到 ComfyUI-Lora-Manager API，请确认已安装最新插件"
                    } else {
                        "加载模型列表失败 (HTTP ${resp.code})"
                    }
                    return@withContext Result.failure(IllegalStateException(hint))
                }

                val body = resp.body?.string().orEmpty()
                val root = json.parseToJsonElement(body).jsonObject
                val itemsArr = root["items"] as? JsonArray ?: JsonArray(emptyList())
                val total = root["total"]?.jsonPrimitive?.intOrNull ?: itemsArr.size
                val currentPage = root["page"]?.jsonPrimitive?.intOrNull ?: page
                val totalPages = root["total_pages"]?.jsonPrimitive?.intOrNull ?: 1

                val parsed = itemsArr.mapIndexedNotNull { index, el ->
                    val obj = el as? JsonObject ?: return@mapIndexedNotNull null
                    parseModelItem(baseUrl, category, obj, index)
                }

                Result.success(
                    LoraPageResult(
                        items = parsed,
                        total = total,
                        page = currentPage,
                        totalPages = totalPages,
                        hasMore = currentPage < totalPages
                    )
                )
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun fetchFolders(
        profile: ServerProfile,
        category: LoraCategory
    ): Result<List<String>> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            val req = Request.Builder().url("$baseUrl/api/lm/${category.apiPrefix}/folders?include_empty=true").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@withContext Result.failure(IllegalStateException("HTTP ${resp.code}"))
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()).jsonObject
                val foldersArr = root["folders"] as? JsonArray ?: JsonArray(emptyList())
                val list = foldersArr.mapNotNull { it.jsonPrimitive.contentOrNull?.takeIf { s -> s.isNotBlank() } }
                    .distinct()
                    .sorted()
                Result.success(list)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun fetchBaseModels(
        profile: ServerProfile,
        category: LoraCategory
    ): Result<List<BaseModelFilterOption>> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            val req = Request.Builder().url("$baseUrl/api/lm/${category.apiPrefix}/base-models?limit=30").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@withContext Result.failure(IllegalStateException("HTTP ${resp.code}"))
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()).jsonObject
                val arr = root["base_models"] as? JsonArray ?: JsonArray(emptyList())
                val result = arr.mapNotNull { el ->
                    when (el) {
                        is JsonPrimitive -> el.contentOrNull?.takeIf { it.isNotBlank() }?.let { BaseModelFilterOption(it) }
                        is JsonObject -> {
                            val name = el["name"]?.jsonPrimitive?.contentOrNull
                                ?: el["base_model"]?.jsonPrimitive?.contentOrNull
                                ?: return@mapNotNull null
                            val count = el["count"]?.jsonPrimitive?.intOrNull ?: 0
                            BaseModelFilterOption(name, count)
                        }
                        else -> null
                    }
                }
                Result.success(result)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun triggerScan(
        profile: ServerProfile,
        category: LoraCategory
    ): Result<Boolean> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 30L)
        try {
            val req = Request.Builder().url("$baseUrl/api/lm/${category.apiPrefix}/scan").get().build()
            client.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) Result.success(true)
                else Result.failure(IllegalStateException("刷新扫描失败 HTTP ${resp.code}"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun toggleFavorite(
        profile: ServerProfile,
        item: LoraModelItem,
        newFavorite: Boolean
    ): Result<Boolean> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            val payload = buildJsonObject {
                put("file_path", item.filePath)
                put("favorite", newFavorite)
            }.toString()
            val req = Request.Builder()
                .url("$baseUrl/api/lm/${item.category.apiPrefix}/save-metadata")
                .post(payload.toRequestBody(jsonMediaType))
                .build()
            client.newCall(req).execute().use { resp ->
                if (resp.isSuccessful) Result.success(true)
                else Result.failure(IllegalStateException("更新收藏失败 HTTP ${resp.code}"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun fetchWorkflowRegistry(profile: ServerProfile): Result<List<WorkflowTargetNode>> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 10L)
        try {
            val req = Request.Builder().url("$baseUrl/api/lm/get-registry").get().build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) {
                    return@withContext Result.failure(IllegalStateException("无法获取工作流节点注册表 (HTTP ${resp.code})"))
                }
                val root = json.parseToJsonElement(resp.body?.string().orEmpty()).jsonObject
                val ok = root["success"]?.jsonPrimitive?.booleanOrNull ?: false
                if (!ok) {
                    val err = root["error"]?.jsonPrimitive?.contentOrNull.orEmpty()
                    val friendly = when (err) {
                        "Empty Registry" -> "当前工作流未检测到支持接收的节点（请先在「应用」页打开包含 Lora Loader / Lora Stacker 等节点的工作流）"
                        "Standalone Mode Active" -> "ComfyUI 正处于独立模式，无法直接通信"
                        else -> err.ifBlank { "工作流尚未就绪" }
                    }
                    return@withContext Result.failure(IllegalStateException(friendly))
                }
                val nodesObj = root["data"]?.jsonObject?.get("nodes") as? JsonObject ?: JsonObject(emptyMap())
                val targets = mutableListOf<WorkflowTargetNode>()
                for ((key, el) in nodesObj) {
                    val node = el as? JsonObject ?: continue
                    val excluded = node["exclude_send"]?.jsonPrimitive?.booleanOrNull == true
                    val mode = node["mode"]?.jsonPrimitive?.intOrNull ?: 0
                    if (excluded || mode != 0) continue

                    val caps = node["capabilities"] as? JsonObject
                    val supportsLora = caps?.get("supports_lora")?.jsonPrimitive?.booleanOrNull == true ||
                        ((node["type"]?.jsonPrimitive?.intOrNull ?: 0) > 0)
                    val hasTextWidget = caps?.get("has_text_widget")?.jsonPrimitive?.booleanOrNull == true
                    val widgetNames = (caps?.get("widget_names") as? JsonArray
                        ?: node["widget_names"] as? JsonArray)
                        ?.mapNotNull { it.jsonPrimitive.contentOrNull }
                        .orEmpty()

                    val idPrim = node["id"]?.jsonPrimitive ?: node["node_id"]?.jsonPrimitive
                    val nodeIdRaw = idPrim?.contentOrNull ?: key.substringAfter(':')
                    val nodeIdNum = nodeIdRaw.toLongOrNull()
                    val graphId = node["graph_id"]?.jsonPrimitive?.contentOrNull
                    val title = node["title"]?.jsonPrimitive?.contentOrNull
                        ?: node["comfy_class"]?.jsonPrimitive?.contentOrNull
                        ?: "节点 #$nodeIdRaw"
                    val comfyClass = node["comfy_class"]?.jsonPrimitive?.contentOrNull
                        ?: node["type_name"]?.jsonPrimitive?.contentOrNull
                        ?: ""

                    targets.add(
                        WorkflowTargetNode(
                            registryKey = key,
                            nodeIdRaw = nodeIdRaw,
                            nodeIdNumeric = nodeIdNum,
                            graphId = graphId,
                            title = title,
                            comfyClass = comfyClass,
                            supportsLora = supportsLora,
                            hasTextWidget = hasTextWidget,
                            widgetNames = widgetNames
                        )
                    )
                }
                Result.success(targets)
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun sendLoraToWorkflow(
        profile: ServerProfile,
        loraSyntax: String,
        replaceMode: Boolean,
        targetNodes: List<WorkflowTargetNode>
    ): Result<Boolean> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            val payload = buildJsonObject {
                put("lora_code", loraSyntax)
                put("mode", if (replaceMode) "replace" else "append")
                if (targetNodes.isNotEmpty()) {
                    put("node_ids", buildNodeRefsJson(targetNodes))
                }
            }.toString()

            val req = Request.Builder()
                .url("$baseUrl/api/lm/update-lora-code")
                .post(payload.toRequestBody(jsonMediaType))
                .build()

            client.newCall(req).execute().use { resp ->
                val body = resp.body?.string().orEmpty()
                if (!resp.isSuccessful) {
                    return@withContext Result.failure(IllegalStateException("发送失败 HTTP ${resp.code}"))
                }
                val ok = runCatching {
                    json.parseToJsonElement(body).jsonObject["success"]?.jsonPrimitive?.booleanOrNull
                }.getOrNull() ?: true
                if (ok) Result.success(true)
                else Result.failure(IllegalStateException("工作流未接收该 LoRA，请先确认已打开工作流"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun sendTextToWorkflow(
        profile: ServerProfile,
        text: String,
        targetNodes: List<WorkflowTargetNode>,
        replaceMode: Boolean = false
    ): Result<Boolean> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            val payload = buildJsonObject {
                put("action", "inject_text")
                put("value", text)
                put("mode", if (replaceMode) "replace" else "append")
                put("node_ids", buildNodeRefsJson(targetNodes))
            }.toString()

            val req = Request.Builder()
                .url("$baseUrl/api/lm/update-node-widget")
                .post(payload.toRequestBody(jsonMediaType))
                .build()

            client.newCall(req).execute().use { resp ->
                val body = resp.body?.string().orEmpty()
                if (!resp.isSuccessful) return@withContext Result.failure(IllegalStateException("发送失败 HTTP ${resp.code}"))
                val ok = runCatching {
                    json.parseToJsonElement(body).jsonObject["success"]?.jsonPrimitive?.booleanOrNull
                }.getOrNull() ?: true
                if (ok) Result.success(true) else Result.failure(IllegalStateException("写入提示词节点失败"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    suspend fun sendCheckpointToWorkflow(
        profile: ServerProfile,
        item: LoraModelItem,
        targetNodes: List<WorkflowTargetNode>,
        widgetName: String
    ): Result<Boolean> = withContext(Dispatchers.IO) {
        val baseUrl = profile.baseUrl.trimEnd('/')
        val client = comfyApiClient.buildOkHttpClient(profile, timeoutSeconds = 12L)
        try {
            // Resolve ComfyUI relative path for checkpoint/unet
            val relativePath = resolveRelativePath(client, baseUrl, item)
            val payload = buildJsonObject {
                put("widget_name", widgetName)
                put("value", relativePath)
                put("node_ids", buildNodeRefsJson(targetNodes))
            }.toString()

            val req = Request.Builder()
                .url("$baseUrl/api/lm/update-node-widget")
                .post(payload.toRequestBody(jsonMediaType))
                .build()

            client.newCall(req).execute().use { resp ->
                val body = resp.body?.string().orEmpty()
                if (!resp.isSuccessful) return@withContext Result.failure(IllegalStateException("发送失败 HTTP ${resp.code}"))
                val ok = runCatching {
                    json.parseToJsonElement(body).jsonObject["success"]?.jsonPrimitive?.booleanOrNull
                }.getOrNull() ?: true
                if (ok) Result.success(true) else Result.failure(IllegalStateException("切换模型节点失败"))
            }
        } catch (e: Exception) {
            Result.failure(e)
        }
    }

    private fun resolveRelativePath(client: okhttp3.OkHttpClient, baseUrl: String, item: LoraModelItem): String {
        val fileLeaf = item.filePath.substringAfterLast('/').substringAfterLast('\\')
        val searchTerm = fileLeaf.replace(Regex("\\.(safetensors|ckpt|pt|bin)$", RegexOption.IGNORE_CASE), "")
        return runCatching {
            val encoded = URLEncoder.encode(searchTerm, "UTF-8")
            val req = Request.Builder()
                .url("$baseUrl/api/lm/${item.category.apiPrefix}/relative-paths?search=$encoded&limit=10")
                .get()
                .build()
            client.newCall(req).execute().use { resp ->
                if (!resp.isSuccessful) return@use null
                val arr = json.parseToJsonElement(resp.body?.string().orEmpty())
                    .jsonObject["relative_paths"] as? JsonArray
                val list = arr?.mapNotNull { it.jsonPrimitive.contentOrNull }.orEmpty()
                list.firstOrNull { it.endsWith(fileLeaf, ignoreCase = true) } ?: list.firstOrNull()
            }
        }.getOrNull() ?: if (item.folder.isNotBlank()) "${item.folder}/$fileLeaf" else fileLeaf
    }

    private fun buildNodeRefsJson(targetNodes: List<WorkflowTargetNode>) = buildJsonArray {
        targetNodes.forEach { node ->
            add(
                buildJsonObject {
                    if (node.nodeIdNumeric != null) {
                        put("node_id", node.nodeIdNumeric)
                    } else {
                        put("node_id", node.nodeIdRaw)
                    }
                    if (!node.graphId.isNullOrBlank()) {
                        put("graph_id", node.graphId)
                    }
                }
            )
        }
    }

    private fun parseModelItem(
        baseUrl: String,
        category: LoraCategory,
        obj: JsonObject,
        fallbackIndex: Int
    ): LoraModelItem {
        val fileName = obj["file_name"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val modelName = obj["model_name"]?.jsonPrimitive?.contentOrNull?.takeIf { it.isNotBlank() } ?: fileName
        val filePath = obj["file_path"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val folder = obj["folder"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val rawPreview = obj["preview_url"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val fullPreviewUrl = when {
            rawPreview.isBlank() -> ""
            rawPreview.startsWith("http://", true) || rawPreview.startsWith("https://", true) -> rawPreview
            rawPreview.startsWith("/") -> "$baseUrl$rawPreview"
            else -> "$baseUrl/$rawPreview"
        }

        val baseModel = obj["base_model"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val subType = obj["sub_type"]?.jsonPrimitive?.contentOrNull.orEmpty()
        val favorite = obj["favorite"]?.jsonPrimitive?.booleanOrNull ?: false
        val usageCount = obj["usage_count"]?.jsonPrimitive?.intOrNull ?: 0
        val fileSize = obj["file_size"]?.jsonPrimitive?.longOrNull ?: 0L
        val notes = obj["notes"]?.jsonPrimitive?.contentOrNull.orEmpty()

        val tags = (obj["tags"] as? JsonArray)
            ?.mapNotNull { it.jsonPrimitive.contentOrNull }
            .orEmpty()

        // Parse default strength & clip_strength from usage_tips JSON string
        var defaultStrength = 1.0f
        var defaultClipStrength: Float? = null
        val usageTipsRaw = obj["usage_tips"]?.jsonPrimitive?.contentOrNull.orEmpty()
        if (usageTipsRaw.startsWith("{")) {
            runCatching {
                val tipsObj = json.parseToJsonElement(usageTipsRaw).jsonObject
                tipsObj["strength"]?.jsonPrimitive?.contentOrNull?.toFloatOrNull()?.let {
                    defaultStrength = it
                }
                val clipVal = (tipsObj["clip_strength"] ?: tipsObj["clipStrength"])
                    ?.jsonPrimitive?.contentOrNull?.toFloatOrNull()
                if (clipVal != null) defaultClipStrength = clipVal
            }
        }

        // Parse trigger words from civitai.trainedWords
        val trainedWords = mutableListOf<String>()
        val civitaiObj = obj["civitai"] as? JsonObject
        val twArr = civitaiObj?.get("trainedWords") as? JsonArray
        twArr?.forEach { el ->
            val raw = el.jsonPrimitive.contentOrNull?.trim().orEmpty()
            if (raw.isNotBlank()) trainedWords.add(raw)
        }

        return LoraModelItem(
            id = filePath.ifBlank { "${category.apiPrefix}_${fileName}_$fallbackIndex" },
            modelName = modelName,
            fileName = fileName,
            filePath = filePath,
            folder = folder,
            previewUrl = fullPreviewUrl,
            baseModel = baseModel,
            subType = subType,
            favorite = favorite,
            usageCount = usageCount,
            fileSizeBytes = fileSize,
            defaultStrength = defaultStrength,
            defaultClipStrength = defaultClipStrength,
            trainedWords = trainedWords.distinct(),
            tags = tags,
            notes = notes,
            category = category
        )
    }
}
