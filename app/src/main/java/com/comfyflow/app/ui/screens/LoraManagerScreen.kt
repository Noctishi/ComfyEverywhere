package com.comfyflow.app.ui.screens

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.KeyboardArrowRight
import androidx.compose.material.icons.automirrored.rounded.Send
import androidx.compose.material.icons.automirrored.rounded.Sort
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.ErrorOutline
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.FolderOpen
import androidx.compose.material.icons.rounded.Home
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.Public
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material.icons.rounded.StarBorder
import androidx.compose.material.icons.rounded.Style
import androidx.compose.material.icons.rounded.Sync
import androidx.compose.material.icons.rounded.UnfoldLess
import androidx.compose.material.icons.rounded.UnfoldMore
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Slider
import androidx.compose.material3.SliderDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil.ImageLoader
import coil.compose.AsyncImage
import com.comfyflow.app.data.FolderTreeBuilder
import com.comfyflow.app.data.FolderTreeNode
import com.comfyflow.app.data.LoraCategory
import com.comfyflow.app.data.LoraModelItem
import com.comfyflow.app.data.LoraSortOption
import com.comfyflow.app.data.VisibleFolderRow
import com.comfyflow.app.data.WorkflowTargetNode
import com.comfyflow.app.ui.LoraBrowserState
import com.comfyflow.app.ui.theme.LocalComfyColors
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlin.math.roundToInt

