package com.comfyflow.app.ui.components

import android.graphics.BitmapFactory
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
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
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Apps
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.CheckCircle
import androidx.compose.material.icons.rounded.ChevronRight
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.ErrorOutline
import androidx.compose.material.icons.rounded.ExpandLess
import androidx.compose.material.icons.rounded.ExpandMore
import androidx.compose.material.icons.rounded.Hub
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Lan
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Security
import androidx.compose.material.icons.rounded.Stop
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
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
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlin.math.roundToInt
import com.comfyflow.app.data.AuthType
import com.comfyflow.app.data.ConnectionTestResult
import com.comfyflow.app.data.GenerationState
import com.comfyflow.app.data.HeaderPair
import com.comfyflow.app.data.LoraBridgeEvent
import com.comfyflow.app.data.ProfileStore
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.WorkflowEntry
import com.comfyflow.app.ui.theme.LocalComfyColors
import kotlinx.coroutines.launch

@Composable
fun FloatingGenerationOrb(
    state: GenerationState,
    onInterrupt: () -> Unit,
    onClearQueue: () -> Unit,
    modifier: Modifier = Modifier
) {
    val colors = LocalComfyColors.current
    val visible = state.isGenerating || state.queueRemaining > 0
    var offsetX by remember { mutableFloatStateOf(0f) }
    var offsetY by remember { mutableFloatStateOf(0f) }
    var showCancelDialog by remember { mutableStateOf(false) }

    val animatedProgress by animateFloatAsState(
        targetValue = state.progressFraction,
        animationSpec = tween(durationMillis = 220),
        label = "orbProgress"
    )

    val infiniteTransition = rememberInfiniteTransition(label = "orbSpin")
    val spinAngle by infiniteTransition.animateFloat(
        initialValue = 0f,
        targetValue = 360f,
        animationSpec = infiniteRepeatable(
            animation = tween(durationMillis = 1200, easing = LinearEasing),
            repeatMode = RepeatMode.Restart
        ),
        label = "orbSpinAngle"
    )

    AnimatedVisibility(
        visible = visible,
        enter = scaleIn() + fadeIn(),
        exit = scaleOut() + fadeOut(),
        modifier = modifier
            .offset { IntOffset(offsetX.roundToInt(), offsetY.roundToInt()) }
            .pointerInput(Unit) {
                detectDragGestures { change, dragAmount ->
                    change.consume()
                    offsetX = (offsetX + dragAmount.x).coerceIn(-680f, 40f)
                    offsetY = (offsetY + dragAmount.y).coerceIn(-900f, 500f)
                }
            }
    ) {
        Box(
            contentAlignment = Alignment.Center,
            modifier = Modifier
                .padding(end = 12.dp)
                .size(62.dp)
        ) {
            Surface(
                color = Color(0xE6131722),
                shape = CircleShape,
                shadowElevation = 10.dp,
                modifier = Modifier
                    .size(56.dp)
                    .clickable { showCancelDialog = true }
            ) {
                Box(contentAlignment = Alignment.Center, modifier = Modifier.fillMaxSize()) {
                    // Optional live latent preview thumbnail inside orb
                    val previewBitmap = remember(state.previewImageBytes) {
                        state.previewImageBytes?.let { bytes ->
                            runCatching { BitmapFactory.decodeByteArray(bytes, 0, bytes.size)?.asImageBitmap() }.getOrNull()
                        }
                    }
                    if (previewBitmap != null) {
                        Image(
                            bitmap = previewBitmap,
                            contentDescription = null,
                            contentScale = ContentScale.Crop,
                            alpha = 0.42f,
                            modifier = Modifier
                                .fillMaxSize()
                                .padding(4.dp)
                                .clip(CircleShape)
                        )
                    }

                    // Outer circular progress ring
                    val accentPrimary = colors.accentPrimary
                    val accentCyan = colors.accentCyan
                    Canvas(modifier = Modifier.fillMaxSize().padding(3.dp)) {
                        val strokePx = 4.dp.toPx()
                        drawArc(
                            color = Color.White.copy(alpha = 0.14f),
                            startAngle = 0f,
                            sweepAngle = 360f,
                            useCenter = false,
                            style = Stroke(width = strokePx, cap = StrokeCap.Round)
                        )
                        if (state.totalSteps > 0) {
                            drawArc(
                                brush = Brush.sweepGradient(listOf(accentPrimary, accentCyan, accentPrimary)),
                                startAngle = -90f,
                                sweepAngle = (animatedProgress * 360f).coerceAtLeast(8f),
                                useCenter = false,
                                style = Stroke(width = strokePx, cap = StrokeCap.Round)
                            )
                        } else {
                            drawArc(
                                brush = Brush.sweepGradient(listOf(accentPrimary, accentCyan, accentPrimary)),
                                startAngle = spinAngle,
                                sweepAngle = 110f,
                                useCenter = false,
                                style = Stroke(width = strokePx, cap = StrokeCap.Round)
                            )
                        }
                    }

                    // Center percentage / stop hint
                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                        if (state.totalSteps > 0) {
                            Text(
                                text = "${(animatedProgress * 100).roundToInt()}%",
                                fontSize = 12.sp,
                                fontWeight = FontWeight.Bold,
                                color = Color.White,
                                lineHeight = 13.sp
                            )
                            Text(
                                text = "${state.currentStep}/${state.totalSteps}",
                                fontSize = 8.sp,
                                color = Color(0xFFCBD5E1),
                                lineHeight = 9.sp
                            )
                        } else {
                            Icon(
                                imageVector = Icons.Rounded.Stop,
                                contentDescription = "取消任务",
                                tint = colors.statusRed,
                                modifier = Modifier.size(18.dp)
                            )
                            Text(
                                text = "运行中",
                                fontSize = 8.sp,
                                color = Color(0xFFCBD5E1),
                                lineHeight = 9.sp
                            )
                        }
                    }
                }
            }

            // Queue badge pill on top-right of orb when queue > 1
            if (state.queueRemaining > 1) {
                Surface(
                    color = colors.accentPrimary,
                    shape = CircleShape,
                    modifier = Modifier
                        .align(Alignment.TopEnd)
                        .size(20.dp)
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Text(
                            text = "${state.queueRemaining}",
                            fontSize = 10.sp,
                            fontWeight = FontWeight.Bold,
                            color = Color.White
                        )
                    }
                }
            }
        }
    }

    if (showCancelDialog && visible) {
        val progressDesc = if (state.totalSteps > 0) {
            "当前进度：${state.currentStep}/${state.totalSteps} (${(state.progressFraction * 100).toInt()}%)"
        } else {
            "任务正在排队或执行中"
        }
        AlertDialog(
            onDismissRequest = { showCancelDialog = false },
            containerColor = colors.surfaceCard,
            title = { Text("取消当前生图任务？", color = colors.textPrimary) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    Text(progressDesc, style = MaterialTheme.typography.bodyMedium, color = colors.textSecondary)
                    if (state.queueRemaining > 1) {
                        Text("队列中共有 ${state.queueRemaining} 个任务", style = MaterialTheme.typography.labelMedium, color = colors.accentCyan)
                    }
                }
            },
            confirmButton = {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (state.queueRemaining > 1) {
                        OutlinedButton(
                            onClick = {
                                showCancelDialog = false
                                onClearQueue()
                                onInterrupt()
                            },
                            shape = RoundedCornerShape(10.dp)
                        ) {
                            Text("清空全部")
                        }
                    }
                    Button(
                        onClick = {
                            showCancelDialog = false
                            onInterrupt()
                        },
                        shape = RoundedCornerShape(10.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = colors.statusRed)
                    ) {
                        Text("取消任务", color = Color.White)
                    }
                }
            },
            dismissButton = {
                TextButton(onClick = { showCancelDialog = false }) {
                    Text("继续生成")
                }
            }
        )
    }
}

