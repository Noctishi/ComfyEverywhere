package com.comfyflow.app.ui.screens

import androidx.compose.animation.animateColorAsState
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
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Apps
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.CleaningServices
import androidx.compose.material.icons.rounded.DarkMode
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Edit
import androidx.compose.material.icons.rounded.Fullscreen
import androidx.compose.material.icons.rounded.Lan
import androidx.compose.material.icons.rounded.LightMode
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Speed
import androidx.compose.material.icons.rounded.SwapHoriz
import androidx.compose.material.icons.rounded.SystemUpdate
import androidx.compose.material.icons.rounded.Tune
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.comfyflow.app.data.AppSettings
import com.comfyflow.app.data.ConnectionStatus
import com.comfyflow.app.data.ConnectionTestResult
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.ThemeMode
import com.comfyflow.app.ui.components.ServerEditorForm
import com.comfyflow.app.ui.theme.LocalComfyColors
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsScreen(
    cacheStatus: String,
    cacheCommand: (String) -> Unit,
    profiles: List<ServerProfile>,
    activeProfile: ServerProfile?,
    connectionStatus: ConnectionStatus,
    settings: AppSettings,
    onSelectProfile: (String) -> Unit,
    onSaveProfile: (ServerProfile) -> Unit,
    onDeleteProfile: (String) -> Unit,
    onTestConnection: suspend (ServerProfile) -> ConnectionTestResult,
    onUpdateSettings: ((AppSettings) -> AppSettings) -> Unit,
    onOpenAppLibrary: () -> Unit,
    onToggleAppMode: () -> Unit,
    onReloadWorkspace: () -> Unit,
    onEnterFullscreen: () -> Unit,
    onClearCache: () -> Unit,
    onCheckUpdateNow: () -> Unit,
    currentVersionName: String,
    isCheckingUpdate: Boolean,
    onToast: (String) -> Unit
) {
    val colors = LocalComfyColors.current
    val scope = rememberCoroutineScope()
    var editingProfile by remember { mutableStateOf<ServerProfile?>(null) }
    var showAdvancedSubmenu by remember { mutableStateOf(false) }

    if (showAdvancedSubmenu) {
        AdvancedSettingsSubmenu(
            settings = settings,
            onUpdateSettings = onUpdateSettings,
            onBack = { showAdvancedSubmenu = false }
        )
        return
    }

    Column(
        verticalArrangement = Arrangement.spacedBy(16.dp),
        modifier = Modifier
            .fillMaxSize()
            .background(colors.bgDeep)
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 14.dp)
    ) {
        // Header
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.weight(1f)) {
                Text("设置", style = MaterialTheme.typography.titleLarge, color = colors.textPrimary)
                Text("工作台控制、服务器连接与偏好设置", style = MaterialTheme.typography.labelMedium, color = colors.textSecondary)
            }
            Surface(
                color = colors.actionFill,
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.clickable {
                    editingProfile = ServerProfile(name = "新 ComfyUI 服务器")
                }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp)
                ) {
                    Icon(Icons.Rounded.Add, contentDescription = null, tint = Color.White, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(4.dp))
                    Text("新增服务器", style = MaterialTheme.typography.labelMedium, color = Color.White, fontWeight = FontWeight.SemiBold)
                }
            }
        }

        // Workspace Quick Controls Card (moved from Workspace top bar to maximize screen space!)
        Surface(
            color = colors.surfaceCard,
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(10.dp),
                modifier = Modifier.padding(14.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = "工作台控制",
                        style = MaterialTheme.typography.titleMedium,
                        color = colors.textPrimary,
                        modifier = Modifier.weight(1f)
                    )
                    activeProfile?.let { prof ->
                        val dotColor = when (connectionStatus) {
                            ConnectionStatus.CONNECTED -> colors.statusGreen
                            ConnectionStatus.CONNECTING -> colors.statusAmber
                            else -> colors.statusRed
                        }
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Box(Modifier.size(7.dp).clip(CircleShape).background(dotColor))
                            Spacer(Modifier.width(5.dp))
                            Text(
                                text = prof.name,
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.textSecondary,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis
                            )
                        }
                    }
                }

                Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                    WorkspaceActionTile(
                        icon = Icons.Rounded.Apps,
                        label = "应用库",
                        accent = colors.accentPrimary,
                        onClick = onOpenAppLibrary,
                        modifier = Modifier.weight(1f)
                    )
                    WorkspaceActionTile(
                        icon = Icons.Rounded.SwapHoriz,
                        label = "应用 / 节点",
                        accent = colors.accentCyan,
                        onClick = onToggleAppMode,
                        modifier = Modifier.weight(1f)
                    )
                }

                Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                    WorkspaceActionTile(
                        icon = Icons.Rounded.Refresh,
                        label = "刷新工作台",
                        accent = colors.statusGreen,
                        onClick = onReloadWorkspace,
                        modifier = Modifier.weight(1f)
                    )
                    WorkspaceActionTile(
                        icon = Icons.Rounded.Fullscreen,
                        label = "全屏沉浸",
                        accent = colors.textPrimary,
                        onClick = onEnterFullscreen,
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }

        Surface(
            color = colors.surfaceCard,
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Icon(Icons.Rounded.Speed, contentDescription = null, tint = colors.accentPrimary)
                    Spacer(Modifier.width(8.dp))
                    Text("极速启动", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                }
                SettingToggleRow(
                    title = "保留工作台与节点缓存",
                    subtitle = "返回桌面时保留工作台。冷启动会先向服务器核对版本。",
                    checked = settings.fastStart,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(fastStart = checked) } }
                )
                HorizontalDivider(color = colors.borderSubtle)
                Text(if (settings.fastStart) cacheStatus else "已暂停，已有缓存保留在手机上",
                    style = MaterialTheme.typography.bodyMedium, color = colors.accentPrimary)
                Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                    OutlinedButton(onClick = { cacheCommand("sync") }, enabled = settings.fastStart,
                        modifier = Modifier.weight(1f), shape = RoundedCornerShape(12.dp)) {
                        Text("同步变更")
                    }
                    OutlinedButton(onClick = { cacheCommand("clear") },
                        modifier = Modifier.weight(1f), shape = RoundedCornerShape(12.dp)) {
                        Text("清空手机缓存")
                    }
                }
                Text("需在单用户后端安装 FastStart 1.2.0 并通过局域网直连。缓存按服务器保存，LoRA 等选项自动更新。清空仅影响当前服务器的手机副本。",
                    style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
            }
        }

        // Server Profiles Section
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            profiles.forEach { profile ->
                val isActive = profile.id == activeProfile?.id
                val surface by animateColorAsState(
                    targetValue = if (isActive) MaterialTheme.colorScheme.primaryContainer else colors.surfaceCard,
                    label = "Active server"
                )
                Surface(
                    color = surface,
                    border = BorderStroke(
                        width = 1.dp,
                        color = if (isActive) colors.accentPrimary else colors.borderSubtle
                    ),
                    shape = RoundedCornerShape(18.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { onSelectProfile(profile.id) }
                ) {
                    Column(modifier = Modifier.padding(14.dp)) {
                        Row(verticalAlignment = Alignment.CenterVertically) {
                            Box(
                                contentAlignment = Alignment.Center,
                                modifier = Modifier
                                    .size(38.dp)
                                    .clip(RoundedCornerShape(11.dp))
                                    .background(
                                        if (isActive) colors.accentPrimary.copy(alpha = 0.18f)
                                        else colors.surfaceElevated
                                    )
                            ) {
                                Icon(
                                    imageVector = if (isActive) Icons.Rounded.CheckCircle else Icons.Rounded.Lan,
                                    contentDescription = null,
                                    tint = if (isActive) colors.accentPrimary else colors.textSecondary,
                                    modifier = Modifier.size(20.dp)
                                )
                            }
                            Spacer(Modifier.width(12.dp))
                            Column(modifier = Modifier.weight(1f)) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Text(
                                        text = profile.name,
                                        style = MaterialTheme.typography.titleMedium,
                                        color = colors.textPrimary,
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                        modifier = Modifier.weight(1f, fill = false)
                                    )
                                    if (isActive) {
                                        Spacer(Modifier.width(8.dp))
                                        val dotColor = when (connectionStatus) {
                                            ConnectionStatus.CONNECTED -> colors.statusGreen
                                            ConnectionStatus.CONNECTING -> colors.statusAmber
                                            else -> colors.statusRed
                                        }
                                        val statusLabel = when (connectionStatus) {
                                            ConnectionStatus.CONNECTED -> "在线"
                                            ConnectionStatus.CONNECTING -> "连接中"
                                            else -> "未连上"
                                        }
                                        Surface(
                                            color = dotColor.copy(alpha = 0.16f),
                                            shape = RoundedCornerShape(6.dp)
                                        ) {
                                            Row(
                                                verticalAlignment = Alignment.CenterVertically,
                                                modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                            ) {
                                                Box(Modifier.size(6.dp).clip(CircleShape).background(dotColor))
                                                Spacer(Modifier.width(4.dp))
                                                Text(statusLabel, style = MaterialTheme.typography.labelSmall, color = dotColor)
                                            }
                                        }
                                    }
                                }
                                Text(
                                    text = profile.baseUrl,
                                    style = MaterialTheme.typography.labelMedium,
                                    color = colors.textSecondary,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis
                                )
                            }

                            IconButton(
                                onClick = {
                                    scope.launch {
                                        val res = onTestConnection(profile)
                                        onToast(
                                            if (res.success) "连接正常 (${res.latencyMs}ms)" +
                                                if (res.loraManagerAvailable) " · LoRA 管理器就绪" else ""
                                            else (res.errorMessage ?: "测速失败")
                                        )
                                    }
                                },
                                modifier = Modifier.size(34.dp)
                            ) {
                                Icon(Icons.Rounded.Speed, contentDescription = "测速", tint = colors.accentCyan, modifier = Modifier.size(18.dp))
                            }
                            IconButton(
                                onClick = { editingProfile = profile },
                                modifier = Modifier.size(34.dp)
                            ) {
                                Icon(Icons.Rounded.Edit, contentDescription = "编辑", tint = colors.textSecondary, modifier = Modifier.size(18.dp))
                            }
                            if (profiles.size > 1) {
                                IconButton(
                                    onClick = { onDeleteProfile(profile.id) },
                                    modifier = Modifier.size(34.dp)
                                ) {
                                    Icon(Icons.Rounded.DeleteOutline, contentDescription = "删除", tint = colors.statusRed, modifier = Modifier.size(18.dp))
                                }
                            }
                        }

                        // Metadata pills row
                        if (!profile.gpuName.isNullOrBlank() || profile.lastLatencyMs != null || profile.loraManagerDetected) {
                            Spacer(Modifier.height(10.dp))
                            Row(
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                profile.lastLatencyMs?.let { ms ->
                                    SmallTag("${ms}ms", colors.statusGreen)
                                }
                                if (profile.loraManagerDetected) {
                                    SmallTag("LoRA Manager", colors.accentCyan)
                                }
                                profile.gpuName?.takeIf { it.isNotBlank() }?.let { gpu ->
                                    SmallTag(gpu.take(22), colors.textSecondary)
                                }
                            }
                        }
                    }
                }
            }
        }

        // Preferences Card
        Surface(
            color = colors.surfaceCard,
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text("主题与交互", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)

                Row(horizontalArrangement = Arrangement.spacedBy(10.dp), modifier = Modifier.fillMaxWidth()) {
                    val isDarkSelected = settings.themeMode != ThemeMode.LIGHT
                    listOf(
                        Triple(ThemeMode.DARK, "暗色模式", Icons.Rounded.DarkMode),
                        Triple(ThemeMode.LIGHT, "亮色模式", Icons.Rounded.LightMode)
                    ).forEach { (mode, label, icon) ->
                        val selected = if (mode == ThemeMode.DARK) isDarkSelected else !isDarkSelected
                        Surface(
                            color = if (selected) colors.accentPrimary.copy(alpha = 0.16f) else colors.surfaceElevated,
                            border = BorderStroke(
                                width = if (selected) 1.5.dp else 1.dp,
                                color = if (selected) colors.accentPrimary else colors.borderSubtle
                            ),
                            shape = RoundedCornerShape(13.dp),
                            modifier = Modifier
                                .weight(1f)
                                .clickable { onUpdateSettings { it.copy(themeMode = mode) } }
                        ) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.Center,
                                modifier = Modifier.padding(horizontal = 12.dp, vertical = 11.dp)
                            ) {
                                Icon(
                                    imageVector = icon,
                                    contentDescription = label,
                                    tint = if (selected) colors.accentPrimary else colors.textSecondary,
                                    modifier = Modifier.size(18.dp)
                                )
                                Spacer(Modifier.width(7.dp))
                                Text(
                                    text = label,
                                    style = MaterialTheme.typography.labelLarge,
                                    color = if (selected) colors.accentPrimary else colors.textPrimary,
                                    fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium
                                )
                            }
                        }
                    }
                }

                HorizontalDivider(color = colors.borderSubtle)

                SettingToggleRow(
                    title = "应用视图运行后自动跳转输出页",
                    subtitle = "在「编辑与运行」点击运行后自动切至「输出」页，单次任务结束或取消后自动返回「编辑与运行」",
                    checked = settings.appModeAutoSwitchOutput,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(appModeAutoSwitchOutput = checked) } }
                )

                SettingToggleRow(
                    title = "发送 LoRA 后自动切回工作台",
                    subtitle = "在 LoRA 管理器点击发送到工作流后立即跳转查看",
                    checked = settings.autoSwitchAfterLoraSend,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(autoSwitchAfterLoraSend = checked) } }
                )

                SettingToggleRow(
                    title = "加载原生应用时自动进入应用模式",
                    subtitle = "从应用库打开 .app.json 或配置了应用构建器的工作流时自动切换",
                    checked = settings.preferAppModeOnLoad,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(preferAppModeOnLoad = checked) } }
                )

                SettingToggleRow(
                    title = "生图完成系统通知",
                    subtitle = "队列生成结束后通过系统通知提醒",
                    checked = settings.enableNotifications,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(enableNotifications = checked) } }
                )

                HorizontalDivider(color = colors.borderSubtle)

                // Advanced Options Secondary Menu Entry
                Surface(
                    color = colors.surfaceElevated,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(13.dp),
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { showAdvancedSubmenu = true }
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        modifier = Modifier.padding(horizontal = 13.dp, vertical = 12.dp)
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.Tune,
                            contentDescription = "高级选项",
                            tint = colors.accentPrimary,
                            modifier = Modifier.size(19.dp)
                        )
                        Spacer(Modifier.width(10.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = "高级选项",
                                style = MaterialTheme.typography.bodyMedium,
                                color = colors.textPrimary,
                                fontWeight = FontWeight.SemiBold
                            )
                            Text(
                                text = "移动端工作台紧凑自适应缩放 · 滚动与触控微调",
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.textSecondary
                            )
                        }
                        Icon(
                            imageVector = Icons.Rounded.ChevronRight,
                            contentDescription = null,
                            tint = colors.textSecondary,
                            modifier = Modifier.size(20.dp)
                        )
                    }
                }

                OutlinedButton(
                    onClick = {
                        onClearCache()
                        onToast("已清理内置网页缓存")
                    },
                    shape = RoundedCornerShape(12.dp),
                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 10.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Icon(Icons.Rounded.CleaningServices, contentDescription = null, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("清理内置页面缓存")
                }
            }
        }

        // Software Update (OTA) Card
        Surface(
            color = colors.surfaceCard,
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(12.dp),
                modifier = Modifier.padding(16.dp)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Icon(
                        imageVector = Icons.Rounded.SystemUpdate,
                        contentDescription = null,
                        tint = colors.accentPrimary,
                        modifier = Modifier.size(20.dp)
                    )
                    Spacer(Modifier.width(8.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("软件更新 (OTA)", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                        Text("当前版本：v$currentVersionName", style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
                    }
                    SmallTag(
                        text = if (settings.autoCheckUpdates) "自动检测" else "手动模式",
                        color = if (settings.autoCheckUpdates) colors.accentPrimary else colors.textSecondary
                    )
                }

                SettingToggleRow(
                    title = "启动时自动检测更新",
                    subtitle = "连接 GitHub Releases 检测新版本并提示软件内一键升级（可随时关闭）",
                    checked = settings.autoCheckUpdates,
                    onCheckedChange = { checked ->
                        onUpdateSettings { it.copy(autoCheckUpdates = checked) }
                        onToast(if (checked) "已开启自动检测更新" else "已关闭自动检测更新")
                    }
                )

                OutlinedButton(
                    onClick = onCheckUpdateNow,
                    enabled = !isCheckingUpdate,
                    shape = RoundedCornerShape(12.dp),
                    contentPadding = PaddingValues(horizontal = 14.dp, vertical = 10.dp),
                    modifier = Modifier.fillMaxWidth()
                ) {
                    Icon(Icons.Rounded.Refresh, contentDescription = null, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(6.dp))
                    Text(if (isCheckingUpdate) "正在检测 GitHub 最新版本..." else "立即检查更新")
                }
            }
        }

        // Concise Usage Tips
        Surface(
            color = colors.surfaceCard.copy(alpha = 0.7f),
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(16.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(5.dp),
                modifier = Modifier.padding(14.dp)
            ) {
                Text("LoRA 管理器联动说明", style = MaterialTheme.typography.titleMedium, color = colors.textPrimary)
                Text(
                    text = "• 应用工作台与内置 LoRA 管理器 (/loras) 采用双保活联动，切换标签页不会重载工作流。",
                    style = MaterialTheme.typography.labelMedium,
                    color = colors.textSecondary
                )
                Text(
                    text = "• 请确保当前工作流中包含 Lora Loader (LoraManager) 或 Lora Stacker 等兼容节点，在 LoRA 页面点击「发送到工作流」即可实时注入。",
                    style = MaterialTheme.typography.labelMedium,
                    color = colors.textSecondary
                )
            }
        }

        Spacer(Modifier.height(10.dp))
    }

    editingProfile?.let { draft ->
        val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
        ModalBottomSheet(
            onDismissRequest = { editingProfile = null },
            sheetState = sheetState,
            containerColor = colors.surfaceCard
        ) {
            Column(
                modifier = Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 18.dp)
                    .padding(bottom = 28.dp)
            ) {
                Text(
                    text = if (profiles.any { it.id == draft.id }) "编辑服务器" else "新增 ComfyUI 服务器",
                    style = MaterialTheme.typography.titleLarge,
                    color = colors.textPrimary
                )
                Spacer(Modifier.height(14.dp))
                ServerEditorForm(
                    initialProfile = draft,
                    submitButtonText = "保存并连接",
                    onTestConnection = onTestConnection,
                    onSave = { saved ->
                        onSaveProfile(saved)
                        editingProfile = null
                    }
                )
            }
        }
    }
}