@Composable
fun NativeLoraManagerScreen(
    state: LoraBrowserState,
    imageLoader: ImageLoader,
    onSearchChange: (String) -> Unit,
    onSelectFolder: (String?) -> Unit,
    onToggleFolderExpanded: (String) -> Unit,
    onExpandAllFolders: () -> Unit,
    onCollapseAllFolders: () -> Unit,
    onSaveFolderScroll: (index: Int, offset: Int) -> Unit,
    onSaveGridScroll: (index: Int, offset: Int) -> Unit,
    onSelectBaseModel: (String?) -> Unit,
    onToggleFavoritesOnly: () -> Unit,
    onSelectSort: (LoraSortOption) -> Unit,
    onRefreshList: () -> Unit,
    onTriggerScan: () -> Unit,
    onLoadMore: () -> Unit,
    onToggleFavorite: (LoraModelItem) -> Unit,
    onRefreshRegistry: () -> Unit,
    onSendLora: (syntax: String, replaceMode: Boolean, targets: List<WorkflowTargetNode>) -> Unit,
    onSendText: (text: String, targets: List<WorkflowTargetNode>, label: String) -> Unit,
    onSendCheckpoint: (item: LoraModelItem, targets: List<WorkflowTargetNode>, widgetName: String) -> Unit,
    onSwitchToWebView: () -> Unit,
    onToast: (String) -> Unit
) {
    val colors = LocalComfyColors.current
    val gridState = rememberLazyGridState(
        initialFirstVisibleItemIndex = state.gridScrollIndex,
        initialFirstVisibleItemScrollOffset = state.gridScrollOffset
    )
    var showFolderSheet by remember { mutableStateOf(false) }
    var selectedDetailItem by remember { mutableStateOf<LoraModelItem?>(null) }
    var pendingNodeSelectAction by remember { mutableStateOf<PendingNodeSelection?>(null) }

    // Continuously persist grid scroll position so leaving & returning to LoRA tab resumes at exact pixel!
    LaunchedEffect(gridState) {
        snapshotFlow { gridState.firstVisibleItemIndex to gridState.firstVisibleItemScrollOffset }
            .distinctUntilChanged()
            .collect { (idx, off) ->
                onSaveGridScroll(idx, off)
            }
    }

    DisposableEffect(Unit) {
        onDispose {
            onSaveGridScroll(gridState.firstVisibleItemIndex, gridState.firstVisibleItemScrollOffset)
        }
    }

    // Scroll back to top ONLY when user actively changes category/folder/search/filter/sort
    var lastHandledResetNonce by remember { mutableStateOf(state.gridScrollResetNonce) }
    LaunchedEffect(state.gridScrollResetNonce) {
        if (state.gridScrollResetNonce != lastHandledResetNonce) {
            lastHandledResetNonce = state.gridScrollResetNonce
            gridState.scrollToItem(0, 0)
        }
    }

    // Infinite scroll trigger when approaching bottom
    val shouldLoadMore by remember(state.hasMore, state.isLoadingMore, state.items.size) {
        derivedStateOf {
            val lastVisible = gridState.layoutInfo.visibleItemsInfo.lastOrNull()?.index ?: 0
            state.hasMore && !state.isLoadingMore && state.items.isNotEmpty() && lastVisible >= state.items.size - 8
        }
    }
    LaunchedEffect(shouldLoadMore) {
        if (shouldLoadMore) onLoadMore()
    }

    val loraTargetNodes = remember(state.registryNodes) {
        state.registryNodes.filter { it.supportsLora }
    }
    val textTargetNodes = remember(state.registryNodes) {
        state.registryNodes.filter { it.hasTextWidget }
    }
    val checkpointTargetNodes = remember(state.registryNodes) {
        state.registryNodes.filter {
            it.widgetNames.contains("ckpt_name") || it.widgetNames.contains("unet_name")
        }
    }

    fun handleQuickSend(item: LoraModelItem) {
        when (item.category) {
            LoraCategory.LORAS -> {
                val syntax = item.buildLoraSyntax(item.defaultStrength, item.defaultClipStrength)
                when {
                    loraTargetNodes.isEmpty() -> {
                        onRefreshRegistry()
                        onToast("当前工作流未检测到 LoRA 节点，请先在「应用」页打开含 Lora Loader (LoraManager) 的工作流")
                    }
                    loraTargetNodes.size == 1 -> {
                        onSendLora(syntax, false, loraTargetNodes)
                    }
                    else -> {
                        pendingNodeSelectAction = PendingNodeSelection(
                            title = "选择接收 LoRA 的节点",
                            candidates = loraTargetNodes,
                            onConfirm = { chosen -> onSendLora(syntax, false, chosen) }
                        )
                    }
                }
            }
            LoraCategory.CHECKPOINTS -> {
                when {
                    checkpointTargetNodes.isEmpty() -> {
                        onRefreshRegistry()
                        onToast("当前工作流未检测到 Checkpoint/UNET 加载节点")
                    }
                    checkpointTargetNodes.size == 1 -> {
                        val node = checkpointTargetNodes.first()
                        val widget = if (node.widgetNames.contains("ckpt_name")) "ckpt_name" else "unet_name"
                        onSendCheckpoint(item, listOf(node), widget)
                    }
                    else -> {
                        pendingNodeSelectAction = PendingNodeSelection(
                            title = "选择要切换的模型节点",
                            candidates = checkpointTargetNodes,
                            onConfirm = { chosen ->
                                val firstWidget = if (chosen.first().widgetNames.contains("ckpt_name")) "ckpt_name" else "unet_name"
                                onSendCheckpoint(item, chosen, firstWidget)
                            }
                        )
                    }
                }
            }
            LoraCategory.EMBEDDINGS -> {
                val syntax = item.buildEmbeddingSyntax()
                when {
                    textTargetNodes.isEmpty() -> {
                        onRefreshRegistry()
                        onToast("当前工作流未检测到可写入的提示词节点")
                    }
                    textTargetNodes.size == 1 -> {
                        onSendText(syntax, textTargetNodes, "已发送词嵌入：${item.modelName}")
                    }
                    else -> {
                        pendingNodeSelectAction = PendingNodeSelection(
                            title = "选择接收词嵌入的提示词节点",
                            candidates = textTargetNodes,
                            onConfirm = { chosen -> onSendText(syntax, chosen, "已发送词嵌入：${item.modelName}") }
                        )
                    }
                }
            }
            LoraCategory.RECIPES -> {
                val syntax = item.recipeSyntax
                if (syntax.isBlank()) {
                    onToast("该配方未包含可发送的 LoRA 语法")
                } else when {
                    loraTargetNodes.isEmpty() -> {
                        onRefreshRegistry()
                        onToast("当前工作流未检测到 LoRA 节点，请先在「应用」页打开含 Lora Loader (LoraManager) 的工作流")
                    }
                    loraTargetNodes.size == 1 -> {
                        onSendLora(syntax, false, loraTargetNodes)
                    }
                    else -> {
                        pendingNodeSelectAction = PendingNodeSelection(
                            title = "选择接收配方 LoRA 的节点",
                            candidates = loraTargetNodes,
                            onConfirm = { chosen -> onSendLora(syntax, false, chosen) }
                        )
                    }
                }
            }
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(colors.bgDeep)
    ) {
        // Search + Folder Trigger Row
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 12.dp, vertical = 8.dp)
        ) {
            OutlinedTextField(
                value = state.searchQuery,
                onValueChange = onSearchChange,
                placeholder = {
                    Text(
                        text = "搜索${state.category.label}、标签或触发词...",
                        style = MaterialTheme.typography.bodyMedium,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis
                    )
                },
                leadingIcon = {
                    Icon(
                        imageVector = Icons.Rounded.Search,
                        contentDescription = null,
                        tint = colors.textSecondary,
                        modifier = Modifier.size(18.dp)
                    )
                },
                trailingIcon = {
                    if (state.searchQuery.isNotEmpty()) {
                        IconButton(onClick = { onSearchChange("") }, modifier = Modifier.size(28.dp)) {
                            Icon(Icons.Rounded.Close, contentDescription = "清除", modifier = Modifier.size(16.dp))
                        }
                    }
                },
                singleLine = true,
                shape = RoundedCornerShape(14.dp),
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = colors.accentPrimary,
                    unfocusedBorderColor = colors.borderSubtle,
                    focusedContainerColor = colors.surfaceCard,
                    unfocusedContainerColor = colors.surfaceCard
                ),
                modifier = Modifier
                    .weight(1f)
                    .height(50.dp)
            )

            // Folder drawer button (maps the desktop sidebar cleanly into a mobile sheet!)
            Surface(
                color = if (state.selectedFolder != null) colors.accentPrimary.copy(alpha = 0.18f) else colors.surfaceCard,
                border = BorderStroke(
                    1.dp,
                    if (state.selectedFolder != null) colors.accentPrimary else colors.borderSubtle
                ),
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier
                    .height(50.dp)
                    .clickable { showFolderSheet = true }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 12.dp)
                ) {
                    Icon(
                        imageVector = if (state.selectedFolder != null) Icons.Rounded.FolderOpen else Icons.Rounded.Folder,
                        contentDescription = "目录",
                        tint = if (state.selectedFolder != null) colors.accentPrimary else colors.textPrimary,
                        modifier = Modifier.size(19.dp)
                    )
                    Spacer(Modifier.width(5.dp))
                    Text(
                        text = "目录",
                        style = MaterialTheme.typography.labelMedium,
                        color = if (state.selectedFolder != null) colors.accentPrimary else colors.textPrimary,
                        fontWeight = FontWeight.Medium
                    )
                }
            }
        }

        // Active folder breadcrumb + quick mapped controls bar
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 12.dp)
                .padding(bottom = 6.dp)
        ) {
            // Active folder / total count pill
            Surface(
                color = colors.surfaceCard,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier
                    .weight(1f)
                    .clickable { showFolderSheet = true }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)
                ) {
                    Text(
                        text = state.selectedFolder?.let { "目录: $it" } ?: "全部目录",
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.textPrimary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false)
                    )
                    if (state.selectedFolder != null) {
                        Spacer(Modifier.width(6.dp))
                        Icon(
                            imageVector = Icons.Rounded.Close,
                            contentDescription = "清除目录",
                            tint = colors.textSecondary,
                            modifier = Modifier
                                .size(14.dp)
                                .clickable { onSelectFolder(null) }
                        )
                    }
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = "共 ${state.totalCount} 项",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary
                    )
                }
            }

            // Workflow target sync status badge
            val targetCount = when (state.category) {
                LoraCategory.LORAS -> loraTargetNodes.size
                LoraCategory.CHECKPOINTS -> checkpointTargetNodes.size
                LoraCategory.EMBEDDINGS -> textTargetNodes.size
                LoraCategory.RECIPES -> loraTargetNodes.size
            }
            val synced = targetCount > 0
            Surface(
                color = if (synced) colors.statusGreen.copy(alpha = 0.14f) else colors.statusAmber.copy(alpha = 0.14f),
                border = BorderStroke(
                    1.dp,
                    if (synced) colors.statusGreen.copy(alpha = 0.35f) else colors.statusAmber.copy(alpha = 0.35f)
                ),
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier.clickable {
                    onRefreshRegistry()
                    onToast("已同步当前工作流节点状态")
                }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 9.dp, vertical = 6.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .size(7.dp)
                            .clip(CircleShape)
                            .background(if (synced) colors.statusGreen else colors.statusAmber)
                    )
                    Spacer(Modifier.width(5.dp))
                    Text(
                        text = if (synced) "$targetCount 节点就绪" else "同步节点",
                        style = MaterialTheme.typography.labelSmall,
                        color = if (synced) colors.statusGreen else colors.statusAmber,
                        fontWeight = FontWeight.SemiBold
                    )
                }
            }

            // Scan library mapped button
            Surface(
                color = colors.surfaceCard,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier.clickable(enabled = !state.isScanning) { onTriggerScan() }
            ) {
                Box(
                    contentAlignment = Alignment.Center,
                    modifier = Modifier.padding(horizontal = 9.dp, vertical = 6.dp)
                ) {
                    if (state.isScanning) {
                        CircularProgressIndicator(modifier = Modifier.size(14.dp), strokeWidth = 2.dp, color = colors.accentPrimary)
                    } else {
                        Icon(
                            imageVector = Icons.Rounded.Sync,
                            contentDescription = "重新扫描",
                            tint = colors.textSecondary,
                            modifier = Modifier.size(15.dp)
                        )
                    }
                }
            }
        }

        // Filter Chips Row (Favorites + Sort + Dynamic Base Models)
        Row(
            horizontalArrangement = Arrangement.spacedBy(7.dp),
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 12.dp)
                .padding(bottom = 8.dp)
        ) {
            // Favorites chip
            CompactFilterPill(
                label = "★ 收藏",
                selected = state.favoritesOnly,
                onClick = onToggleFavoritesOnly
            )

            // Persistent Sort dropdown pill
            var showSortMenu by remember { mutableStateOf(false) }
            Box {
                CompactFilterPill(
                    label = "排序: ${state.sortBy.label}",
                    selected = false,
                    leadingIcon = Icons.AutoMirrored.Rounded.Sort,
                    onClick = { showSortMenu = true }
                )
                DropdownMenu(
                    expanded = showSortMenu,
                    onDismissRequest = { showSortMenu = false },
                    containerColor = colors.surfaceCard
                ) {
                    LoraSortOption.entries.forEach { option ->
                        DropdownMenuItem(
                            text = {
                                Text(
                                    text = option.label,
                                    color = if (state.sortBy == option) colors.accentPrimary else colors.textPrimary,
                                    fontWeight = if (state.sortBy == option) FontWeight.SemiBold else FontWeight.Normal
                                )
                            },
                            trailingIcon = {
                                if (state.sortBy == option) {
                                    Icon(Icons.Rounded.Check, contentDescription = null, tint = colors.accentPrimary, modifier = Modifier.size(16.dp))
                                }
                            },
                            onClick = {
                                showSortMenu = false
                                onSelectSort(option)
                            }
                        )
                    }
                }
            }

            // Dynamic Base Models from server (e.g. Illustrious, SDXL, Flux, Pony)
            state.baseModels.take(12).forEach { bm ->
                val label = if (bm.count > 0) "${bm.name} (${bm.count})" else bm.name
                CompactFilterPill(
                    label = label,
                    selected = state.selectedBaseModel == bm.name,
                    onClick = { onSelectBaseModel(bm.name) }
                )
            }
        }

        // Main Content Grid / Loading / Error / Empty State
        when {
            state.isLoading && state.items.isEmpty() -> {
                Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize()) {
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        CircularProgressIndicator(color = colors.accentPrimary)
                        Spacer(Modifier.height(10.dp))
                        Text("正在加载 ${state.category.label} 库...", style = MaterialTheme.typography.labelMedium, color = colors.textSecondary)
                    }
                }
            }
            state.errorMessage != null && state.items.isEmpty() -> {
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
                            Text(state.errorMessage, style = MaterialTheme.typography.bodyMedium, color = colors.textPrimary)
                            Spacer(Modifier.height(14.dp))
                            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                OutlinedButton(onClick = onSwitchToWebView, shape = RoundedCornerShape(12.dp)) {
                                    Icon(Icons.Rounded.Public, contentDescription = null, modifier = Modifier.size(16.dp))
                                    Spacer(Modifier.width(5.dp))
                                    Text("切到网页版")
                                }
                                Button(
                                    onClick = onRefreshList,
                                    shape = RoundedCornerShape(12.dp),
                                    colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White)
                                ) {
                                    Text("重试", color = Color.White)
                                }
                            }
                        }
                    }
                }
            }
            state.items.isEmpty() -> {
                Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize().padding(28.dp)) {
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        Icon(Icons.Rounded.Style, contentDescription = null, tint = colors.textSecondary, modifier = Modifier.size(40.dp))
                        Spacer(Modifier.height(10.dp))
                        Text("没有找到匹配的模型", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                        Spacer(Modifier.height(4.dp))
                        Text("尝试切换目录、清除筛选条件，或点击右上角扫描刷新", style = MaterialTheme.typography.labelMedium, color = colors.textSecondary)
                        if (state.selectedFolder != null || state.selectedBaseModel != null || state.favoritesOnly || state.searchQuery.isNotEmpty()) {
                            Spacer(Modifier.height(12.dp))
                            TextButton(onClick = {
                                onSearchChange("")
                                onSelectFolder(null)
                                if (state.selectedBaseModel != null) onSelectBaseModel(null)
                                if (state.favoritesOnly) onToggleFavoritesOnly()
                            }) {
                                Text("清除所有筛选")
                            }
                        }
                    }
                }
            }
            else -> {
                LazyVerticalGrid(
                    state = gridState,
                    columns = GridCells.Adaptive(minSize = 158.dp),
                    contentPadding = PaddingValues(start = 12.dp, end = 12.dp, bottom = 76.dp),
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                    modifier = Modifier.fillMaxSize()
                ) {
                    items(state.items, key = { it.id }) { item ->
                        LoraModelCard(
                            item = item,
                            imageLoader = imageLoader,
                            onCardClick = {
                                onRefreshRegistry()
                                selectedDetailItem = item
                            },
                            onToggleFavorite = { onToggleFavorite(item) },
                            onQuickSend = { handleQuickSend(item) }
                        )
                    }

                    if (state.isLoadingMore) {
                        item(span = { GridItemSpan(maxLineSpan) }) {
                            Box(
                                contentAlignment = Alignment.Center,
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .padding(vertical = 16.dp)
                            ) {
                                CircularProgressIndicator(
                                    modifier = Modifier.size(22.dp),
                                    strokeWidth = 2.dp,
                                    color = colors.accentPrimary
                                )
                            }
                        }
                    }
                }
            }
        }
    }

    // Folder Picker Bottom Sheet (Hierarchical Collapsible Tree with preserved scroll & expand state!)
    if (showFolderSheet) {
        FolderPickerSheet(
            folderTree = state.folderTree,
            selectedFolder = state.selectedFolder,
            expandedPaths = state.expandedFolderPaths,
            initialScrollIndex = state.folderScrollIndex,
            initialScrollOffset = state.folderScrollOffset,
            onToggleExpanded = onToggleFolderExpanded,
            onExpandAll = onExpandAllFolders,
            onCollapseAll = onCollapseAllFolders,
            onSaveScroll = onSaveFolderScroll,
            onSelectFolder = {
                onSelectFolder(it)
                showFolderSheet = false
            },
            onDismiss = { showFolderSheet = false }
        )
    }

    // Model Detail & Precision Send Sheet
    selectedDetailItem?.let { current ->
        val latestItem = state.items.firstOrNull { it.id == current.id } ?: current
        LoraDetailBottomSheet(
            item = latestItem,
            imageLoader = imageLoader,
            loraTargetNodes = loraTargetNodes,
            textTargetNodes = textTargetNodes,
            checkpointTargetNodes = checkpointTargetNodes,
            onRefreshRegistry = onRefreshRegistry,
            onToggleFavorite = { onToggleFavorite(latestItem) },
            onSendLora = { syntax, replace, nodes ->
                onSendLora(syntax, replace, nodes)
                selectedDetailItem = null
            },
            onSendText = { text, nodes, label ->
                onSendText(text, nodes, label)
            },
            onSendCheckpoint = { item, nodes, widgetName ->
                onSendCheckpoint(item, nodes, widgetName)
                selectedDetailItem = null
            },
            onToast = onToast,
            onDismiss = { selectedDetailItem = null }
        )
    }

    // Multi-node picker dialog for Quick Send
    pendingNodeSelectAction?.let { pending ->
        MultiNodeSelectDialog(
            title = pending.title,
            candidates = pending.candidates,
            onConfirm = { chosen ->
                pendingNodeSelectAction = null
                pending.onConfirm(chosen)
            },
            onDismiss = { pendingNodeSelectAction = null }
        )
    }
}

