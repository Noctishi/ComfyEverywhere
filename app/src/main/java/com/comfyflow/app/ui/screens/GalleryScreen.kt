package com.comfyflow.app.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.CloudDone
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.ErrorOutline
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.PhotoLibrary
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import coil.ImageLoader
import coil.compose.AsyncImage
import com.comfyflow.app.data.GalleryItem
import com.comfyflow.app.data.GallerySourceConfig
import com.comfyflow.app.data.GallerySourceType
import com.comfyflow.app.data.RemoteDirectoryEntry
import com.comfyflow.app.network.RemoteImageRequest
import com.comfyflow.app.ui.theme.LocalComfyColors
import kotlinx.coroutines.launch

@Composable
fun GalleryScreen(
    items: List<GalleryItem>,
    folders: List<RemoteDirectoryEntry>,
    currentPath: String,
    galleryConfig: GallerySourceConfig,
    isLoading: Boolean,
    errorMessage: String?,
    imageLoader: ImageLoader,
    onRefresh: () -> Unit,
    onOpenFolder: (String) -> Unit,
    onNavigateUp: () -> Unit,
    onUpdateConfig: (GallerySourceConfig) -> Unit,
    onTestConfig: suspend (GallerySourceConfig) -> Result<String>,
    onCopyPrompt: (String) -> Unit
) {
    val colors = LocalComfyColors.current
    var selectedItem by remember { mutableStateOf<GalleryItem?>(null) }
    var showSourceConfigSheet by remember { mutableStateOf(false) }

    val sourceBadgeLabel = when (galleryConfig.sourceType) {
        GallerySourceType.COMFY_HISTORY -> "ComfyUI 历史"
        GallerySourceType.SMB -> "SMB: ${galleryConfig.smbShare.ifBlank { "未配置" }}"
        GallerySourceType.FTP -> "FTP: ${galleryConfig.ftpHost.ifBlank { "未配置" }}"
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(colors.bgDeep)
    ) {
        // Header bar with Source Switcher & Zero-Cache Indicator
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 14.dp, vertical = 10.dp)
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = "服务端画廊",
                        style = MaterialTheme.typography.titleLarge,
                        color = colors.textPrimary
                    )
                    Spacer(Modifier.width(8.dp))
                    Surface(
                        color = colors.statusGreen.copy(alpha = 0.14f),
                        shape = RoundedCornerShape(7.dp)
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.CloudDone,
                                contentDescription = null,
                                tint = colors.statusGreen,
                                modifier = Modifier.size(12.dp)
                            )
                            Spacer(Modifier.width(3.dp))
                            Text("零本地缓存", style = MaterialTheme.typography.labelSmall, color = colors.statusGreen)
                        }
                    }
                }
                Text(
                    text = "$sourceBadgeLabel · 共 ${items.size} 张图像",
                    style = MaterialTheme.typography.labelMedium,
                    color = colors.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }

            Surface(
                color = colors.surfaceCard,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(11.dp),
                modifier = Modifier.clickable { showSourceConfigSheet = true }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 7.dp)
                ) {
                    Icon(Icons.Rounded.Settings, contentDescription = "画廊源", tint = colors.accentPrimary, modifier = Modifier.size(15.dp))
                    Spacer(Modifier.width(4.dp))
                    Text("SMB/FTP", style = MaterialTheme.typography.labelMedium, color = colors.textPrimary)
                }
            }

            Spacer(Modifier.width(6.dp))

            IconButton(onClick = onRefresh, modifier = Modifier.size(36.dp)) {
                if (isLoading) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp, color = colors.accentPrimary)
                } else {
                    Icon(Icons.Rounded.Refresh, contentDescription = "刷新", tint = colors.accentPrimary, modifier = Modifier.size(20.dp))
                }
            }
        }

        // Subfolder navigation bar for SMB / FTP sources
        if (galleryConfig.sourceType != GallerySourceType.COMFY_HISTORY && (currentPath.isNotEmpty() || folders.isNotEmpty())) {
            Column(
                verticalArrangement = Arrangement.spacedBy(6.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 12.dp)
                    .padding(bottom = 8.dp)
            ) {
                if (currentPath.isNotEmpty()) {
                    Surface(
                        color = colors.surfaceCard,
                        border = BorderStroke(1.dp, colors.borderSubtle),
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable(onClick = onNavigateUp)
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.padding(horizontal = 10.dp, vertical = 7.dp)
                        ) {
                            Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = "上一级", tint = colors.accentPrimary, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text(
                                text = "返回上级 · /$currentPath",
                                style = MaterialTheme.typography.labelMedium,
                                color = colors.textPrimary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                    }
                }

                if (folders.isNotEmpty()) {
                    Row(
                        horizontalArrangement = Arrangement.spacedBy(7.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .horizontalScroll(rememberScrollState())
                    ) {
                        folders.forEach { folder ->
                            Surface(
                                color = colors.surfaceCard,
                                border = BorderStroke(1.dp, colors.borderSubtle),
                                shape = RoundedCornerShape(10.dp),
                                modifier = Modifier.clickable { onOpenFolder(folder.fullPath) }
                            ) {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)
                                ) {
                                    Icon(Icons.Rounded.Folder, contentDescription = null, tint = colors.accentCyan, modifier = Modifier.size(15.dp))
                                    Spacer(Modifier.width(5.dp))
                                    Text(folder.name, style = MaterialTheme.typography.labelSmall, color = colors.textPrimary)
                                }
                            }
                        }
                    }
                }
            }
        }

        when {
            isLoading && items.isEmpty() -> {
                Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize()) {
                    CircularProgressIndicator(color = colors.accentPrimary)
                }
            }
            errorMessage != null && items.isEmpty() -> {
                Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize().padding(24.dp)) {
                    Surface(
                        color = colors.surfaceCard,
                        border = BorderStroke(1.dp, colors.borderSubtle),
                        shape = RoundedCornerShape(18.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(
                            horizontalAlignment = Alignment.CenterHorizontally,
                            modifier = Modifier.padding(20.dp)
                        ) {
                            Icon(Icons.Rounded.ErrorOutline, contentDescription = null, tint = colors.statusRed, modifier = Modifier.size(34.dp))
                            Spacer(Modifier.height(8.dp))
                            Text(errorMessage, color = colors.textPrimary, style = MaterialTheme.typography.bodyMedium)
                            Spacer(Modifier.height(14.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                OutlinedButton(onClick = { showSourceConfigSheet = true }, shape = RoundedCornerShape(12.dp)) {
                                    Text("配置 SMB / FTP")
                                }
                                Button(
                                    onClick = onRefresh,
                                    shape = RoundedCornerShape(12.dp),
                                    colors = ButtonDefaults.buttonColors(containerColor = colors.accentPrimary)
                                ) {
                                    Text("重新加载", color = Color.White)
                                }
                            }
                        }
                    }
                }
            }
            items.isEmpty() -> {
                Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize().padding(28.dp)) {
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        Box(
                            contentAlignment = Alignment.Center,
                            modifier = Modifier
                                .size(64.dp)
                                .clip(RoundedCornerShape(20.dp))
                                .background(colors.surfaceCard)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.PhotoLibrary,
                                contentDescription = null,
                                tint = colors.accentPrimary,
                                modifier = Modifier.size(30.dp)
                            )
                        }
                        Spacer(Modifier.height(14.dp))
                        Text("当前目录暂无图像", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = "所有图像均保留在服务端，手机端不存储、不缓存生图文件。可点击右上角「SMB/FTP」直连服务端指定出图文件夹。",
                            style = MaterialTheme.typography.labelMedium,
                            color = colors.textSecondary
                        )
                        Spacer(Modifier.height(12.dp))
                        OutlinedButton(onClick = { showSourceConfigSheet = true }, shape = RoundedCornerShape(12.dp)) {
                            Text("配置画廊数据源")
                        }
                    }
                }
            }
            else -> {
                LazyVerticalGrid(
                    columns = GridCells.Adaptive(minSize = 156.dp),
                    contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 16.dp),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                    modifier = Modifier.fillMaxSize()
                ) {
                    items(items, key = { it.id }) { item ->
                        GalleryCard(
                            item = item,
                            imageLoader = imageLoader,
                            onClick = { selectedItem = item }
                        )
                    }
                }
            }
        }
    }

    selectedItem?.let { item ->
        GalleryLightboxDialog(
            item = item,
            imageLoader = imageLoader,
            onDismiss = { selectedItem = null },
            onCopyPrompt = onCopyPrompt
        )
    }

    if (showSourceConfigSheet) {
        GallerySourceConfigSheet(
            initialConfig = galleryConfig,
            onTest = onTestConfig,
            onSave = { cfg ->
                onUpdateConfig(cfg)
                showSourceConfigSheet = false
            },
            onDismiss = { showSourceConfigSheet = false }
        )
    }
}

