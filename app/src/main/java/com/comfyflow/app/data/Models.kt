package com.comfyflow.app.data

import kotlinx.serialization.Serializable
import java.util.UUID

@Serializable
enum class AuthType {
    NONE,
    BASIC,
    BEARER
}

@Serializable
enum class ThemeMode {
    DARK,
    LIGHT,
    SYSTEM
}

@Serializable
data class HeaderPair(
    val key: String,
    val value: String
)

@Serializable
data class ServerProfile(
    val id: String = UUID.randomUUID().toString(),
    val name: String = "我的电脑 ComfyUI",
    val baseUrl: String = "",
    val authType: AuthType = AuthType.NONE,
    val username: String = "",
    val password: String = "",
    val bearerToken: String = "",
    val customHeaders: List<HeaderPair> = emptyList(),
    val trustSelfSignedSsl: Boolean = false,
    val lastLatencyMs: Long? = null,
    val gpuName: String? = null,
    val loraManagerDetected: Boolean = false,
    val lastUsedAt: Long = System.currentTimeMillis()
) {
    fun buildAuthHeaders(): Map<String, String> {
        val map = linkedMapOf<String, String>()
        when (authType) {
            AuthType.BASIC -> {
                if (username.isNotBlank() || password.isNotBlank()) {
                    val encoded = android.util.Base64.encodeToString(
                        "$username:$password".toByteArray(Charsets.UTF_8),
                        android.util.Base64.NO_WRAP
                    )
                    map["Authorization"] = "Basic $encoded"
                }
            }
            AuthType.BEARER -> {
                if (bearerToken.isNotBlank()) {
                    map["Authorization"] = "Bearer ${bearerToken.trim()}"
                }
            }
            AuthType.NONE -> Unit
        }
        customHeaders.forEach { pair ->
            val k = pair.key.trim()
            if (k.isNotEmpty()) {
                map[k] = pair.value.trim()
            }
        }
        return map
    }

    fun lorasUrl(section: String = "loras"): String {
        val clean = baseUrl.trimEnd('/')
        val cleanSection = section.trim().trimStart('/').let {
            if (it.equals("recipes", ignoreCase = true)) "loras/recipes" else it
        }
        return "$clean/$cleanSection"
    }
}

@Serializable
enum class GallerySourceType {
    COMFY_HISTORY,
    SMB,
    FTP,
    WEBDAV
}

@Serializable
data class GallerySourceConfig(
    val sourceType: GallerySourceType = GallerySourceType.COMFY_HISTORY,
    val enableComfyHistory: Boolean = true,
    val enableSmb: Boolean = false,
    val enableFtp: Boolean = false,
    val enableWebDav: Boolean = false,
    val smbHost: String = "",
    val smbPort: Int = 445,
    val smbShare: String = "",
    val smbPath: String = "",
    val smbUsername: String = "",
    val smbPassword: String = "",
    val smbDomain: String = "",
    val ftpHost: String = "",
    val ftpPort: Int = 21,
    val ftpPath: String = "/",
    val ftpUsername: String = "anonymous",
    val ftpPassword: String = "",
    val ftpPassiveMode: Boolean = true,
    val webdavUrl: String = "",
    val webdavPath: String = "",
    val webdavUsername: String = "",
    val webdavPassword: String = "",
    val webdavTrustSelfSignedSsl: Boolean = false
) {
    fun isSourceEnabled(type: GallerySourceType): Boolean = when (type) {
        GallerySourceType.COMFY_HISTORY -> enableComfyHistory
        GallerySourceType.SMB -> enableSmb
        GallerySourceType.FTP -> enableFtp
        GallerySourceType.WEBDAV -> enableWebDav
    }

    fun enabledSources(): List<GallerySourceType> = buildList {
        if (enableComfyHistory) add(GallerySourceType.COMFY_HISTORY)
        if (enableSmb) add(GallerySourceType.SMB)
        if (enableFtp) add(GallerySourceType.FTP)
        if (enableWebDav) add(GallerySourceType.WEBDAV)
    }

    fun resolvedActiveSource(): GallerySourceType? {
        if (isSourceEnabled(sourceType)) return sourceType
        return enabledSources().firstOrNull()
    }
}

@Serializable
data class AppSettings(
    val themeMode: ThemeMode = ThemeMode.DARK,
    val autoSwitchAfterLoraSend: Boolean = false,
    val appModeAutoSwitchOutput: Boolean = true,
    val enableNotifications: Boolean = true,
    val preferAppModeOnLoad: Boolean = true,
    val fastStart: Boolean = true,
    val mobileUiPolish: Boolean = true,
    val workspaceCompactScale: Boolean = true,
    val autoCheckUpdates: Boolean = true,
    val skippedUpdateVersion: String = "",
    val loraSortBy: LoraSortOption = LoraSortOption.DATE_DESC,
    val galleryConfig: GallerySourceConfig = GallerySourceConfig()
)