private data class PendingNodeSelection(
    val title: String,
    val candidates: List<WorkflowTargetNode>,
    val onConfirm: (List<WorkflowTargetNode>) -> Unit
)

@Composable
private fun CompactFilterPill(
    label: String,
    selected: Boolean,
    leadingIcon: androidx.compose.ui.graphics.vector.ImageVector? = null,
    onClick: () -> Unit
) {
    val colors = LocalComfyColors.current
    Surface(
        color = if (selected) MaterialTheme.colorScheme.primaryContainer else colors.surfaceCard,
        border = BorderStroke(
            1.dp,
            if (selected) colors.accentPrimary else colors.borderSubtle
        ),
        shape = RoundedCornerShape(10.dp),
        modifier = Modifier.clickable(onClick = onClick)
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)
        ) {
            if (leadingIcon != null) {
                Icon(
                    imageVector = leadingIcon,
                    contentDescription = null,
                    tint = if (selected) colors.accentPrimary else colors.textSecondary,
                    modifier = Modifier.size(14.dp)
                )
                Spacer(Modifier.width(4.dp))
            }
            Text(
                text = label,
                style = MaterialTheme.typography.labelSmall,
                color = if (selected) colors.accentPrimary else colors.textPrimary,
                fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium
            )
        }
    }
}