private fun coilModelFor(item: GalleryItem): Any {
    return when (item.sourceType) {
        GallerySourceType.COMFY_HISTORY -> item.imageUrl
        GallerySourceType.SMB, GallerySourceType.FTP -> RemoteImageRequest(
            sourceType = item.sourceType,
            remotePath = item.remotePath,
            cacheKey = item.id
        )
    }
}

@Composable
private fun GalleryCard(
    item: GalleryItem,
    imageLoader: ImageLoader,
    onClick: () -> Unit
) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceCard,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(16.dp),
        modifier = Modifier
            .fillMaxWidth()
            .aspectRatio(0.82f)
            .clickable(onClick = onClick)
    ) {
        Box(modifier = Modifier.fillMaxSize()) {
            AsyncImage(
                model = coilModelFor(item),
                imageLoader = imageLoader,
                contentDescription = item.filename,
                contentScale = ContentScale.Crop,
                modifier = Modifier.fillMaxSize()
            )
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .align(Alignment.BottomCenter)
                    .background(
                        Brush.verticalGradient(
                            listOf(Color.Transparent, Color.Black.copy(alpha = 0.78f))
                        )
                    )
                    .padding(horizontal = 10.dp, vertical = 8.dp)
            ) {
                Column {
                    val caption = item.positivePrompt.ifBlank { item.filename }
                    Text(
                        text = caption,
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )
                    if (item.lorasUsed.isNotEmpty()) {
                        Spacer(Modifier.height(3.dp))
                        Text(
                            text = "LoRA ×${item.lorasUsed.size}",
                            style = MaterialTheme.typography.labelSmall,
                            color = Color(0xFF93C5FD),
                            fontWeight = FontWeight.SemiBold
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
private fun GalleryLightboxDialog(
    item: GalleryItem,
    imageLoader: ImageLoader,
    onDismiss: () -> Unit,
    onCopyPrompt: (String) -> Unit
) {
    val colors = LocalComfyColors.current
    val clipboard = LocalClipboardManager.current
    var scale by remember { mutableFloatStateOf(1f) }
    var offset by remember { mutableStateOf(Offset.Zero) }
    var showMetadata by remember { mutableStateOf(false) }

    Dialog(
        onDismissRequest = onDismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false)
    ) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .background(Color.Black)
        ) {
            AsyncImage(
                model = coilModelFor(item),
                imageLoader = imageLoader,
                contentDescription = item.filename,
                contentScale = ContentScale.Fit,
                modifier = Modifier
                    .fillMaxSize()
                    .pointerInput(Unit) {
                        detectTapGestures(
                            onDoubleTap = {
                                if (scale > 1.05f) {
                                    scale = 1f
                                    offset = Offset.Zero
                                } else {
                                    scale = 2.6f
                                }
                            }
                        )
                    }
                    .pointerInput(Unit) {
                        detectTransformGestures { _, pan, zoom, _ ->
                            val newScale = (scale * zoom).coerceIn(1f, 5f)
                            scale = newScale
                            offset = if (newScale > 1f) {
                                Offset(offset.x + pan.x, offset.y + pan.y)
                            } else {
                                Offset.Zero
                            }
                        }
                    }
                    .graphicsLayer(
                        scaleX = scale,
                        scaleY = scale,
                        translationX = offset.x,
                        translationY = offset.y
                    )
            )

            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier
                    .fillMaxWidth()
                    .align(Alignment.TopCenter)
                    .background(
                        Brush.verticalGradient(
                            listOf(Color.Black.copy(alpha = 0.72f), Color.Transparent)
                        )
                    )
                    .padding(horizontal = 14.dp, vertical = 16.dp)
            ) {
                Surface(
                    color = Color.Black.copy(alpha = 0.55f),
                    shape = CircleShape
                ) {
                    IconButton(onClick = onDismiss) {
                        Icon(Icons.Rounded.Close, contentDescription = "关闭", tint = Color.White)
                    }
                }
                Spacer(Modifier.width(10.dp))
                Text(
                    text = item.filename,
                    style = MaterialTheme.typography.titleMedium,
                    color = Color.White,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.weight(1f)
                )
            }

            // Remote-only viewer dock (images stay on server; never saved to phone)
            Surface(
                color = Color(0xCC131722),
                border = BorderStroke(1.dp, Color.White.copy(alpha = 0.14f)),
                shape = RoundedCornerShape(22.dp),
                modifier = Modifier
                    .align(Alignment.BottomCenter)
                    .padding(horizontal = 20.dp, vertical = 26.dp)
            ) {
                Row(
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 9.dp)
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Rounded.CloudDone, contentDescription = null, tint = Color(0xFF4ADE80), modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(5.dp))
                        Text("仅存于服务端", style = MaterialTheme.typography.labelMedium, color = Color(0xFFCBD5E1))
                    }

                    Surface(
                        color = colors.accentPrimary,
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier.clickable { showMetadata = true }
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.padding(horizontal = 14.dp, vertical = 8.dp)
                        ) {
                            Icon(Icons.Rounded.Info, contentDescription = "详情", tint = Color.White, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(5.dp))
                            Text("查看参数与路径", style = MaterialTheme.typography.labelMedium, color = Color.White, fontWeight = FontWeight.Medium)
                        }
                    }
                }
            }
        }
    }

    if (showMetadata) {
        val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
        ModalBottomSheet(
            onDismissRequest = { showMetadata = false },
            sheetState = sheetState,
            containerColor = colors.surfaceCard
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(12.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 28.dp)
            ) {
                Text("服务端图像信息与参数", style = MaterialTheme.typography.titleLarge, color = colors.textPrimary)

                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    MetaChip("文件名", item.filename)
                    if (item.fileSizeBytes > 0) {
                        val kb = item.fileSizeBytes / 1024.0
                        val sizeText = if (kb >= 1024) String.format("%.2f MB", kb / 1024.0) else String.format("%.0f KB", kb)
                        MetaChip("大小", sizeText)
                    }
                    if (item.modelName.isNotBlank()) MetaChip("模型", item.modelName)
                    if (item.sampler.isNotBlank()) MetaChip("采样器", item.sampler)
                    if (item.steps.isNotBlank()) MetaChip("步数", item.steps)
                    if (item.cfg.isNotBlank()) MetaChip("CFG", item.cfg)
                    if (item.seed.isNotBlank()) MetaChip("Seed", item.seed)
                    if (item.nodeCount > 0) MetaChip("节点数", item.nodeCount.toString())
                }

                if (item.remotePath.isNotBlank()) {
                    MetaChip("服务端路径", item.remotePath)
                }

                if (item.lorasUsed.isNotEmpty()) {
                    Text("使用的 LoRA", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        item.lorasUsed.forEach { lora ->
                            Surface(
                                color = colors.accentPrimary.copy(alpha = 0.16f),
                                shape = RoundedCornerShape(10.dp)
                            ) {
                                Text(
                                    text = lora,
                                    style = MaterialTheme.typography.labelMedium,
                                    color = colors.accentPrimary,
                                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 5.dp)
                                )
                            }
                        }
                    }
                }

                if (item.positivePrompt.isNotBlank()) {
                    PromptBlock(
                        title = "正向提示词",
                        content = item.positivePrompt,
                        onCopy = {
                            clipboard.setText(AnnotatedString(item.positivePrompt))
                            onCopyPrompt("已复制正向提示词")
                        }
                    )
                }

                if (item.negativePrompt.isNotBlank()) {
                    PromptBlock(
                        title = "负向提示词",
                        content = item.negativePrompt,
                        onCopy = {
                            clipboard.setText(AnnotatedString(item.negativePrompt))
                            onCopyPrompt("已复制负向提示词")
                        }
                    )
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun GallerySourceConfigSheet(
    initialConfig: GallerySourceConfig,
    onTest: suspend (GallerySourceConfig) -> Result<String>,
    onSave: (GallerySourceConfig) -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    val scope = rememberCoroutineScope()
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)

    var sourceType by remember { mutableStateOf(initialConfig.sourceType) }
    var smbHost by remember { mutableStateOf(initialConfig.smbHost) }
    var smbPort by remember { mutableStateOf(initialConfig.smbPort.toString()) }
    var smbShare by remember { mutableStateOf(initialConfig.smbShare) }
    var smbPath by remember { mutableStateOf(initialConfig.smbPath) }
    var smbUser by remember { mutableStateOf(initialConfig.smbUsername) }
    var smbPass by remember { mutableStateOf(initialConfig.smbPassword) }

    var ftpHost by remember { mutableStateOf(initialConfig.ftpHost) }
    var ftpPort by remember { mutableStateOf(initialConfig.ftpPort.toString()) }
    var ftpPath by remember { mutableStateOf(initialConfig.ftpPath) }
    var ftpUser by remember { mutableStateOf(initialConfig.ftpUsername) }
    var ftpPass by remember { mutableStateOf(initialConfig.ftpPassword) }
    var ftpPassive by remember { mutableStateOf(initialConfig.ftpPassiveMode) }

    var isTesting by remember { mutableStateOf(false) }
    var testFeedback by remember { mutableStateOf<Pair<Boolean, String>?>(null) }

    fun buildDraft() = GallerySourceConfig(
        sourceType = sourceType,
        smbHost = smbHost.trim(),
        smbPort = smbPort.toIntOrNull() ?: 445,
        smbShare = smbShare.trim(),
        smbPath = smbPath.trim(),
        smbUsername = smbUser.trim(),
        smbPassword = smbPass,
        ftpHost = ftpHost.trim(),
        ftpPort = ftpPort.toIntOrNull() ?: 21,
        ftpPath = ftpPath.trim().ifEmpty { "/" },
        ftpUsername = ftpUser.trim().ifEmpty { "anonymous" },
        ftpPassword = ftpPass,
        ftpPassiveMode = ftpPassive
    )

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = colors.surfaceCard
    ) {
        Column(
            verticalArrangement = Arrangement.spacedBy(12.dp),
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 18.dp)
                .padding(bottom = 28.dp)
        ) {
            Text("画廊远程数据源", style = MaterialTheme.typography.titleLarge, color = colors.textPrimary)
            Text("图片全程直读服务端，不写入手机相册也不保留本地缓存", style = MaterialTheme.typography.labelMedium, color = colors.textSecondary)

            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                listOf(
                    GallerySourceType.COMFY_HISTORY to "ComfyUI 历史",
                    GallerySourceType.SMB to "SMB 共享",
                    GallerySourceType.FTP to "FTP 服务器"
                ).forEach { (type, label) ->
                    FilterChip(
                        selected = sourceType == type,
                        onClick = {
                            sourceType = type
                            testFeedback = null
                        },
                        label = { Text(label) }
                    )
                }
            }

            when (sourceType) {
                GallerySourceType.COMFY_HISTORY -> {
                    Surface(
                        color = colors.surfaceElevated,
                        border = BorderStroke(1.dp, colors.borderSubtle),
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Text(
                            text = "直接通过当前连接的 ComfyUI 服务器 /history 与 /view 接口读取最近生成记录与提示词元数据，零本地磁盘缓存。",
                            style = MaterialTheme.typography.bodyMedium,
                            color = colors.textSecondary,
                            modifier = Modifier.padding(14.dp)
                        )
                    }
                }
                GallerySourceType.SMB -> {
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(
                            value = smbHost,
                            onValueChange = { smbHost = it },
                            label = { Text("主机 IP") },
                            placeholder = { Text("192.168.1.100") },
                            singleLine = true,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(2f)
                        )
                        OutlinedTextField(
                            value = smbPort,
                            onValueChange = { smbPort = it },
                            label = { Text("端口") },
                            singleLine = true,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(0.9f)
                        )
                    }
                    OutlinedTextField(
                        value = smbShare,
                        onValueChange = { smbShare = it },
                        label = { Text("共享名 (Share Name)") },
                        placeholder = { Text("例如：ComfyUI_output") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    )
                    OutlinedTextField(
                        value = smbPath,
                        onValueChange = { smbPath = it },
                        label = { Text("子文件夹路径（可选）") },
                        placeholder = { Text("例如：2026-12 或留空表示共享根目录") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    )
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(
                            value = smbUser,
                            onValueChange = { smbUser = it },
                            label = { Text("用户名（访客可留空）") },
                            singleLine = true,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(1f)
                        )
                        OutlinedTextField(
                            value = smbPass,
                            onValueChange = { smbPass = it },
                            label = { Text("密码") },
                            singleLine = true,
                            visualTransformation = PasswordVisualTransformation(),
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(1f)
                        )
                    }
                }
                GallerySourceType.FTP -> {
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(
                            value = ftpHost,
                            onValueChange = { ftpHost = it },
                            label = { Text("FTP 主机") },
                            placeholder = { Text("192.168.1.100") },
                            singleLine = true,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(2f)
                        )
                        OutlinedTextField(
                            value = ftpPort,
                            onValueChange = { ftpPort = it },
                            label = { Text("端口") },
                            singleLine = true,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(0.9f)
                        )
                    }
                    OutlinedTextField(
                        value = ftpPath,
                        onValueChange = { ftpPath = it },
                        label = { Text("指定出图文件夹路径") },
                        placeholder = { Text("/output") },
                        singleLine = true,
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier.fillMaxWidth()
                    )
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        OutlinedTextField(
                            value = ftpUser,
                            onValueChange = { ftpUser = it },
                            label = { Text("用户名") },
                            singleLine = true,
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(1f)
                        )
                        OutlinedTextField(
                            value = ftpPass,
                            onValueChange = { ftpPass = it },
                            label = { Text("密码") },
                            singleLine = true,
                            visualTransformation = PasswordVisualTransformation(),
                            shape = RoundedCornerShape(12.dp),
                            modifier = Modifier.weight(1f)
                        )
                    }
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                        Text("被动模式 (PASV，推荐开启)", style = MaterialTheme.typography.bodyMedium, color = colors.textPrimary, modifier = Modifier.weight(1f))
                        Switch(checked = ftpPassive, onCheckedChange = { ftpPassive = it })
                    }
                }
            }

            testFeedback?.let { (ok, msg) ->
                Surface(
                    color = if (ok) colors.statusGreen.copy(alpha = 0.12f) else colors.statusRed.copy(alpha = 0.12f),
                    border = BorderStroke(1.dp, if (ok) colors.statusGreen.copy(alpha = 0.4f) else colors.statusRed.copy(alpha = 0.4f)),
                    shape = RoundedCornerShape(12.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.padding(12.dp)) {
                        Icon(
                            imageVector = if (ok) Icons.Rounded.CheckCircle else Icons.Rounded.ErrorOutline,
                            contentDescription = null,
                            tint = if (ok) colors.statusGreen else colors.statusRed,
                            modifier = Modifier.size(18.dp)
                        )
                        Spacer(Modifier.width(8.dp))
                        Text(msg, style = MaterialTheme.typography.labelMedium, color = colors.textPrimary)
                    }
                }
            }

            Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                OutlinedButton(
                    onClick = {
                        scope.launch {
                            isTesting = true
                            testFeedback = null
                            onTest(buildDraft())
                                .onSuccess { testFeedback = true to it }
                                .onFailure { testFeedback = false to (it.message ?: "连接失败") }
                            isTesting = false
                        }
                    },
                    enabled = !isTesting,
                    shape = RoundedCornerShape(14.dp),
                    modifier = Modifier.weight(1f).height(46.dp)
                ) {
                    if (isTesting) {
                        CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    } else {
                        Text("测试连接")
                    }
                }
                Button(
                    onClick = { onSave(buildDraft()) },
                    shape = RoundedCornerShape(14.dp),
                    colors = ButtonDefaults.buttonColors(containerColor = colors.accentPrimary),
                    modifier = Modifier.weight(1.2f).height(46.dp)
                ) {
                    Text("保存并应用", color = Color.White, fontWeight = FontWeight.SemiBold)
                }
            }
        }
    }
}

@Composable
private fun MetaChip(label: String, value: String) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceElevated,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(10.dp)
    ) {
        Row(modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)) {
            Text("$label: ", style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
            Text(value, style = MaterialTheme.typography.labelSmall, color = colors.textPrimary, fontWeight = FontWeight.SemiBold)
        }
    }
}

@Composable
private fun PromptBlock(
    title: String,
    content: String,
    onCopy: () -> Unit
) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceElevated,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(14.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.padding(12.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                Text(title, style = MaterialTheme.typography.titleMedium, color = colors.textPrimary, modifier = Modifier.weight(1f))
                TextButton(
                    onClick = onCopy,
                    contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp)
                ) {
                    Icon(Icons.Rounded.ContentCopy, contentDescription = null, modifier = Modifier.size(14.dp))
                    Spacer(Modifier.width(4.dp))
                    Text("复制", style = MaterialTheme.typography.labelSmall)
                }
            }
            Text(content, style = MaterialTheme.typography.bodyMedium, color = colors.textSecondary)
        }
    }
}