@Composable
private fun WorkspaceActionTile(
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    label: String,
    accent: Color,
    onClick: () -> Unit,
    modifier: Modifier = Modifier
) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceElevated,
        border = BorderStroke(1.dp, colors.borderSubtle),
        shape = RoundedCornerShape(13.dp),
        modifier = modifier.clickable(onClick = onClick)
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.Center,
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 12.dp)
        ) {
            Icon(icon, contentDescription = label, tint = accent, modifier = Modifier.size(18.dp))
            Spacer(Modifier.width(7.dp))
            Text(
                text = label,
                style = MaterialTheme.typography.labelMedium,
                color = colors.textPrimary,
                fontWeight = FontWeight.SemiBold,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis
            )
        }
    }
}

@Composable
private fun SmallTag(text: String, color: Color) {
    Surface(
        color = color.copy(alpha = 0.14f),
        shape = RoundedCornerShape(7.dp)
    ) {
        Text(
            text = text,
            style = MaterialTheme.typography.labelSmall,
            color = color,
            maxLines = 1,
            overflow = TextOverflow.Ellipsis,
            modifier = Modifier.padding(horizontal = 7.dp, vertical = 3.dp)
        )
    }
}

@Composable
private fun AdvancedSettingsSubmenu(
    settings: AppSettings,
    onUpdateSettings: ((AppSettings) -> AppSettings) -> Unit,
    onBack: () -> Unit
) {
    val colors = LocalComfyColors.current
    Column(
        verticalArrangement = Arrangement.spacedBy(14.dp),
        modifier = Modifier
            .fillMaxSize()
            .background(colors.bgDeep)
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 16.dp, vertical = 14.dp)
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier.fillMaxWidth()
        ) {
            Surface(
                color = colors.surfaceCard,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.clickable(onClick = onBack)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 10.dp, vertical = 8.dp)
                ) {
                    Icon(
                        imageVector = Icons.AutoMirrored.Rounded.ArrowBack,
                        contentDescription = "返回",
                        tint = colors.textPrimary,
                        modifier = Modifier.size(18.dp)
                    )
                    Spacer(Modifier.width(4.dp))
                    Text("返回", style = MaterialTheme.typography.labelMedium, color = colors.textPrimary)
                }
            }
            Spacer(Modifier.width(12.dp))
            Column {
                Text("高级选项", style = MaterialTheme.typography.titleLarge, color = colors.textPrimary)
                Text("移动端网页内核适配与触控微调", style = MaterialTheme.typography.labelMedium, color = colors.textSecondary)
            }
        }

        Surface(
            color = colors.surfaceCard,
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(18.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(
                verticalArrangement = Arrangement.spacedBy(14.dp),
                modifier = Modifier.padding(16.dp)
            ) {
                SettingToggleRow(
                    title = "移动端工作台紧凑自适应缩放",
                    subtitle = "解决 ComfyUI 桌面工具栏在手机屏幕溢出与错位问题（推荐开启）",
                    checked = settings.workspaceCompactScale,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(workspaceCompactScale = checked) } }
                )

                HorizontalDivider(color = colors.borderSubtle)

                SettingToggleRow(
                    title = "移动端滚动与触控微调",
                    subtitle = "优化内置页面滚动条与防下拉回弹冲突",
                    checked = settings.mobileUiPolish,
                    onCheckedChange = { checked -> onUpdateSettings { it.copy(mobileUiPolish = checked) } }
                )
            }
        }
    }
}

@Composable
private fun SettingToggleRow(
    title: String,
    subtitle: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit
) {
    val colors = LocalComfyColors.current
    Row(
        verticalAlignment = Alignment.CenterVertically,
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.weight(1f)) {
            Text(title, style = MaterialTheme.typography.bodyMedium, color = colors.textPrimary, fontWeight = FontWeight.Medium)
            Text(subtitle, style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
        }
        Spacer(Modifier.width(10.dp))
        Switch(checked = checked, onCheckedChange = onCheckedChange)
    }
}