@Composable
fun LoraBridgeChatBubble(
    event: LoraBridgeEvent?,
    showJumpAction: Boolean,
    onJumpToWorkspace: () -> Unit,
    onDismiss: () -> Unit,
    modifier: Modifier = Modifier
) {
    val colors = LocalComfyColors.current
    AnimatedVisibility(
        visible = event != null,
        enter = slideInHorizontally { it } + fadeIn(),
        exit = slideOutHorizontally { it } + fadeOut(),
        modifier = modifier
    ) {
        if (event != null) {
            // Compact right-edge chat bubble that never blocks bottom navigation or LoRA send buttons
            Surface(
                shape = RoundedCornerShape(topStart = 18.dp, bottomStart = 18.dp, topEnd = 4.dp, bottomEnd = 18.dp),
                color = colors.surfaceCard.copy(alpha = 0.96f),
                border = BorderStroke(
                    1.dp,
                    Brush.horizontalGradient(listOf(colors.accentPrimary, colors.accentCyan))
                ),
                shadowElevation = 8.dp,
                modifier = Modifier
                    .padding(end = 10.dp)
                    .widthIn(max = 220.dp)
                    .clickable {
                        onDismiss()
                        if (showJumpAction) onJumpToWorkspace()
                    }
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 11.dp, vertical = 8.dp)
                ) {
                    Box(
                        contentAlignment = Alignment.Center,
                        modifier = Modifier
                            .size(22.dp)
                            .clip(CircleShape)
                            .background(colors.statusGreen.copy(alpha = 0.18f))
                    ) {
                        Icon(
                            imageVector = Icons.Rounded.AutoAwesome,
                            contentDescription = null,
                            tint = colors.statusGreen,
                            modifier = Modifier.size(13.dp)
                        )
                    }
                    Spacer(Modifier.width(7.dp))
                    Text(
                        text = event.summary,
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.textPrimary,
                        fontWeight = FontWeight.Medium,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false)
                    )
                    if (showJumpAction) {
                        Spacer(Modifier.width(4.dp))
                        Icon(
                            imageVector = Icons.Rounded.ChevronRight,
                            contentDescription = "回工作台",
                            tint = colors.accentPrimary,
                            modifier = Modifier.size(16.dp)
                        )
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AppLibraryBottomSheet(
    workflows: List<WorkflowEntry>,
    isLoading: Boolean,
    errorMessage: String?,
    onRefresh: () -> Unit,
    onSelectWorkflow: (WorkflowEntry) -> Unit,
    onDismiss: () -> Unit
) {
    val colors = LocalComfyColors.current
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    var searchQuery by remember { mutableStateOf("") }
    var filterMode by remember { mutableStateOf(0) } // 0 = All, 1 = Native Apps, 2 = Workflows

    val filtered = remember(workflows, searchQuery, filterMode) {
        workflows.filter { entry ->
            val matchType = when (filterMode) {
                1 -> entry.isNativeApp
                2 -> !entry.isNativeApp
                else -> true
            }
            val matchQuery = searchQuery.isBlank() ||
                entry.displayName.contains(searchQuery, ignoreCase = true) ||
                entry.folder.contains(searchQuery, ignoreCase = true)
            matchType && matchQuery
        }
    }

    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = colors.surfaceCard,
        contentColor = colors.textPrimary
    ) {
        Column(
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 18.dp)
                .padding(bottom = 24.dp)
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(
                        text = "ComfyUI 应用与工作流",
                        style = MaterialTheme.typography.titleLarge,
                        color = colors.textPrimary
                    )
                    Text(
                        text = "自动同步电脑端保存的原生应用构建器应用与工作流",
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.textSecondary
                    )
                }
                IconButton(onClick = onRefresh) {
                    Icon(
                        imageVector = Icons.Rounded.Refresh,
                        contentDescription = "刷新",
                        tint = colors.accentPrimary
                    )
                }
            }

            Spacer(Modifier.height(12.dp))

            OutlinedTextField(
                value = searchQuery,
                onValueChange = { searchQuery = it },
                placeholder = { Text("搜索应用或工作流名称...", style = MaterialTheme.typography.bodyMedium) },
                leadingIcon = { Icon(Icons.Rounded.Search, contentDescription = null, modifier = Modifier.size(18.dp)) },
                singleLine = true,
                shape = RoundedCornerShape(14.dp),
                colors = OutlinedTextFieldDefaults.colors(
                    focusedBorderColor = colors.accentPrimary,
                    unfocusedBorderColor = colors.borderSubtle,
                    focusedContainerColor = colors.bgDeep,
                    unfocusedContainerColor = colors.bgDeep
                ),
                modifier = Modifier.fillMaxWidth()
            )

            Spacer(Modifier.height(10.dp))

            val nativeAppCount = workflows.count { it.isNativeApp }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(
                    selected = filterMode == 0,
                    onClick = { filterMode = 0 },
                    label = { Text("全部 (${workflows.size})") }
                )
                FilterChip(
                    selected = filterMode == 1,
                    onClick = { filterMode = 1 },
                    label = { Text("原生应用 ($nativeAppCount)") }
                )
                FilterChip(
                    selected = filterMode == 2,
                    onClick = { filterMode = 2 },
                    label = { Text("工作流 (${workflows.size - nativeAppCount})") }
                )
            }

            Spacer(Modifier.height(10.dp))

            when {
                isLoading -> {
                    Box(
                        contentAlignment = Alignment.Center,
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(220.dp)
                    ) {
                        CircularProgressIndicator(color = colors.accentPrimary)
                    }
                }
                errorMessage != null -> {
                    Surface(
                        color = colors.statusRed.copy(alpha = 0.1f),
                        shape = RoundedCornerShape(14.dp),
                        modifier = Modifier.fillMaxWidth()
                    ) {
                        Column(
                            horizontalAlignment = Alignment.CenterHorizontally,
                            modifier = Modifier.padding(20.dp)
                        ) {
                            Icon(Icons.Rounded.ErrorOutline, contentDescription = null, tint = colors.statusRed)
                            Spacer(Modifier.height(6.dp))
                            Text(errorMessage, style = MaterialTheme.typography.bodyMedium, color = colors.textPrimary)
                            Spacer(Modifier.height(8.dp))
                            TextButton(onClick = onRefresh) { Text("重试") }
                        }
                    }
                }
                filtered.isEmpty() -> {
                    Box(
                        contentAlignment = Alignment.Center,
                        modifier = Modifier
                            .fillMaxWidth()
                            .height(180.dp)
                    ) {
                        Column(horizontalAlignment = Alignment.CenterHorizontally) {
                            Icon(
                                imageVector = Icons.Rounded.Apps,
                                contentDescription = null,
                                tint = colors.textSecondary,
                                modifier = Modifier.size(34.dp)
                            )
                            Spacer(Modifier.height(8.dp))
                            Text(
                                text = "未找到匹配的应用或工作流",
                                style = MaterialTheme.typography.bodyMedium,
                                color = colors.textSecondary
                            )
                            Text(
                                text = "在电脑 ComfyUI 保存后点击右上角刷新即可同步",
                                style = MaterialTheme.typography.labelSmall,
                                color = colors.textSecondary
                            )
                        }
                    }
                }
                else -> {
                    LazyColumn(
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                        modifier = Modifier
                            .fillMaxWidth()
                            .heightIn(max = 420.dp)
                    ) {
                        items(filtered, key = { it.path }) { entry ->
                            Surface(
                                color = colors.surfaceElevated,
                                border = BorderStroke(
                                    1.dp,
                                    if (entry.isNativeApp) colors.accentPrimary.copy(alpha = 0.45f) else colors.borderSubtle
                                ),
                                shape = RoundedCornerShape(14.dp),
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .clickable {
                                        onSelectWorkflow(entry)
                                        onDismiss()
                                    }
                            ) {
                                Row(
                                    verticalAlignment = Alignment.CenterVertically,
                                    modifier = Modifier.padding(horizontal = 14.dp, vertical = 12.dp)
                                ) {
                                    Box(
                                        contentAlignment = Alignment.Center,
                                        modifier = Modifier
                                            .size(38.dp)
                                            .clip(RoundedCornerShape(11.dp))
                                            .background(
                                                if (entry.isNativeApp) colors.accentPrimary.copy(alpha = 0.18f)
                                                else colors.accentCyan.copy(alpha = 0.14f)
                                            )
                                    ) {
                                        Icon(
                                            imageVector = if (entry.isNativeApp) Icons.Rounded.Apps else Icons.Rounded.Hub,
                                            contentDescription = null,
                                            tint = if (entry.isNativeApp) colors.accentPrimary else colors.accentCyan,
                                            modifier = Modifier.size(20.dp)
                                        )
                                    }
                                    Spacer(Modifier.width(12.dp))
                                    Column(modifier = Modifier.weight(1f)) {
                                        Row(verticalAlignment = Alignment.CenterVertically) {
                                            Text(
                                                text = entry.displayName,
                                                style = MaterialTheme.typography.titleMedium,
                                                color = colors.textPrimary,
                                                maxLines = 1,
                                                overflow = TextOverflow.Ellipsis,
                                                modifier = Modifier.weight(1f, fill = false)
                                            )
                                            if (entry.isNativeApp) {
                                                Spacer(Modifier.width(8.dp))
                                                Surface(
                                                    color = colors.accentPrimary.copy(alpha = 0.2f),
                                                    shape = RoundedCornerShape(6.dp)
                                                ) {
                                                    Text(
                                                        text = "原生应用",
                                                        style = MaterialTheme.typography.labelSmall,
                                                        color = colors.accentPrimary,
                                                        modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp)
                                                    )
                                                }
                                            }
                                        }
                                        if (entry.folder.isNotBlank()) {
                                            Text(
                                                text = entry.folder,
                                                style = MaterialTheme.typography.labelSmall,
                                                color = colors.textSecondary,
                                                maxLines = 1,
                                                overflow = TextOverflow.Ellipsis
                                            )
                                        }
                                    }
                                    Icon(
                                        imageVector = Icons.Rounded.ChevronRight,
                                        contentDescription = null,
                                        tint = colors.textSecondary
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
    }
}

@Composable
fun ServerEditorForm(
    initialProfile: ServerProfile,
    submitButtonText: String,
    onTestConnection: suspend (ServerProfile) -> ConnectionTestResult,
    onSave: (ServerProfile) -> Unit
) {
    val colors = LocalComfyColors.current
    val scope = rememberCoroutineScope()

    var name by remember(initialProfile.id) { mutableStateOf(initialProfile.name) }
    var baseUrl by remember(initialProfile.id) { mutableStateOf(initialProfile.baseUrl) }
    var authType by remember(initialProfile.id) { mutableStateOf(initialProfile.authType) }
    var username by remember(initialProfile.id) { mutableStateOf(initialProfile.username) }
    var password by remember(initialProfile.id) { mutableStateOf(initialProfile.password) }
    var bearerToken by remember(initialProfile.id) { mutableStateOf(initialProfile.bearerToken) }
    var customHeaders by remember(initialProfile.id) { mutableStateOf(initialProfile.customHeaders) }
    var trustSelfSigned by remember(initialProfile.id) { mutableStateOf(initialProfile.trustSelfSignedSsl) }

    var showAdvanced by remember {
        mutableStateOf(
            initialProfile.authType != AuthType.NONE ||
                initialProfile.customHeaders.isNotEmpty() ||
                initialProfile.trustSelfSignedSsl
        )
    }
    var isTesting by remember { mutableStateOf(false) }
    var testResult by remember { mutableStateOf<ConnectionTestResult?>(null) }

    fun buildDraft(): ServerProfile = initialProfile.copy(
        name = name.trim().ifBlank { "我的电脑 ComfyUI" },
        baseUrl = ProfileStore.normalizeBaseUrl(baseUrl),
        authType = authType,
        username = username.trim(),
        password = password,
        bearerToken = bearerToken.trim(),
        customHeaders = customHeaders.filter { it.key.isNotBlank() },
        trustSelfSignedSsl = trustSelfSigned
    )

    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        OutlinedTextField(
            value = name,
            onValueChange = { name = it },
            label = { Text("服务器备注名") },
            placeholder = { Text("例如：主力台式机 RTX 4090") },
            singleLine = true,
            shape = RoundedCornerShape(14.dp),
            modifier = Modifier.fillMaxWidth()
        )

        OutlinedTextField(
            value = baseUrl,
            onValueChange = {
                baseUrl = it
                testResult = null
            },
            label = { Text("ComfyUI 地址 (URL)") },
            placeholder = { Text("http://192.168.1.100:8188 或 https://comfy.xxx.com") },
            leadingIcon = { Icon(Icons.Rounded.Lan, contentDescription = null, modifier = Modifier.size(18.dp)) },
            singleLine = true,
            shape = RoundedCornerShape(14.dp),
            modifier = Modifier.fillMaxWidth()
        )

        // Quick prefix helper chips
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            listOf("http://192.168.1.", "http://192.168.31.", "https://").forEach { prefix ->
                Surface(
                    color = colors.surfaceElevated,
                    border = BorderStroke(1.dp, colors.borderSubtle),
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.clickable {
                        if (baseUrl.isBlank() || !baseUrl.startsWith(prefix)) {
                            baseUrl = prefix
                        }
                    }
                ) {
                    Text(
                        text = prefix,
                        style = MaterialTheme.typography.labelSmall,
                        color = colors.textSecondary,
                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp)
                    )
                }
            }
        }

        // Loopback warning for mobile beginners
        if (ProfileStore.isLoopbackUrl(baseUrl)) {
            Surface(
                color = colors.statusAmber.copy(alpha = 0.13f),
                border = BorderStroke(1.dp, colors.statusAmber.copy(alpha = 0.4f)),
                shape = RoundedCornerShape(12.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Row(
                    verticalAlignment = Alignment.Top,
                    modifier = Modifier.padding(12.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.WarningAmber,
                        contentDescription = null,
                        tint = colors.statusAmber,
                        modifier = Modifier.size(18.dp)
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = "提示：手机上的 127.0.0.1 指向手机自身。请填写电脑的局域网 IP（如 http://192.168.x.x:8188），并确认电脑启动 ComfyUI 时带有 --listen 0.0.0.0 参数。",
                        style = MaterialTheme.typography.labelMedium,
                        color = colors.textPrimary
                    )
                }
            }
        }

        // Expandable Advanced Tunnel / Auth Settings
        Surface(
            color = colors.surfaceElevated.copy(alpha = 0.65f),
            border = BorderStroke(1.dp, colors.borderSubtle),
            shape = RoundedCornerShape(14.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier
                        .fillMaxWidth()
                        .clickable { showAdvanced = !showAdvanced }
                        .padding(horizontal = 14.dp, vertical = 12.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.Security,
                        contentDescription = null,
                        tint = colors.accentCyan,
                        modifier = Modifier.size(18.dp)
                    )
                    Spacer(Modifier.width(8.dp))
                    Text(
                        text = "公网穿透认证与高级请求头",
                        style = MaterialTheme.typography.titleMedium,
                        color = colors.textPrimary,
                        modifier = Modifier.weight(1f)
                    )
                    Icon(
                        imageVector = if (showAdvanced) Icons.Rounded.ExpandLess else Icons.Rounded.ExpandMore,
                        contentDescription = null,
                        tint = colors.textSecondary
                    )
                }

                AnimatedVisibility(visible = showAdvanced) {
                    Column(
                        verticalArrangement = Arrangement.spacedBy(10.dp),
                        modifier = Modifier
                            .padding(horizontal = 14.dp)
                            .padding(bottom = 14.dp)
                    ) {
                        HorizontalDivider(color = colors.borderSubtle)
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            listOf(
                                AuthType.NONE to "无认证",
                                AuthType.BASIC to "账号密码",
                                AuthType.BEARER to "Bearer Token"
                            ).forEach { (type, label) ->
                                FilterChip(
                                    selected = authType == type,
                                    onClick = { authType = type },
                                    label = { Text(label) }
                                )
                            }
                        }

                        if (authType == AuthType.BASIC) {
                            OutlinedTextField(
                                value = username,
                                onValueChange = { username = it },
                                label = { Text("用户名") },
                                singleLine = true,
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            )
                            OutlinedTextField(
                                value = password,
                                onValueChange = { password = it },
                                label = { Text("密码") },
                                singleLine = true,
                                visualTransformation = PasswordVisualTransformation(),
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            )
                        } else if (authType == AuthType.BEARER) {
                            OutlinedTextField(
                                value = bearerToken,
                                onValueChange = { bearerToken = it },
                                label = { Text("Bearer Token") },
                                singleLine = true,
                                shape = RoundedCornerShape(12.dp),
                                modifier = Modifier.fillMaxWidth()
                            )
                        }

                        // Custom Headers (e.g. CF-Access-Client-Id / CF-Access-Client-Secret)
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Text(
                                text = "自定义请求头 (如 Cloudflare Access)",
                                style = MaterialTheme.typography.labelMedium,
                                color = colors.textSecondary,
                                modifier = Modifier.weight(1f)
                            )
                            TextButton(
                                onClick = { customHeaders = customHeaders + HeaderPair("", "") },
                                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp)
                            ) {
                                Icon(Icons.Rounded.Add, contentDescription = null, modifier = Modifier.size(16.dp))
                                Spacer(Modifier.width(2.dp))
                                Text("添加")
                            }
                        }

                        customHeaders.forEachIndexed { idx, pair ->
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                                modifier = Modifier.fillMaxWidth()
                            ) {
                                OutlinedTextField(
                                    value = pair.key,
                                    onValueChange = { v ->
                                        customHeaders = customHeaders.toMutableList().also { it[idx] = pair.copy(key = v) }
                                    },
                                    placeholder = { Text("Header Key") },
                                    singleLine = true,
                                    shape = RoundedCornerShape(10.dp),
                                    modifier = Modifier.weight(1f)
                                )
                                OutlinedTextField(
                                    value = pair.value,
                                    onValueChange = { v ->
                                        customHeaders = customHeaders.toMutableList().also { it[idx] = pair.copy(value = v) }
                                    },
                                    placeholder = { Text("Value") },
                                    singleLine = true,
                                    shape = RoundedCornerShape(10.dp),
                                    modifier = Modifier.weight(1f)
                                )
                                IconButton(
                                    onClick = {
                                        customHeaders = customHeaders.toMutableList().also { it.removeAt(idx) }
                                    },
                                    modifier = Modifier.size(34.dp)
                                ) {
                                    Icon(
                                        imageVector = Icons.Rounded.DeleteOutline,
                                        contentDescription = "删除",
                                        tint = colors.statusRed,
                                        modifier = Modifier.size(18.dp)
                                    )
                                }
                            }
                        }

                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier.fillMaxWidth()
                        ) {
                            Column(modifier = Modifier.weight(1f)) {
                                Text("信任自签名 HTTPS 证书", style = MaterialTheme.typography.bodyMedium, color = colors.textPrimary)
                                Text("适用于自建本地 HTTPS 反向代理", style = MaterialTheme.typography.labelSmall, color = colors.textSecondary)
                            }
                            Switch(
                                checked = trustSelfSigned,
                                onCheckedChange = { trustSelfSigned = it }
                            )
                        }
                    }
                }
            }
        }

        // Test connection feedback banner
        testResult?.let { res ->
            Surface(
                color = if (res.success) colors.statusGreen.copy(alpha = 0.12f) else colors.statusRed.copy(alpha = 0.12f),
                border = BorderStroke(
                    1.dp,
                    if (res.success) colors.statusGreen.copy(alpha = 0.4f) else colors.statusRed.copy(alpha = 0.4f)
                ),
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Row(
                    verticalAlignment = Alignment.Top,
                    modifier = Modifier.padding(12.dp)
                ) {
                    Icon(
                        imageVector = if (res.success) Icons.Rounded.CheckCircle else Icons.Rounded.ErrorOutline,
                        contentDescription = null,
                        tint = if (res.success) colors.statusGreen else colors.statusRed,
                        modifier = Modifier.size(20.dp)
                    )
                    Spacer(Modifier.width(10.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        if (res.success) {
                            Text(
                                text = "连接成功 · 延迟 ${res.latencyMs} ms",
                                style = MaterialTheme.typography.titleMedium,
                                color = colors.statusGreen
                            )
                            val gpuLine = buildString {
                                if (!res.gpuName.isNullOrBlank()) append(res.gpuName)
                                if (res.vramTotalGb != null) append(" (${String.format("%.1f", res.vramTotalGb)} GB)")
                            }
                            if (gpuLine.isNotBlank()) {
                                Text(gpuLine, style = MaterialTheme.typography.labelMedium, color = colors.textPrimary)
                            }
                            Text(
                                text = if (res.loraManagerAvailable) "✓ 已检测到 ComfyUI-Lora-Manager (/loras)"
                                else "⚠ 未检测到 /loras（请确认已安装 ComfyUI-Lora-Manager）",
                                style = MaterialTheme.typography.labelSmall,
                                color = if (res.loraManagerAvailable) colors.accentCyan else colors.statusAmber
                            )
                        } else {
                            Text(
                                text = res.errorMessage ?: "无法连接到 ComfyUI",
                                style = MaterialTheme.typography.bodyMedium,
                                color = colors.textPrimary
                            )
                        }
                    }
                }
            }
        }

        Row(
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            modifier = Modifier.fillMaxWidth()
        ) {
            OutlinedButton(
                onClick = {
                    val draft = buildDraft()
                    scope.launch {
                        isTesting = true
                        testResult = onTestConnection(draft)
                        isTesting = false
                    }
                },
                enabled = baseUrl.isNotBlank() && !isTesting,
                shape = RoundedCornerShape(14.dp),
                modifier = Modifier
                    .weight(1f)
                    .height(48.dp)
            ) {
                if (isTesting) {
                    CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.width(6.dp))
                    Text("检测中")
                } else {
                    Icon(Icons.Rounded.Info, contentDescription = null, modifier = Modifier.size(17.dp))
                    Spacer(Modifier.width(6.dp))
                    Text("测试连接")
                }
            }

            Button(
                onClick = {
                    val draft = buildDraft()
                    if (draft.baseUrl.isNotBlank()) {
                        onSave(
                            draft.copy(
                                lastLatencyMs = testResult?.takeIf { it.success }?.latencyMs ?: draft.lastLatencyMs,
                                gpuName = testResult?.gpuName ?: draft.gpuName,
                                loraManagerDetected = testResult?.loraManagerAvailable ?: draft.loraManagerDetected
                            )
                        )
                    }
                },
                enabled = baseUrl.isNotBlank() && !isTesting,
                shape = RoundedCornerShape(14.dp),
                colors = ButtonDefaults.buttonColors(containerColor = colors.accentPrimary),
                modifier = Modifier
                    .weight(1.3f)
                    .height(48.dp)
            ) {
                Text(submitButtonText, fontWeight = FontWeight.SemiBold, color = Color.White)
            }
        }
    }
}