@Composable
private fun LoraModelCard(
    item: LoraModelItem,
    imageLoader: ImageLoader,
    onCardClick: () -> Unit,
    onToggleFavorite: () -> Unit,
    onQuickSend: () -> Unit
) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceCard,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(16.dp),
        modifier = Modifier
            .fillMaxWidth()
            .aspectRatio(0.74f)
            .clickable(onClick = onCardClick)
    ) {
        Box(modifier = Modifier.fillMaxSize()) {
            // Preview Image or Elegant Fallback Gradient
            if (item.previewUrl.isNotBlank()) {
                AsyncImage(
                    model = item.previewUrl,
                    imageLoader = imageLoader,
                    contentDescription = item.modelName,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier.fillMaxSize()
                )
            } else {
                Box(
                    contentAlignment = Alignment.Center,
                    modifier = Modifier
                        .fillMaxSize()
                        .background(
                            Brush.linearGradient(
                                listOf(colors.surfaceElevated, colors.accentPrimary.copy(alpha = 0.22f))
                            )
                        )
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Style,
                        contentDescription = null,
                        tint = colors.textSecondary.copy(alpha = 0.55f),
                        modifier = Modifier.size(34.dp)
                    )
                }
            }

            // Top Row: Base Model Badge + Favorite Star
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier
                    .fillMaxWidth()
                    .align(Alignment.TopCenter)
                    .padding(8.dp)
            ) {
                if (item.baseModel.isNotBlank()) {
                    Surface(
                        color = Color(0xB80B0D12),
                        border = BorderStroke(0.75.dp, Color.White.copy(alpha = 0.16f)),
                        shape = RoundedCornerShape(8.dp)
                    ) {
                        Text(
                            text = item.baseModel,
                            style = MaterialTheme.typography.labelSmall,
                            color = Color.White,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(horizontal = 7.dp, vertical = 3.dp)
                        )
                    }
                }
                Spacer(Modifier.weight(1f))
                Surface(
                    color = Color(0xA60B0D12),
                    shape = CircleShape,
                    modifier = Modifier
                        .size(28.dp)
                        .clickable(onClick = onToggleFavorite)
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(
                            imageVector = if (item.favorite) Icons.Rounded.Star else Icons.Rounded.StarBorder,
                            contentDescription = "收藏",
                            tint = if (item.favorite) Color(0xFFFBBF24) else Color.White.copy(alpha = 0.85f),
                            modifier = Modifier.size(16.dp)
                        )
                    }
                }
            }

            // Bottom Overlay: Title + Weight + Quick Send Button
            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .align(Alignment.BottomCenter)
                    .background(
                        Brush.verticalGradient(
                            listOf(
                                Color.Transparent,
                                Color(0xB80B0D12),
                                Color(0xEE0B0D12)
                            )
                        )
                    )
                    .padding(start = 10.dp, end = 8.dp, top = 22.dp, bottom = 9.dp)
            ) {
                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Text(
                        text = item.modelName,
                        style = MaterialTheme.typography.labelMedium,
                        color = Color.White,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis
                    )

                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        val subInfo = when (item.category) {
                            LoraCategory.LORAS -> "权重 ${LoraModelItem.formatStrength(item.defaultStrength)}"
                            else -> item.folder.substringAfterLast('/').ifBlank { item.category.label }
                        }
                        Text(
                            text = subInfo,
                            style = MaterialTheme.typography.labelSmall,
                            color = Color(0xFFCBD5E1),
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f)
                        )

                        // One-tap mapped "Send to Workflow" button!
                        Surface(
                            color = colors.accentPrimary,
                            shape = RoundedCornerShape(9.dp),
                            modifier = Modifier.clickable(onClick = onQuickSend)
                        ) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                modifier = Modifier.padding(horizontal = 8.dp, vertical = 4.dp)
                            ) {
                                Icon(
                                    imageVector = Icons.Rounded.Add,
                                    contentDescription = "发送至工作流",
                                    tint = Color.White,
                                    modifier = Modifier.size(13.dp)
                                )
                                Spacer(Modifier.width(2.dp))
                                Text(
                                    text = "发送",
                                    style = MaterialTheme.typography.labelSmall,
                                    color = Color.White,
                                    fontWeight = FontWeight.SemiBold
                                )
                            }
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun FolderPickerSheet(
    folderTree: List<FolderTreeNode>,
    selectedFolder: String?,
    expandedPaths: Set<String>,
    initialScrollIndex: Int,
    initialScrollOffset: Int,
    onToggleExpanded: (String) -> Unit,
    onExpandAll: () -> Unit,
    onCollapseAll: () -> Unit,
    onSaveScroll: (index: Int, offset: Int) -> Unit,
    onSelectFolder: (String?) -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    var query by remember { mutableStateOf("") }

    val listState = rememberLazyListState(
        initialFirstVisibleItemIndex = initialScrollIndex,
        initialFirstVisibleItemScrollOffset = initialScrollOffset
    )

    // Continuously persist scroll position so reopening the drawer restores the exact position!
    LaunchedEffect(listState) {
        snapshotFlow { listState.firstVisibleItemIndex to listState.firstVisibleItemScrollOffset }
            .distinctUntilChanged()
            .collect { (idx, off) ->
                if (query.isBlank()) {
                    onSaveScroll(idx, off)
                }
            }
    }

    DisposableEffect(Unit) {
        onDispose {
            if (query.isBlank()) {
                onSaveScroll(listState.firstVisibleItemIndex, listState.firstVisibleItemScrollOffset)
            }
        }
    }

    val visibleRows: List<VisibleFolderRow> = remember(folderTree, expandedPaths, query) {
        FolderTreeBuilder.flattenVisible(folderTree, expandedPaths, query)
    }

    ModalBottomSheet(
        onDismissRequest = {
            if (query.isBlank()) {
                onSaveScroll(listState.firstVisibleItemIndex, listState.firstVisibleItemScrollOffset)
            }
            onDismiss()
        },
        sheetState = sheetState,
        containerColor = colors.surfaceCard
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp)
                .padding(bottom = 26.dp)
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text("选择目录", style = MaterialTheme.typography.titleLarge, color = colors.textPrimary)
                    Text("点击箭头展开/收起子目录，点击名称筛选", style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
                }
                IconButton(onClick = onExpandAll, modifier = Modifier.size(36.dp)) {
                    Icon(
                        imageVector = Icons.Rounded.UnfoldMore,
                        contentDescription = "全部展开",
                        tint = colors.textSecondary,
                        modifier = Modifier.size(20.dp)
                    )
                }
                IconButton(onClick = onCollapseAll, modifier = Modifier.size(36.dp)) {
                    Icon(
                        imageVector = Icons.Rounded.UnfoldLess,
                        contentDescription = "全部收起",
                        tint = colors.textSecondary,
                        modifier = Modifier.size(20.dp)
                    )
                }
            }

            Spacer(Modifier.height(10.dp))

            OutlinedTextField(
                value = query,
                onValueChange = { query = it },
                placeholder = { Text("过滤目录名称...") },
                leadingIcon = { Icon(Icons.Rounded.Search, contentDescription = null, modifier = Modifier.size(18.dp)) },
                trailingIcon = {
                    if (query.isNotEmpty()) {
                        IconButton(onClick = { query = "" }, modifier = Modifier.size(28.dp)) {
                            Icon(Icons.Rounded.Close, contentDescription = "清除", modifier = Modifier.size(16.dp))
                        }
                    }
                },
                singleLine = true,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            )

            Spacer(Modifier.height(10.dp))

            LazyColumn(
                state = listState,
                verticalArrangement = Arrangement.spacedBy(4.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(min = 240.dp, max = 460.dp)
            ) {
                item(key = "__root__") {
                    Surface(
                        color = if (selectedFolder == null) colors.accentPrimary.copy(alpha = 0.16f) else colors.surfaceElevated,
                        border = BorderStroke(
                            1.dp,
                            if (selectedFolder == null) colors.accentPrimary else colors.borderSubtle
                        ),
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable {
                                if (query.isBlank()) {
                                    onSaveScroll(listState.firstVisibleItemIndex, listState.firstVisibleItemScrollOffset)
                                }
                                onSelectFolder(null)
                            }
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 11.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Home,
                                contentDescription = null,
                                tint = if (selectedFolder == null) colors.accentPrimary else colors.textPrimary,
                                modifier = Modifier.size(19.dp)
                            )
                            Spacer(Modifier.width(10.dp))
                            Text(
                                text = "根目录（全部模型）",
                                style = MaterialTheme.typography.bodyMedium,
                                color = colors.textPrimary,
                                fontWeight = FontWeight.SemiBold,
                                modifier = Modifier.weight(1f)
                            )
                            if (selectedFolder == null) {
                                Icon(Icons.Rounded.Check, contentDescription = null, tint = colors.accentPrimary, modifier = Modifier.size(18.dp))
                            }
                        }
                    }
                }

                items(visibleRows, key = { it.node.fullPath }) { row ->
                    TreeFolderRow(
                        row = row,
                        selected = selectedFolder == row.node.fullPath,
                        isSearching = query.isNotBlank(),
                        onToggleExpand = { onToggleExpanded(row.node.fullPath) },
                        onSelect = {
                            if (query.isBlank()) {
                                onSaveScroll(listState.firstVisibleItemIndex, listState.firstVisibleItemScrollOffset)
                            }
                            onSelectFolder(row.node.fullPath)
                        }
                    )
                }
            }
        }
    }
}