enum class ConnectionStatus {
    DISCONNECTED,
    CONNECTING,
    CONNECTED,
    ERROR
}

data class ConnectionTestResult(
    val success: Boolean,
    val latencyMs: Long = 0L,
    val gpuName: String? = null,
    val vramTotalGb: Double? = null,
    val comfyVersion: String? = null,
    val loraManagerAvailable: Boolean = false,
    val errorMessage: String? = null
)

data class WorkflowEntry(
    val path: String,
    val displayName: String,
    val folder: String,
    val isNativeApp: Boolean,
    val sizeBytes: Long = 0L,
    val modifiedAt: Long = 0L
)

data class GenerationState(
    val connectionStatus: ConnectionStatus = ConnectionStatus.DISCONNECTED,
    val isGenerating: Boolean = false,
    val currentNodeId: String? = null,
    val currentNodeTitle: String? = null,
    val currentStep: Int = 0,
    val totalSteps: Int = 0,
    val queueRemaining: Int = 0,
    val activePromptId: String? = null,
    val previewImageBytes: ByteArray? = null,
    val lastCompletedPromptId: String? = null,
    val lastError: String? = null
) {
    val progressFraction: Float
        get() = if (totalSteps > 0) (currentStep.toFloat() / totalSteps.toFloat()).coerceIn(0f, 1f) else 0f

    override fun equals(other: Any?): Boolean {
        if (this === other) return true
        if (other !is GenerationState) return false
        return connectionStatus == other.connectionStatus &&
            isGenerating == other.isGenerating &&
            currentNodeId == other.currentNodeId &&
            currentNodeTitle == other.currentNodeTitle &&
            currentStep == other.currentStep &&
            totalSteps == other.totalSteps &&
            queueRemaining == other.queueRemaining &&
            activePromptId == other.activePromptId &&
            previewImageBytes.contentEquals(other.previewImageBytes) &&
            lastCompletedPromptId == other.lastCompletedPromptId &&
            lastError == other.lastError
    }

    override fun hashCode(): Int {
        var result = connectionStatus.hashCode()
        result = 31 * result + isGenerating.hashCode()
        result = 31 * result + (currentNodeId?.hashCode() ?: 0)
        result = 31 * result + (currentNodeTitle?.hashCode() ?: 0)
        result = 31 * result + currentStep
        result = 31 * result + totalSteps
        result = 31 * result + queueRemaining
        result = 31 * result + (activePromptId?.hashCode() ?: 0)
        result = 31 * result + (previewImageBytes?.contentHashCode() ?: 0)
        result = 31 * result + (lastCompletedPromptId?.hashCode() ?: 0)
        result = 31 * result + (lastError?.hashCode() ?: 0)
        return result
    }
}

