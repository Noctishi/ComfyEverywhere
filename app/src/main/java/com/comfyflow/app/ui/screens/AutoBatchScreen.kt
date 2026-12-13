package com.comfyflow.app.ui.screens

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Bolt
import androidx.compose.material.icons.rounded.Check
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.ExpandLess
import androidx.compose.material.icons.rounded.ExpandMore
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.KeyboardArrowDown
import androidx.compose.material.icons.rounded.Pause
import androidx.compose.material.icons.rounded.PlayArrow
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Stop
import androidx.compose.material.icons.rounded.Terminal
import androidx.compose.material.icons.rounded.Tune
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CheckboxDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.OutlinedTextFieldDefaults
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.comfyflow.app.data.AutoBatchComboMode
import com.comfyflow.app.data.AutoBatchSortOption
import com.comfyflow.app.data.AutoBatchTaskItem
import com.comfyflow.app.data.AutoBatchTaskStatus
import com.comfyflow.app.data.AutoBatchTraversalMode
import com.comfyflow.app.data.FolderTreeBuilder
import com.comfyflow.app.ui.AutoBatchState
import com.comfyflow.app.ui.theme.LocalComfyColors

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AutoBatchScreen(
    state: AutoBatchState,
    onUpdateConfig: ((AutoBatchState) -> AutoBatchState) -> Unit,
    onRefreshFoldersAndNodes: () -> Unit,
    onToggleFolderExpanded: (String) -> Unit,
    onExpandAllFolders: () -> Unit,
    onCollapseAllFolders: () -> Unit,
    onScanQueue: () -> Unit,
    onStartBatch: () -> Unit,
    onTogglePause: () -> Unit,
    onStopBatch: () -> Unit,
    onToggleTaskEnabled: (String) -> Unit,
    onSelectAllTasks: () -> Unit,
    onInvertTasks: () -> Unit,
    onResetTaskStates: () -> Unit,
    onClearLogs: () -> Unit,
    onJumpToWorkspace: () -> Unit
) {
    val colors = LocalComfyColors.current

    var configExpanded by remember { mutableStateOf(true) }
    var showLogsSheet by remember { mutableStateOf(false) }
    var showFolderSheet by remember { mutableStateOf(false) }
    var showSortSheet by remember { mutableStateOf(false) }
    var showTraversalSheet by remember { mutableStateOf(false) }
    var showComboModeSheet by remember { mutableStateOf(false) }
    var showNodeSheet by remember { mutableStateOf(false) }

    val selectedNodeLabel = remember(state.targetNodes, state.selectedNodeRegistryKey) {
        if (state.selectedNodeRegistryKey == "__AUTO__") {
            if (state.targetNodes.isNotEmpty()) "自动 (${state.targetNodes.size}节点)" else "未检测到节点"
        } else {
            state.targetNodes.firstOrNull { it.registryKey == state.selectedNodeRegistryKey }
                ?.let { "${it.title} (#${it.nodeIdRaw})" }
                ?: "自动"
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(colors.bgDeep)
    ) {
        // Top Header Bar
        Surface(
            color = colors.surfaceCard,
            border = BorderStroke(1.dp, colors.borderSubtle),
            modifier = Modifier.fillMaxWidth()
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 12.dp, vertical = 8.dp)
            ) {
                Icon(
                    imageVector = Icons.Rounded.Bolt,
                    contentDescription = null,
                    tint = colors.accentPrimary,
                    modifier = Modifier.size(20.dp)
                )
                Spacer(Modifier.width(5.dp))
                Text(
                    text = "批量生产",
                    style = MaterialTheme.typography.titleMedium,
                    color = colors.textPrimary,
                    fontWeight = FontWeight.Bold
                )
                Spacer(Modifier.weight(1f))

                // Target LoRA Node Chip
                Surface(
                    color = colors.surfaceElevated,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.clickable { showNodeSheet = true }
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 5.dp)
                    ) {
                        Box(
                            modifier = Modifier
                                .size(7.dp)
                                .clip(CircleShape)
                                .background(
                                    if (state.targetNodes.isNotEmpty()) colors.statusGreen else colors.statusAmber
                                )
                        )
                        Spacer(Modifier.width(5.dp))
                        Text(
                            text = selectedNodeLabel,
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.textPrimary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis
                        )
                    }
                }

                IconButton(onClick = onRefreshFoldersAndNodes, modifier = Modifier.size(34.dp)) {
                    Icon(
                        imageVector = Icons.Rounded.Refresh,
                        contentDescription = "刷新节点与目录",
                        tint = colors.textSecondary,
                        modifier = Modifier.size(18.dp)
                    )
                }

                Surface(
                    color = colors.accentPrimary.copy(alpha = 0.14f),
                    border = BorderStroke(1.dp, colors.accentPrimary.copy(alpha = 0.4f)),
                    shape = RoundedCornerShape(9.dp),
                    modifier = Modifier.clickable(onClick = onJumpToWorkspace)
                ) {
                    Text(
                        text = "工作台",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.accentPrimary,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 5.dp)
                    )
                }
            }
        }

        // Scrollable Body (Config + Runner + Task Queue)
        LazyColumn(
            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 10.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth()
        ) {
            // 1. Collapsible Scan & Rule Config Card
            item(key = "config_card") {
                Surface(
                    color = colors.surfaceCard,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(14.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(modifier = Modifier.padding(12.dp)) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable { configExpanded = !configExpanded }
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Tune,
                                contentDescription = null,
                                tint = colors.accentPrimary,
                                modifier = Modifier.size(17.dp)
                            )
                            Spacer(Modifier.width(6.dp))
                            Text(
                                text = "目录、排序与规则配置",
                                style = MaterialTheme.typography.titleMedium,
                                fontSize = 14.sp,
                                color = colors.textPrimary,
                                modifier = Modifier.weight(1f)
                            )
                            Text(
                                text = state.selectedFolder?.substringAfterLast('/')?.ifBlank { "全部目录" } ?: "全部目录",
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.accentCyan,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                            Spacer(Modifier.width(4.dp))
                            Icon(
                                imageVector = if (configExpanded) Icons.Rounded.ExpandLess else Icons.Rounded.ExpandMore,
                                contentDescription = null,
                                tint = colors.textSecondary,
                                modifier = Modifier.size(20.dp)
                            )
                        }

                        AnimatedVisibility(visible = configExpanded) {
                            Column(
                                verticalArrangement = Arrangement.spacedBy(8.dp),
                                modifier = Modifier.padding(top = 10.dp)
                            ) {
                                // Folder Picker Row
                                SelectorRowButton(
                                    label = "LoRA 目录",
                                    value = state.selectedFolder.orEmpty().ifBlank { "全部目录（根目录）" },
                                    onClick = { showFolderSheet = true }
                                )

                                // Traversal & Sort Row
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    SelectorRowButton(
                                        label = "遍历方式",
                                        value = state.traversalMode.label,
                                        onClick = { showTraversalSheet = true },
                                        modifier = Modifier.weight(1f)
                                    )
                                    SelectorRowButton(
                                        label = "排序方式",
                                        value = state.sortBy.label,
                                        onClick = { showSortSheet = true },
                                        modifier = Modifier.weight(1f)
                                    )
                                }

                                // Combo Rule Mode
                                SelectorRowButton(
                                    label = "生成内容（角色基础 / 预设组合）",
                                    value = state.comboMode.label,
                                    onClick = { showComboModeSheet = true }
                                )

                                // Rule Switches
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    modifier = Modifier.fillMaxWidth()
                                ) {
                                    Text(
                                        text = "自动附带同编号配饰（如配饰1 / 1-2）",
                                        style = MaterialTheme.typography.labelMedium,
                                        color = colors.textPrimary,
                                        modifier = Modifier.weight(1f)
                                    )
                                    Switch(
                                        checked = state.includeAccessories,
                                        onCheckedChange = { v -> onUpdateConfig { it.copy(includeAccessories = v) } },
                                        colors = SwitchDefaults.colors(checkedThumbColor = Color.White, checkedTrackColor = colors.actionFill)
                                    )
                                }

                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    modifier = Modifier.fillMaxWidth()
                                ) {
                                    Text(
                                        text = "未分类 LoRA 使用全部触发词兜底执行",
                                        style = MaterialTheme.typography.labelMedium,
                                        color = colors.textPrimary,
                                        modifier = Modifier.weight(1f)
                                    )
                                    Switch(
                                        checked = state.includeUnclassified,
                                        onCheckedChange = { v -> onUpdateConfig { it.copy(includeUnclassified = v) } },
                                        colors = SwitchDefaults.colors(checkedThumbColor = Color.White, checkedTrackColor = colors.actionFill)
                                    )
                                }

                                // Highlighted Post-Generation Script Card
                                Surface(
                                    color = colors.surfaceElevated,
                                    border = BorderStroke(
                                        1.dp,
                                        if (state.autoRenameAndPreview) colors.accentPrimary else colors.borderSubtle
                                    ),
                                    shape = RoundedCornerShape(11.dp),
                                    modifier = Modifier.fillMaxWidth()
                                ) {
                                    Column(modifier = Modifier.padding(10.dp)) {
                                        Row(
                                            verticalAlignment = Alignment.CenterVertically,
                                            modifier = Modifier.fillMaxWidth()
                                        ) {
                                            Column(modifier = Modifier.weight(1f)) {
                                                Text(
                                                    text = "生成后脚本：自动改名并替换预览图",
                                                    style = MaterialTheme.typography.labelMedium,
                                                    fontWeight = FontWeight.SemiBold,
                                                    color = colors.textPrimary
                                                )
                                                Text(
                                                    text = "单 LoRA 内自动改为「${state.presetNamePrefix.ifBlank { "套装" }}1/2/3…」，并替换为生图成品",
                                                    style = MaterialTheme.typography.labelSmall,
                                                    color = colors.textSecondary
                                                )
                                            }
                                            Spacer(Modifier.width(8.dp))
                                            Switch(
                                                checked = state.autoRenameAndPreview,
                                                onCheckedChange = { v -> onUpdateConfig { it.copy(autoRenameAndPreview = v) } },
                                                colors = SwitchDefaults.colors(checkedThumbColor = Color.White, checkedTrackColor = colors.actionFill)
                                            )
                                        }
                                        AnimatedVisibility(visible = state.autoRenameAndPreview) {
                                            Row(
                                                verticalAlignment = Alignment.CenterVertically,
                                                modifier = Modifier.padding(top = 8.dp)
                                            ) {
                                                Text(
                                                    text = "命名前缀：",
                                                    style = MaterialTheme.typography.labelSmall,
                                                    color = colors.textSecondary
                                                )
                                                OutlinedTextField(
                                                    value = state.presetNamePrefix,
                                                    onValueChange = { v -> onUpdateConfig { it.copy(presetNamePrefix = v) } },
                                                    singleLine = true,
                                                    textStyle = MaterialTheme.typography.labelMedium.copy(color = colors.textPrimary),
                                                    colors = OutlinedTextFieldDefaults.colors(
                                                        focusedBorderColor = colors.accentPrimary,
                                                        unfocusedBorderColor = colors.borderSubtle
                                                    ),
                                                    modifier = Modifier
                                                        .width(100.dp)
                                                        .height(46.dp)
                                                )
                                                Spacer(Modifier.width(8.dp))
                                                Text(
                                                    text = "从 1 开始顺延",
                                                    style = MaterialTheme.typography.labelSmall,
                                                    color = colors.textSecondary
                                                )
                                            }
                                        }
                                    }
                                }

                                // Compact 3-Column Numeric Inputs
                                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                    CompactParamInput(
                                        label = "每组张数",
                                        value = state.batchCountText,
                                        onChange = { v -> onUpdateConfig { it.copy(batchCountText = v) } },
                                        keyboardType = KeyboardType.Number,
                                        modifier = Modifier.weight(1f)
                                    )
                                    CompactParamInput(
                                        label = "权重覆盖(空默认)",
                                        value = state.overrideStrengthText,
                                        onChange = { v -> onUpdateConfig { it.copy(overrideStrengthText = v) } },
                                        keyboardType = KeyboardType.Decimal,
                                        modifier = Modifier.weight(1f)
                                    )
                                    CompactParamInput(
                                        label = "间隔(秒)",
                                        value = state.cooldownSecText,
                                        onChange = { v -> onUpdateConfig { it.copy(cooldownSecText = v) } },
                                        keyboardType = KeyboardType.Decimal,
                                        modifier = Modifier.weight(1f)
                                    )
                                }

                                // Scan Button
                                Button(
                                    onClick = {
                                        onScanQueue()
                                        configExpanded = false
                                    },
                                    enabled = !state.isRunning && !state.isScanning,
                                    shape = RoundedCornerShape(11.dp),
                                    colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White),
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .height(42.dp)
                                ) {
                                    if (state.isScanning) {
                                        CircularProgressIndicator(
                                            color = Color.White,
                                            strokeWidth = 2.dp,
                                            modifier = Modifier.size(16.dp)
                                        )
                                        Spacer(Modifier.width(8.dp))
                                        Text("正在扫描目录与规则...", color = Color.White)
                                    } else {
                                        Icon(Icons.Rounded.Search, contentDescription = null, tint = Color.White, modifier = Modifier.size(18.dp))
                                        Spacer(Modifier.width(6.dp))
                                        Text("扫描目录并生成任务队列", color = Color.White, fontWeight = FontWeight.SemiBold)
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // 2. Execution Control & Progress Card
            item(key = "runner_card") {
                Surface(
                    color = colors.surfaceCard,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(14.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Column(
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                        modifier = Modifier.padding(12.dp)
                    ) {
                        Row(
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            if (!state.isRunning) {
                                Button(
                                    onClick = onStartBatch,
                                    enabled = state.tasks.isNotEmpty() && !state.isScanning,
                                    shape = RoundedCornerShape(10.dp),
                                    colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White),
                                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 8.dp),
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Icon(Icons.Rounded.PlayArrow, contentDescription = null, tint = Color.White, modifier = Modifier.size(18.dp))
                                    Spacer(Modifier.width(4.dp))
                                    Text("开始自动执行", color = Color.White, fontWeight = FontWeight.SemiBold)
                                }
                            } else {
                                OutlinedButton(
                                    onClick = onTogglePause,
                                    shape = RoundedCornerShape(10.dp),
                                    border = BorderStroke(1.dp, colors.accentCyan),
                                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Icon(
                                        imageVector = if (state.isPaused) Icons.Rounded.PlayArrow else Icons.Rounded.Pause,
                                        contentDescription = null,
                                        tint = colors.accentCyan,
                                        modifier = Modifier.size(17.dp)
                                    )
                                    Spacer(Modifier.width(4.dp))
                                    Text(if (state.isPaused) "继续" else "暂停", color = colors.accentCyan)
                                }
                                Button(
                                    onClick = onStopBatch,
                                    shape = RoundedCornerShape(10.dp),
                                    colors = ButtonDefaults.buttonColors(containerColor = colors.dangerFill, contentColor = Color.White),
                                    contentPadding = PaddingValues(horizontal = 10.dp, vertical = 8.dp),
                                    modifier = Modifier.weight(1f)
                                ) {
                                    Icon(Icons.Rounded.Stop, contentDescription = null, tint = Color.White, modifier = Modifier.size(17.dp))
                                    Spacer(Modifier.width(4.dp))
                                    Text("停止并中断", color = Color.White)
                                }
                            }

                            Surface(
                                color = colors.surfaceElevated,
                                border = BorderStroke(1.dp, colors.borderSubtle),
                                shape = RoundedCornerShape(10.dp),
                                modifier = Modifier.clickable { showLogsSheet = true }
                            ) {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 9.dp)
                                ) {
                                    Icon(Icons.Rounded.Terminal, contentDescription = "日志", tint = colors.textSecondary, modifier = Modifier.size(16.dp))
                                    Spacer(Modifier.width(4.dp))
                                    Text("日志(${state.logs.size})", style = MaterialTheme.typography.labelSmall, color = colors.textPrimary)
                                }
                            }
                        }

                        // Progress Bar & Status Summary
                        val fraction = if (state.progressTotal > 0) {
                            (state.progressDone.toFloat() / state.progressTotal.toFloat()).coerceIn(0f, 1f)
                        } else 0f
                        LinearProgressIndicator(
                            progress = { fraction },
                            color = colors.accentPrimary,
                            trackColor = colors.surfaceElevated,
                            modifier = Modifier
                                .fillMaxWidth()
                                .height(6.dp)
                                .clip(RoundedCornerShape(4.dp))
                        )

                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                text = state.progressSummary,
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.textSecondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.weight(1f)
                            )
                            Text(
                                text = state.queueStatsSummary,
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.accentPrimary,
                                fontWeight = FontWeight.Medium
                            )
                        }

                        if (state.tasks.isNotEmpty()) {
                            Row(
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                SmallPillChip("全选", onSelectAllTasks)
                                SmallPillChip("反选", onInvertTasks)
                                SmallPillChip("重置状态", onResetTaskStates)
                            }
                        }
                    }
                }
            }

            // 3. Task Queue Items (or Empty Hint)
            if (state.tasks.isEmpty()) {
                item(key = "empty_hint") {
                    Surface(
                        color = colors.surfaceCard,
                        border = BorderStroke(1.dp, colors.borderSubtle),
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(
                            horizontalAlignment = Alignment.CenterHorizontally,
                            modifier = Modifier.padding(horizontal = 20.dp, vertical = 32.dp)
                        ) {
                            Icon(
                                imageVector = Icons.Rounded.Bolt,
                                contentDescription = null,
                                tint = colors.accentPrimary.copy(alpha = 0.7f),
                                modifier = Modifier.size(34.dp)
                            )
                            Spacer(Modifier.height(8.dp))
                            Text(
                                text = "选择目录与排序后点击「扫描目录并生成任务队列」",
                                style = MaterialTheme.typography.bodyMedium,
                                color = colors.textPrimary,
                                fontWeight = FontWeight.SemiBold
                            )
                            Spacer(Modifier.height(4.dp))
                            Text(
                                text = "将严格按 LoRA 管理器目录层级与排序顺序自动展开 [角色基础N + 服装N-M] 及预设组合",
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.textSecondary
                            )
                        }
                    }
                }
            } else {
                items(state.tasks, key = { it.uid }) { task ->
                    AutoBatchTaskCard(
                        task = task,
                        onToggleEnabled = { onToggleTaskEnabled(task.uid) }
                    )
                }
            }
        }
    }

    // ---- Bottom Sheets ----

    if (showFolderSheet) {
        BatchFolderPickerSheet(
            state = state,
            onSelectFolder = { folder ->
                onUpdateConfig { it.copy(selectedFolder = folder) }
                showFolderSheet = false
            },
            onToggleExpand = onToggleFolderExpanded,
            onExpandAll = onExpandAllFolders,
            onCollapseAll = onCollapseAllFolders,
            onDismiss = { showFolderSheet = false }
        )
    }

    if (showSortSheet) {
        SimpleOptionBottomSheet(
            title = "选择 LoRA 排序方式（13种）",
            options = AutoBatchSortOption.entries.map { it to it.label },
            selected = state.sortBy,
            onSelect = { opt ->
                onUpdateConfig { it.copy(sortBy = opt) }
                showSortSheet = false
            },
            onDismiss = { showSortSheet = false }
        )
    }

    if (showTraversalSheet) {
        SimpleOptionBottomSheet(
            title = "选择目录遍历方式",
            options = AutoBatchTraversalMode.entries.map { it to it.label },
            selected = state.traversalMode,
            onSelect = { mode ->
                onUpdateConfig { it.copy(traversalMode = mode) }
                showTraversalSheet = false
            },
            onDismiss = { showTraversalSheet = false }
        )
    }

    if (showComboModeSheet) {
        SimpleOptionBottomSheet(
            title = "选择生成内容（角色基础 / 预设组合）",
            options = AutoBatchComboMode.entries.map { it to it.label },
            selected = state.comboMode,
            onSelect = { mode ->
                onUpdateConfig { it.copy(comboMode = mode) }
                showComboModeSheet = false
            },
            onDismiss = { showComboModeSheet = false }
        )
    }

    if (showNodeSheet) {
        val nodeOptions = buildList {
            add("__AUTO__" to "自动（全部兼容 LoRA 节点）")
            state.targetNodes.forEach { n -> add(n.registryKey to "${n.title} (#${n.nodeIdRaw})") }
        }
        SimpleOptionBottomSheet(
            title = "选择目标工作流 LoRA 节点",
            options = nodeOptions,
            selected = state.selectedNodeRegistryKey,
            onSelect = { key ->
                onUpdateConfig { it.copy(selectedNodeRegistryKey = key) }
                showNodeSheet = false
            },
            onDismiss = { showNodeSheet = false }
        )
    }

    if (showLogsSheet) {
        ModalBottomSheet(
            onDismissRequest = { showLogsSheet = false },
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = colors.surfaceCard
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(horizontal = 16.dp)
                    .padding(bottom = 24.dp)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Text(
                        text = "运行日志 (${state.logs.size})",
                        style = MaterialTheme.typography.titleMedium,
                        color = colors.textPrimary,
                        modifier = Modifier.weight(1f)
                    )
                    TextButton(onClick = onClearLogs) {
                        Text("清空", color = colors.textSecondary)
                    }
                }
                HorizontalDivider(color = colors.borderSubtle)
                Spacer(Modifier.height(8.dp))
                if (state.logs.isEmpty()) {
                    Text(
                        text = "暂无日志",
                        style = MaterialTheme.typography.bodyMedium,
                        color = colors.textSecondary,
                        modifier = Modifier.padding(vertical = 24.dp)
                    )
                } else {
                    LazyColumn(
                        verticalArrangement = Arrangement.spacedBy(4.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(max = 380.dp)
                    ) {
                        items(state.logs.reversed()) { line ->
                            Text(
                                text = line,
                                fontFamily = FontFamily.Monospace,
                                fontSize = 11.5.sp,
                                lineHeight = 16.sp,
                                color = colors.textSecondary
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun AutoBatchTaskCard(
    task: AutoBatchTaskItem,
    onToggleEnabled: () -> Unit
) {
    val colors = LocalComfyColors.current
    val statusColor = when (task.status) {
        AutoBatchTaskStatus.PENDING -> colors.textSecondary
        AutoBatchTaskStatus.RUNNING -> colors.accentCyan
        AutoBatchTaskStatus.COMPLETED -> colors.statusGreen
        AutoBatchTaskStatus.FAILED -> colors.statusRed
        AutoBatchTaskStatus.SKIPPED -> colors.textSecondary
    }

    Surface(
        color = colors.surfaceCard,
        border = BorderStroke(
            1.dp,
            if (task.status == AutoBatchTaskStatus.RUNNING) colors.accentCyan else colors.borderSubtle
        ),
        shape = RoundedCornerShape(12.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 8.dp, vertical = 8.dp)
        ) {
            Checkbox(
                checked = task.isEnabled,
                onCheckedChange = { onToggleEnabled() },
                colors = CheckboxDefaults.colors(checkedColor = colors.accentPrimary),
                modifier = Modifier.size(32.dp)
            )
            Spacer(Modifier.width(4.dp))
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = "#${task.index}",
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                        fontWeight = FontWeight.Bold
                    )
                    Spacer(Modifier.width(6.dp))
                    Text(
                        text = task.lora.modelName,
                        style = MaterialTheme.typography.bodyMedium,
                        fontSize = 13.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = colors.textPrimary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f)
                    )
                    Spacer(Modifier.width(6.dp))
                    Text(
                        text = task.strengthDisplay,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.accentCyan
                    )
                }

                Spacer(Modifier.height(4.dp))

                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp)
                ) {
                    Surface(
                        color = colors.accentPrimary.copy(alpha = 0.16f),
                        shape = RoundedCornerShape(7.dp)
                    ) {
                        Text(
                            text = task.comboTitle,
                            style = MaterialTheme.typography.labelSmall,
                            color = colors.accentPrimary,
                            fontWeight = FontWeight.SemiBold,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.padding(horizontal = 7.dp, vertical = 2.dp)
                        )
                    }
                    Text(
                        text = task.folderDisplay,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f)
                    )
                }

                Spacer(Modifier.height(3.dp))

                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = task.triggerPreview,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary.copy(alpha = 0.85f),
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f)
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = task.statusDetail.ifBlank { task.status.label },
                        style = MaterialTheme.typography.labelSmall,
                        color = statusColor,
                        fontWeight = FontWeight.SemiBold,
                        maxLines = 1
                    )
                }
            }
        }
    }
}