@Composable
private fun TreeFolderRow(
    row: VisibleFolderRow,
    selected: Boolean,
    isSearching: Boolean,
    onToggleExpand: () -> Unit,
    onSelect: () -> Unit
) {
    val colors = LocalComfyColors.current
    val node = row.node
    val indentLevels = node.depth.coerceAtMost(6)

    Surface(
        color = if (selected) colors.accentPrimary.copy(alpha = 0.16f) else Color.Transparent,
        border = if (selected) BorderStroke(1.dp, colors.accentPrimary) else null,
        shape = RoundedCornerShape(10.dp),
        modifier = Modifier
            .fillMaxWidth()
            .clickable(onClick = onSelect)
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .padding(end = 10.dp, top = 3.dp, bottom = 3.dp)
        ) {
            // Subtle vertical tree indent guides matching desktop hierarchy
            repeat(indentLevels) {
                Box(
                    contentAlignment = Alignment.Center,
                    modifier = Modifier
                        .width(18.dp)
                        .height(34.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .width(1.dp)
                            .height(34.dp)
                            .background(colors.borderSubtle.copy(alpha = 0.65f))
                    )
                }
            }

            // Independent expand/collapse chevron target (only active for folders with children)
            if (node.hasChildren) {
                Box(
                    contentAlignment = Alignment.Center,
                    modifier = Modifier
                        .size(34.dp)
                        .clip(RoundedCornerShape(8.dp))
                        .clickable(enabled = !isSearching, onClick = onToggleExpand)
                ) {
                    Icon(
                        imageVector = if (row.isExpanded) Icons.Rounded.KeyboardArrowDown else Icons.AutoMirrored.Rounded.KeyboardArrowRight,
                        contentDescription = if (row.isExpanded) "收起" else "展开",
                        tint = colors.textSecondary,
                        modifier = Modifier.size(20.dp)
                    )
                }
            } else {
                Spacer(Modifier.width(34.dp))
            }

            Icon(
                imageVector = if (selected || (node.hasChildren && row.isExpanded)) Icons.Rounded.FolderOpen else Icons.Rounded.Folder,
                contentDescription = null,
                tint = when {
                    selected -> colors.accentPrimary
                    node.hasChildren -> colors.accentCyan
                    else -> colors.textSecondary
                },
                modifier = Modifier.size(19.dp)
            )

            Spacer(Modifier.width(9.dp))

            Text(
                text = node.name,
                style = MaterialTheme.typography.bodyMedium,
                color = if (selected) colors.accentPrimary else colors.textPrimary,
                fontWeight = if (selected || node.depth == 0) FontWeight.SemiBold else FontWeight.Normal,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
                modifier = Modifier.weight(1f)
            )

            if (node.hasChildren && !row.isExpanded) {
                Text(
                    text = "${node.children.size}",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                    modifier = Modifier.padding(end = 4.dp)
                )
            }

            if (selected) {
                Icon(
                    imageVector = Icons.Rounded.Check,
                    contentDescription = "已选中",
                    tint = colors.accentPrimary,
                    modifier = Modifier.size(18.dp)
                )
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class, ExperimentalLayoutApi::class)
@Composable
private fun LoraDetailBottomSheet(
    item: LoraModelItem,
    imageLoader: ImageLoader,
    loraTargetNodes: List<WorkflowTargetNode>,
    textTargetNodes: List<WorkflowTargetNode>,
    checkpointTargetNodes: List<WorkflowTargetNode>,
    onRefreshRegistry: () -> Unit,
    onToggleFavorite: () -> Unit,
    onSendLora: (syntax: String, replaceMode: Boolean, targets: List<WorkflowTargetNode>) -> Unit,
    onSendText: (text: String, targets: List<WorkflowTargetNode>, label: String) -> Unit,
    onSendCheckpoint: (item: LoraModelItem, targets: List<WorkflowTargetNode>, widgetName: String) -> Unit,
    onToast: (String) -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    val clipboard = LocalClipboardManager.current
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)

    var strength by remember(item.id) { mutableFloatStateOf(item.defaultStrength.coerceIn(-1f, 2f)) }
    var useCustomClip by remember(item.id) { mutableStateOf(item.defaultClipStrength != null) }
    var clipStrength by remember(item.id) { mutableFloatStateOf((item.defaultClipStrength ?: item.defaultStrength).coerceIn(-1f, 2f)) }

    val relevantNodes = when (item.category) {
        LoraCategory.LORAS -> loraTargetNodes
        LoraCategory.CHECKPOINTS -> checkpointTargetNodes
        LoraCategory.EMBEDDINGS -> textTargetNodes
        LoraCategory.RECIPES -> loraTargetNodes
    }

    val selectedNodeKeys = remember(item.id, relevantNodes) {
        mutableStateListOf<String>().apply {
            relevantNodes.firstOrNull()?.let { add(it.registryKey) }
        }
    }

    val previewSyntax = when (item.category) {
        LoraCategory.LORAS -> item.buildLoraSyntax(strength, if (useCustomClip) clipStrength else null)
        LoraCategory.EMBEDDINGS -> item.buildEmbeddingSyntax()
        LoraCategory.RECIPES -> item.recipeSyntax.ifBlank { item.fileName }
        else -> item.fileName
    }

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = colors.surfaceCard
    ) {
        Column(
            verticalArrangement = Arrangement.spacedBy(14.dp),
            modifier = Modifier
                .fillMaxWidth()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 18.dp)
                .padding(bottom = 28.dp)
        ) {
            // Header with thumbnail + title + favorite
            Row(
                verticalAlignment = Alignment.Top,
                horizontalArrangement = Arrangement.spacedBy(14.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Box(
                    contentAlignment = Alignment.Center,
                    modifier = Modifier
                        .size(84.dp, 108.dp)
                        .clip(RoundedCornerShape(14.dp))
                        .background(colors.surfaceElevated)
                ) {
                    if (item.previewUrl.isNotBlank()) {
                        AsyncImage(
                            model = item.previewUrl,
                            imageLoader = imageLoader,
                            contentDescription = item.modelName,
                            contentScale = ContentScale.Crop,
                            modifier = Modifier.fillMaxSize()
                        )
                    } else {
                        Icon(Icons.Rounded.Style, contentDescription = null, tint = colors.textSecondary, modifier = Modifier.size(30.dp))
                    }
                }

                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(5.dp)) {
                    Row(verticalAlignment = Alignment.Top) {
                        Text(
                            text = item.modelName,
                            style = MaterialTheme.typography.titleMedium,
                            color = colors.textPrimary,
                            maxLines = 2,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f)
                        )
                        IconButton(onClick = onToggleFavorite, modifier = Modifier.size(30.dp)) {
                            Icon(
                                imageVector = if (item.favorite) Icons.Rounded.Star else Icons.Rounded.StarBorder,
                                contentDescription = "收藏",
                                tint = if (item.favorite) Color(0xFFFBBF24) else colors.textSecondary
                            )
                        }
                    }

                    FlowRow(
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        if (item.baseModel.isNotBlank()) {
                            DetailTag(item.baseModel, colors.accentPrimary)
                        }
                        if (item.folder.isNotBlank()) {
                            DetailTag(item.folder, colors.accentCyan)
                        }
                        if (item.fileSizeBytes > 0) {
                            val mb = item.fileSizeBytes / (1024.0 * 1024.0)
                            DetailTag(String.format("%.1f MB", mb), colors.textSecondary)
                        }
                    }
                }
            }

            // Strength Controls for LoRAs
            if (item.category == LoraCategory.LORAS) {
                Surface(
                    color = colors.surfaceElevated,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(16.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                            Text("模型权重 (Strength)", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary, modifier = Modifier.weight(1f))
                            Text(
                                text = LoraModelItem.formatStrength(strength),
                                style = MaterialTheme.typography.titleMedium,
                                color = colors.accentPrimary,
                                fontWeight = FontWeight.Bold
                            )
                        }

                        Slider(
                            value = strength,
                            onValueChange = { v -> strength = (v * 20f).roundToInt() / 20f },
                            valueRange = -1f..2f,
                            colors = SliderDefaults.colors(
                                thumbColor = colors.accentPrimary,
                                activeTrackColor = colors.accentPrimary
                            )
                        )

                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            listOf(0.5f, 0.7f, 0.8f, 1.0f, 1.2f).forEach { preset ->
                                CompactFilterPill(
                                    label = LoraModelItem.formatStrength(preset),
                                    selected = kotlin.math.abs(strength - preset) < 0.01f,
                                    onClick = { strength = preset }
                                )
                            }
                        }

                        HorizontalDivider(color = colors.borderSubtle, modifier = Modifier.padding(vertical = 2.dp))

                        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                            Text("单独设置 CLIP 权重", style = MaterialTheme.typography.bodyMedium, color = colors.textSecondary, modifier = Modifier.weight(1f))
                            Switch(checked = useCustomClip, onCheckedChange = { useCustomClip = it })
                        }

                        if (useCustomClip) {
                            Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                                Text("CLIP 权重", style = MaterialTheme.typography.labelMedium, color = colors.textSecondary, modifier = Modifier.weight(1f))
                                Text(LoraModelItem.formatStrength(clipStrength), style = MaterialTheme.typography.labelMedium, color = colors.accentCyan, fontWeight = FontWeight.Bold)
                            }
                            Slider(
                                value = clipStrength,
                                onValueChange = { v -> clipStrength = (v * 20f).roundToInt() / 20f },
                                valueRange = -1f..2f
                            )
                        }
                    }
                }
            }

            // Trigger Words Section (with Copy + Send to Prompt Node!)
            if (item.trainedWords.isNotEmpty()) {
                Surface(
                    color = colors.surfaceElevated,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(16.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                            Text(
                                text = "触发词 (${item.trainedWords.size})",
                                style = MaterialTheme.typography.titleMedium,
                                color = colors.textPrimary,
                                modifier = Modifier.weight(1f)
                            )
                            TextButton(
                                onClick = {
                                    val joined = item.trainedWords.joinToString(", ")
                                    if (textTargetNodes.isNotEmpty()) {
                                        onSendText(joined, listOf(textTargetNodes.first()), "已将触发词发送到提示词节点")
                                    } else {
                                        clipboard.setText(AnnotatedString(joined))
                                        onToast("已复制全部触发词（未检测到提示词节点）")
                                    }
                                },
                                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp)
                            ) {
                                Icon(Icons.Rounded.AutoAwesome, contentDescription = null, modifier = Modifier.size(14.dp))
                                Spacer(Modifier.width(4.dp))
                                Text(if (textTargetNodes.isNotEmpty()) "发送触发词" else "复制全部", style = MaterialTheme.typography.labelSmall)
                            }
                        }

                        FlowRow(
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            verticalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            item.trainedWords.take(24).forEach { word ->
                                Surface(
                                    color = colors.bgDeep,
                                    border = BorderStroke(1.dp, colors.borderSubtle),
                                    shape = RoundedCornerShape(9.dp),
                                    modifier = Modifier.clickable {
                                        clipboard.setText(AnnotatedString(word))
                                        onToast("已复制：$word")
                                    }
                                ) {
                                    Text(
                                        text = word,
                                        style = MaterialTheme.typography.labelSmall,
                                        color = colors.textPrimary,
                                        modifier = Modifier.padding(horizontal = 9.dp, vertical = 5.dp)
                                    )
                                }
                            }
                        }
                    }
                }
            }

            // Target Workflow Node Selector
            Surface(
                color = colors.surfaceElevated,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(16.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically, modifier = Modifier.fillMaxWidth()) {
                        Text(
                            text = "工作流接收节点",
                            style = MaterialTheme.typography.titleMedium,
                            color = colors.textPrimary,
                            modifier = Modifier.weight(1f)
                        )
                        IconButton(onClick = onRefreshRegistry, modifier = Modifier.size(28.dp)) {
                            Icon(Icons.Rounded.Refresh, contentDescription = "刷新节点", tint = colors.accentPrimary, modifier = Modifier.size(17.dp))
                        }
                    }

                    if (relevantNodes.isEmpty()) {
                        Text(
                            text = "暂未检测到当前工作流中的接收节点。请先在「应用」页打开包含 Lora Loader (LoraManager) 等节点的工作流，然后点右上角刷新。",
                            style = MaterialTheme.typography.labelMedium,
                            color = colors.statusAmber
                        )
                    } else {
                        FlowRow(
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalArrangement = Arrangement.spacedBy(6.dp)
                        ) {
                            relevantNodes.forEach { node ->
                                val isPicked = selectedNodeKeys.contains(node.registryKey)
                                FilterChip(
                                    selected = isPicked,
                                    onClick = {
                                        if (isPicked) {
                                            if (selectedNodeKeys.size > 1) selectedNodeKeys.remove(node.registryKey)
                                        } else {
                                            selectedNodeKeys.add(node.registryKey)
                                        }
                                    },
                                    label = { Text("${node.title} (#${node.nodeIdRaw})") }
                                )
                            }
                        }
                    }
                }
            }

            // Syntax copy pill
            Surface(
                color = colors.bgDeep,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable {
                        clipboard.setText(AnnotatedString(previewSyntax))
                        onToast("已复制：$previewSyntax")
                    }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp)
                ) {
                    Text(
                        text = previewSyntax,
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.accentCyan,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f)
                    )
                    Spacer(Modifier.width(8.dp))
                    Icon(Icons.Rounded.ContentCopy, contentDescription = "复制", tint = colors.textSecondary, modifier = Modifier.size(16.dp))
                }
            }

            // Primary Mapped Action Buttons
            val chosenNodes = relevantNodes.filter { selectedNodeKeys.contains(it.registryKey) }
                .ifEmpty { relevantNodes.take(1) }

            when (item.category) {
                LoraCategory.LORAS, LoraCategory.RECIPES -> {
                    Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                        OutlinedButton(
                            onClick = {
                                if (chosenNodes.isEmpty()) {
                                    onToast("未检测到工作流 LoRA 节点")
                                } else {
                                    onSendLora(previewSyntax, true, chosenNodes)
                                }
                            },
                            shape = RoundedCornerShape(14.dp),
                            modifier = Modifier
                                .weight(1f)
                                .height(48.dp)
                        ) {
                            Text("替换现有 LoRA")
                        }
                        Button(
                            onClick = {
                                if (chosenNodes.isEmpty()) {
                                    onToast("未检测到工作流 LoRA 节点")
                                } else {
                                    onSendLora(previewSyntax, false, chosenNodes)
                                }
                            },
                            shape = RoundedCornerShape(14.dp),
                            colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White),
                            modifier = Modifier
                                .weight(1.25f)
                                .height(48.dp)
                        ) {
                            Icon(Icons.AutoMirrored.Rounded.Send, contentDescription = null, tint = Color.White, modifier = Modifier.size(16.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("追加到工作流", color = Color.White, fontWeight = FontWeight.SemiBold)
                        }
                    }
                }
                LoraCategory.CHECKPOINTS -> {
                    Button(
                        onClick = {
                            if (chosenNodes.isEmpty()) {
                                onToast("未检测到工作流模型加载节点")
                            } else {
                                val widgetName = if (chosenNodes.first().widgetNames.contains("ckpt_name")) "ckpt_name" else "unet_name"
                                onSendCheckpoint(item, chosenNodes, widgetName)
                            }
                        },
                        shape = RoundedCornerShape(14.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(48.dp)
                    ) {
                        Icon(Icons.AutoMirrored.Rounded.Send, contentDescription = null, tint = Color.White, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("发送到工作流模型节点", color = Color.White, fontWeight = FontWeight.SemiBold)
                    }
                }
                LoraCategory.EMBEDDINGS -> {
                    Button(
                        onClick = {
                            if (chosenNodes.isEmpty()) {
                                onToast("未检测到提示词节点")
                            } else {
                                onSendText(previewSyntax, chosenNodes, "已发送词嵌入：${item.modelName}")
                                onDismiss()
                            }
                        },
                        shape = RoundedCornerShape(14.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White),
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(48.dp)
                    ) {
                        Icon(Icons.AutoMirrored.Rounded.Send, contentDescription = null, tint = Color.White, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("发送词嵌入到提示词", color = Color.White, fontWeight = FontWeight.SemiBold)
                    }
                }
                else -> Unit
            }
        }
    }
}