data class GalleryItem(
    val id: String,
    val promptId: String,
    val filename: String,
    val subfolder: String,
    val type: String,
    val imageUrl: String,
    val sourceType: GallerySourceType = GallerySourceType.COMFY_HISTORY,
    val remotePath: String = "",
    val fileSizeBytes: Long = 0L,
    val modifiedAt: Long = 0L,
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

data class RemoteDirectoryEntry(
    val name: String,
    val fullPath: String
)

data class RemoteGalleryListing(
    val currentPath: String,
    val folders: List<RemoteDirectoryEntry>,
    val images: List<GalleryItem>
)

enum class BridgeActionType {
    LORA,
    WIDGET,
    WORKFLOW,
    IMAGE
}

data class LoraBridgeEvent(
    val actionType: BridgeActionType,
    val summary: String,
    val timestamp: Long = System.currentTimeMillis()
)

enum class AppTab(val label: String) {
    WORKSPACE("应用"),
    LORA_MANAGER("LoRA"),
    AUTO_BATCH("批量"),
    GALLERY("画廊"),
    SETTINGS("设置")
}

enum class LoraCategory(val apiPrefix: String, val label: String) {
    LORAS("loras", "LoRAs"),
    CHECKPOINTS("checkpoints", "模型"),
    EMBEDDINGS("embeddings", "词嵌入"),
    RECIPES("recipes", "Recipes")
}

@Serializable
enum class LoraSortOption(val apiValue: String, val label: String) {
    DATE_DESC("date:desc", "最新添加"),
    NAME_ASC("name:asc", "名称 A-Z"),
    NAME_DESC("name:desc", "名称 Z-A"),
    USAGE_DESC("usage:desc", "最常使用")
}

data class BaseModelFilterOption(
    val name: String,
    val count: Int = 0
)

data class LoraModelItem(
    val id: String,
    val modelName: String,
    val fileName: String,
    val filePath: String,
    val folder: String,
    val previewUrl: String,
    val baseModel: String,
    val subType: String,
    val favorite: Boolean,
    val usageCount: Int,
    val fileSizeBytes: Long,
    val defaultStrength: Float,
    val defaultClipStrength: Float?,
    val trainedWords: List<String>,
    val tags: List<String>,
    val notes: String,
    val category: LoraCategory,
    val triggerWordProfile: TriggerWordProfile? = null,
    val recipeSyntax: String = "",
    val recipeLoraCount: Int = 0
) {
    fun buildLoraSyntax(strength: Float, clipStrength: Float? = null): String {
        val cleanName = if (folder.isNotBlank()) "$folder/$fileName" else fileName
        val sStr = formatStrength(strength)
        return if (clipStrength != null) {
            "<lora:$cleanName:$sStr:${formatStrength(clipStrength)}>"
        } else {
            "<lora:$cleanName:$sStr>"
        }
    }

    fun buildEmbeddingSyntax(): String = "embedding:$fileName"

    companion object {
        fun formatStrength(value: Float): String {
            val rounded = (Math.round(value * 100f) / 100f)
            return if (rounded % 1f == 0f) {
                rounded.toInt().toString()
            } else {
                String.format(java.util.Locale.US, "%.2f", rounded).trimEnd('0').trimEnd('.')
            }
        }
    }
}

data class WorkflowTargetNode(
    val registryKey: String,
    val nodeIdRaw: String,
    val nodeIdNumeric: Long?,
    val graphId: String?,
    val title: String,
    val comfyClass: String,
    val supportsLora: Boolean,
    val hasTextWidget: Boolean,
    val widgetNames: List<String>
)

data class LoraPageResult(
    val items: List<LoraModelItem>,
    val total: Int,
    val page: Int,
    val totalPages: Int,
    val hasMore: Boolean
)

data class FolderTreeNode(
    val name: String,
    val fullPath: String,
    val depth: Int,
    val children: List<FolderTreeNode> = emptyList()
) {
    val hasChildren: Boolean get() = children.isNotEmpty()
}

data class VisibleFolderRow(
    val node: FolderTreeNode,
    val isExpanded: Boolean
)

object FolderTreeBuilder {

    private class MutableNode(
        val name: String,
        val fullPath: String,
        val depth: Int
    ) {
        val children = linkedMapOf<String, MutableNode>()

        fun freeze(): FolderTreeNode {
            val sortedChildren = children.values
                .sortedBy { it.name.lowercase() }
                .map { it.freeze() }
            return FolderTreeNode(
                name = name,
                fullPath = fullPath,
                depth = depth,
                children = sortedChildren
            )
        }
    }

    fun buildTree(rawPaths: List<String>): List<FolderTreeNode> {
        val roots = linkedMapOf<String, MutableNode>()
        for (raw in rawPaths) {
            val normalized = raw.replace('\\', '/').trim('/')
            if (normalized.isEmpty()) continue
            val segments = normalized.split('/').filter { it.isNotBlank() }
            if (segments.isEmpty()) continue

            var currentMap = roots
            val pathAcc = StringBuilder()
            segments.forEachIndexed { index, seg ->
                if (index > 0) pathAcc.append('/')
                pathAcc.append(seg)
                val fullPath = pathAcc.toString()
                val node = currentMap.getOrPut(seg) {
                    MutableNode(name = seg, fullPath = fullPath, depth = index)
                }
                currentMap = node.children
            }
        }
        return roots.values
            .sortedBy { it.name.lowercase() }
            .map { it.freeze() }
    }

    fun collectAllParentPaths(roots: List<FolderTreeNode>): Set<String> {
        val result = linkedSetOf<String>()
        fun walk(node: FolderTreeNode) {
            if (node.hasChildren) {
                result.add(node.fullPath)
                node.children.forEach { walk(it) }
            }
        }
        roots.forEach { walk(it) }
        return result
    }

    fun flattenVisible(
        roots: List<FolderTreeNode>,
        expandedPaths: Set<String>,
        searchQuery: String
    ): List<VisibleFolderRow> {
        val query = searchQuery.trim()
        val out = mutableListOf<VisibleFolderRow>()

        if (query.isEmpty()) {
            fun walk(node: FolderTreeNode) {
                val expanded = node.hasChildren && expandedPaths.contains(node.fullPath)
                out.add(VisibleFolderRow(node = node, isExpanded = expanded))
                if (expanded) {
                    node.children.forEach { walk(it) }
                }
            }
            roots.forEach { walk(it) }
            return out
        }

        // When searching, include every node that matches OR has a matching descendant, auto-expanding parent branches
        fun matchesOrHasMatch(node: FolderTreeNode): Boolean {
            if (node.name.contains(query, ignoreCase = true) ||
                node.fullPath.contains(query, ignoreCase = true)
            ) {
                return true
            }
            return node.children.any { matchesOrHasMatch(it) }
        }

        fun walkFiltered(node: FolderTreeNode) {
            if (!matchesOrHasMatch(node)) return
            val hasMatchingChild = node.children.any { matchesOrHasMatch(it) }
            out.add(VisibleFolderRow(node = node, isExpanded = hasMatchingChild))
            if (hasMatchingChild) {
                node.children.forEach { walkFiltered(it) }
            }
        }
        roots.forEach { walkFiltered(it) }
        return out
    }
}