@Composable
private fun SelectorRowButton(
    label: String,
    value: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceElevated,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(10.dp),
        modifier = modifier.clickable(onClick = onClick)
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 10.dp, vertical = 8.dp)
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = label,
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary,
                    fontSize = 10.5.sp
                )
                Text(
                    text = value,
                    style = MaterialTheme.typography.labelMedium,
                    color = colors.textPrimary,
                    fontWeight = FontWeight.Medium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }
            Icon(
                imageVector = Icons.Rounded.KeyboardArrowDown,
                contentDescription = null,
                tint = colors.textSecondary,
                modifier = Modifier.size(18.dp)
            )
        }
    }
}

@Composable
private fun CompactParamInput(
    label: String,
    value: String,
    onChange: (String) -> Unit,
    keyboardType: KeyboardType,
    modifier: Modifier = Modifier
) {
    val colors = LocalComfyColors.current
    Column(modifier = modifier) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelSmall,
            color = colors.textSecondary,
            fontSize = 10.5.sp,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis
        )
        Spacer(Modifier.height(3.dp))
        OutlinedTextField(
            value = value,
            onValueChange = onChange,
            singleLine = true,
            keyboardOptions = KeyboardOptions(keyboardType = keyboardType),
            textStyle = MaterialTheme.typography.labelMedium.copy(color = colors.textPrimary),
            colors = OutlinedTextFieldDefaults.colors(
                focusedBorderColor = colors.accentPrimary,
                unfocusedBorderColor = colors.borderSubtle
            ),
            modifier = Modifier
                .fillMaxWidth()
                .height(48.dp)
        )
    }
}