@Composable
private fun DetailTag(text: String, tint: Color) {
    Surface(
        color = tint.copy(alpha = 0.14f),
        shape = RoundedCornerShape(7.dp)
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall,
            color = tint,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 7.dp, vertical = 3.dp)
        )
    }
}

@Composable
private fun MultiNodeSelectDialog(
    title: String,
    candidates: List<WorkflowTargetNode>,
    onConfirm: (List<WorkflowTargetNode>) -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    val picked = remember {
        mutableStateListOf<String>().apply {
            candidates.firstOrNull()?.let { add(it.registryKey) }
        }
    }

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = colors.surfaceCard,
        title = { Text(title, color = colors.textPrimary) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                candidates.forEach { node ->
                    val isChecked = picked.contains(node.registryKey)
                    Surface(
                        color = if (isChecked) colors.accentPrimary.copy(alpha = 0.16f) else colors.surfaceElevated,
                        border = BorderStroke(1.dp, if (isChecked) colors.accentPrimary else colors.borderSubtle),
                        shape = RoundedCornerShape(12.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable {
                                if (isChecked) picked.remove(node.registryKey) else picked.add(node.registryKey)
                            }
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp)
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text(node.title, style = MaterialTheme.typography.bodyMedium, color = colors.textPrimary, fontWeight = FontWeight.Medium)
                                Text("#${node.nodeIdRaw} · ${node.comfyClass}", style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
                            }
                            if (isChecked) {
                                Icon(Icons.Rounded.Check, contentDescription = null, tint = colors.accentPrimary, modifier = Modifier.size(18.dp))
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            Button(
                onClick = {
                    val result = candidates.filter { picked.contains(it.registryKey) }
                    if (result.isNotEmpty()) onConfirm(result)
                },
                colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White)
            ) {
                Text("确认发送", color = Color.White)
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text("取消") }
        }
    )
}