@Composable
private fun SmallPillChip(text: String, onClick: () -> Unit) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceElevated,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(8.dp),
        modifier = Modifier.clickable(onClick = onClick)
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall,
            color = colors.textPrimary,
            modifier = Modifier.padding(horizontal = 10.dp, vertical = 5.dp)
        )
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun <T> SimpleOptionBottomSheet(
    title: String,
    options: List<Pair<T, String>>,
    selected: T,
    onSelect: (T) -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = colors.surfaceCard
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp)
                .padding(bottom = 24.dp)
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.titleMedium,
                color = colors.textPrimary,
                modifier = Modifier.padding(bottom = 10.dp)
            )
            LazyColumn(
                verticalArrangement = Arrangement.spacedBy(4.dp),
                modifier = Modifier.heightIn(max = 420.dp)
            ) {
                items(options) { (value, label) ->
                    val isSel = value == selected
                    Surface(
                        color = if (isSel) colors.accentPrimary.copy(alpha = 0.16f) else Color.Transparent,
                        shape = RoundedCornerShape(10.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .clickable { onSelect(value) }
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 11.dp)
                        ) {
                            Text(
                                text = label,
                                style = MaterialTheme.typography.bodyMedium,
                                color = if (isSel) colors.accentPrimary else colors.textPrimary,
                                fontWeight = if (isSel) FontWeight.SemiBold else FontWeight.Normal,
                                modifier = Modifier.weight(1f)
                            )
                            if (isSel) {
                                Icon(
                                    imageVector = Icons.Rounded.Check,
                                    contentDescription = null,
                                    tint = colors.accentPrimary,
                                    modifier = Modifier.size(18.dp)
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
private fun BatchFolderPickerSheet(
    state: AutoBatchState,
    onSelectFolder: (String?) -> Unit,
    onToggleExpand: (String) -> Unit,
    onExpandAll: () -> Unit,
    onCollapseAll: () -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    var query by remember { mutableStateOf("") }
    val visibleRows = remember(state.folderTree, state.expandedFolderPaths, query) {
        FolderTreeBuilder.flattenVisible(state.folderTree, state.expandedFolderPaths, query)
    }

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
        containerColor = colors.surfaceCard
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 16.dp)
                .padding(bottom = 24.dp)
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth()
            ) {
                Text(
                    text = "选择 LoRA 目录层级",
                    style = MaterialTheme.typography.titleMedium,
                    color = colors.textPrimary,
                    modifier = Modifier.weight(1f)
                )
                TextButton(onClick = onExpandAll) { Text("展开", color = colors.accentPrimary) }
                TextButton(onClick = onCollapseAll) { Text("收起", color = colors.textSecondary) }
            }

            OutlinedTextField(
                value = query,
                onValueChange = { query = it },
                placeholder = { Text("过滤目录名称...", style = MaterialTheme.typography.bodyMedium, color = colors.textSecondary) },
                singleLine = true,
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = colors.accentPrimary,
                    unfocusedBorderColor = colors.borderSubtle
                ),
                modifier = Modifier
                    .fillMaxWidth()
                    .padding(bottom = 8.dp)
            )

            // Root Folder Option
            val rootSelected = state.selectedFolder.isNullOrBlank()
            Surface(
                color = if (rootSelected) colors.accentPrimary.copy(alpha = 0.16f) else colors.surfaceElevated,
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable { onSelectFolder(null) }
                    .padding(bottom = 4.dp)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp)
                ) {
                    Icon(Icons.Rounded.Folder, contentDescription = null, tint = colors.accentPrimary, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = "全部目录（根目录）",
                        style = MaterialTheme.typography.bodyMedium,
                        color = if (rootSelected) colors.accentPrimary else colors.textPrimary,
                        fontWeight = FontWeight.SemiBold,
                        modifier = Modifier.weight(1f)
                    )
                    if (rootSelected) {
                        Icon(Icons.Rounded.Check, contentDescription = null, tint = colors.accentPrimary, modifier = Modifier.size(18.dp))
                    }
                }
            }

            Spacer(Modifier.height(4.dp))

            LazyColumn(
                verticalArrangement = Arrangement.spacedBy(2.dp),
                modifier = Modifier
                    .fillMaxWidth()
                    .heightIn(max = 380.dp)
            ) {
                items(visibleRows, key = { it.node.fullPath }) { row ->
                    val isSel = state.selectedFolder.equals(row.node.fullPath, ignoreCase = true)
                    Surface(
                        color = if (isSel) colors.accentPrimary.copy(alpha = 0.16f) else Color.Transparent,
                        shape = RoundedCornerShape(9.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .padding(start = (row.node.depth * 14).dp)
                    ) {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier
                                .fillMaxWidth()
                                .clickable { onSelectFolder(row.node.fullPath) }
                                .padding(horizontal = 6.dp, vertical = 7.dp)
                        ) {
                            if (row.node.hasChildren) {
                                IconButton(
                                    onClick = { onToggleExpand(row.node.fullPath) },
                                    modifier = Modifier.size(28.dp)
                                ) {
                                    Icon(
                                        imageVector = if (row.isExpanded) Icons.Rounded.ExpandMore else Icons.Rounded.ChevronRight,
                                        contentDescription = null,
                                        tint = colors.textSecondary,
                                        modifier = Modifier.size(18.dp)
                                    )
                                }
                            } else {
                                Spacer(Modifier.width(28.dp))
                            }
                            Icon(
                                imageVector = Icons.Rounded.Folder,
                                contentDescription = null,
                                tint = if (isSel) colors.accentPrimary else colors.textSecondary,
                                modifier = Modifier.size(16.dp)
                            )
                            Spacer(Modifier.width(6.dp))
                            Text(
                                text = row.node.name,
                                style = MaterialTheme.typography.bodyMedium,
                                color = if (isSel) colors.accentPrimary else colors.textPrimary,
                                fontWeight = if (isSel) FontWeight.SemiBold else FontWeight.Normal,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                                modifier = Modifier.weight(1f)
                            )
                            if (isSel) {
                                Icon(Icons.Rounded.Check, contentDescription = null, tint = colors.accentPrimary, modifier = Modifier.size(16.dp))
                            }
                        }
                    }
                }
            }
        }
    }
}
