package com.comfyflow.app

import android.Manifest
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color as AndroidColor
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.view.View
import android.view.ViewGroup
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.widget.FrameLayout
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.OnBackPressedCallback
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.semantics.Role
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Apps
import androidx.compose.material.icons.rounded.Bolt
import androidx.compose.material.icons.rounded.CloseFullscreen
import androidx.compose.material.icons.rounded.Dashboard
import androidx.compose.material.icons.rounded.ErrorOutline
import androidx.compose.material.icons.rounded.Fullscreen
import androidx.compose.material.icons.rounded.PhotoLibrary
import androidx.compose.material.icons.rounded.Public
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Style
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.core.view.WindowCompat
import com.comfyflow.app.data.AppTab
import com.comfyflow.app.data.ConnectionStatus
import com.comfyflow.app.data.LoraCategory
import com.comfyflow.app.data.ThemeMode
import com.comfyflow.app.network.AppUpdateInfo
import com.comfyflow.app.network.AppUpdateService
import com.comfyflow.app.ui.MainViewModel
import com.comfyflow.app.ui.components.AppLibraryBottomSheet
import com.comfyflow.app.ui.components.LoraBridgeChatBubble
import com.comfyflow.app.ui.screens.AutoBatchScreen
import com.comfyflow.app.ui.screens.GalleryScreen
import com.comfyflow.app.ui.screens.NativeLoraManagerScreen
import com.comfyflow.app.ui.screens.OnboardingScreen
import com.comfyflow.app.ui.screens.SettingsScreen
import com.comfyflow.app.ui.theme.ComfyFlowTheme
import com.comfyflow.app.ui.theme.LocalComfyColors
import com.comfyflow.app.webview.ComfyWebViewController
import com.comfyflow.app.webview.WebPageState
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

class MainActivity : ComponentActivity() {

    private val viewModel: MainViewModel by viewModels()
    private lateinit var webController: ComfyWebViewController

    private var pendingFileCallback: ValueCallback<Array<Uri>>? = null

    private val fileChooserLauncher = registerForActivityResult(
        ActivityResultContracts.StartActivityForResult()
    ) { result ->
        val callback = pendingFileCallback
        pendingFileCallback = null
        if (callback == null) return@registerForActivityResult

        val uris: Array<Uri>? = when {
            result.resultCode != RESULT_OK || result.data == null -> null
            result.data?.clipData != null -> {
                val clip = result.data!!.clipData!!
                Array(clip.itemCount) { i -> clip.getItemAt(i).uri }
            }
            result.data?.data != null -> arrayOf(result.data!!.data!!)
            else -> null
        }
        callback.onReceiveValue(uris)
    }

    private val notificationPermissionLauncher = registerForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { /* optional permission */ }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(AndroidColor.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(AndroidColor.TRANSPARENT)
        )
        requestNotificationPermissionIfNeeded()

        webController = ComfyWebViewController(
            context = this,
            apiClient = viewModel.apiClient,
            onRequestFileChooser = { callback, params ->
                pendingFileCallback?.onReceiveValue(null)
                pendingFileCallback = callback
                val intent = runCatching { params.createIntent() }.getOrElse {
                    Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
                        addCategory(Intent.CATEGORY_OPENABLE)
                        type = "*/*"
                    }
                }
                if (params.mode == WebChromeClient.FileChooserParams.MODE_OPEN_MULTIPLE) {
                    intent.putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true)
                }
                runCatching { fileChooserLauncher.launch(intent) }.onFailure {
                    pendingFileCallback?.onReceiveValue(null)
                    pendingFileCallback = null
                }
            },
            onBridgeEvent = { event ->
                viewModel.onBridgeEvent(event)
            },
            onSwitchToLoraTab = {
                viewModel.selectTab(AppTab.LORA_MANAGER)
            },
            onSwitchToWorkspaceTab = {
                viewModel.selectTab(AppTab.WORKSPACE)
            },
            onLoraSettingsClosed = {
                if (viewModel.loraState.value.isLoraSettingsOpen) {
                    viewModel.setLoraSettingsOpen(false)
                }
            },
            onWorkspaceWsEvent = { type, payload ->
                viewModel.onWorkspaceWsMessage(type, payload)
            },
            onExternalUrl = { url ->
                runCatching {
                    startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
                }
            }
        )

        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                if (viewModel.isFullscreen.value) {
                    viewModel.setFullscreen(false)
                    return
                }
                when (viewModel.activeTab.value) {
                    AppTab.WORKSPACE -> {
                        if (webController.canGoBackWorkspace()) {
                            webController.goBackWorkspace()
                        } else if (!viewModel.settings.value.fastStart || !moveTaskToBack(true)) {
                            finish()
                        }
                    }
                    AppTab.LORA_MANAGER -> {
                        if (viewModel.loraState.value.isLoraSettingsOpen) {
                            webController.closeLoraManagerSettings()
                            viewModel.setLoraSettingsOpen(false)
                        } else if (viewModel.loraState.value.useWebViewMode && webController.canGoBackLora()) {
                            webController.goBackLora()
                        } else {
                            viewModel.selectTab(AppTab.WORKSPACE)
                        }
                    }
                    else -> viewModel.selectTab(AppTab.WORKSPACE)
                }
            }
        })

        setContent {
            val settings by viewModel.settings.collectAsState()
            val profiles by viewModel.profiles.collectAsState()
            val activeProfile by viewModel.activeProfile.collectAsState()
            val activeTab by viewModel.activeTab.collectAsState()
            val isFullscreen by viewModel.isFullscreen.collectAsState()
            val generationState by viewModel.generationState.collectAsState()
            val workflows by viewModel.workflows.collectAsState()
            val workflowsLoading by viewModel.workflowsLoading.collectAsState()
            val workflowsError by viewModel.workflowsError.collectAsState()
            val galleryItems by viewModel.galleryItems.collectAsState()
            val galleryFolders by viewModel.galleryFolders.collectAsState()
            val galleryCurrentPath by viewModel.galleryCurrentPath.collectAsState()
            val galleryLoading by viewModel.galleryLoading.collectAsState()
            val galleryError by viewModel.galleryError.collectAsState()
            val loraState by viewModel.loraState.collectAsState()
            val autoBatchState by viewModel.autoBatchState.collectAsState()
            val bridgeBanner by viewModel.bridgeBanner.collectAsState()
            val imageLoader by viewModel.coilImageLoader.collectAsState()
            val workspaceWebState by webController.workspaceState.collectAsState()
            val loraWebState by webController.loraState.collectAsState()

            val haptics = LocalHapticFeedback.current
            val scope = rememberCoroutineScope()
            var showAppLibrarySheet by remember { mutableStateOf(false) }

            // OTA Auto-Update state
            val currentVersionName = remember { AppUpdateService.getCurrentVersionName(this@MainActivity) }
            var pendingOtaUpdate by remember { mutableStateOf<AppUpdateInfo?>(null) }
            var isCheckingOta by remember { mutableStateOf(false) }
            var isDownloadingOta by remember { mutableStateOf(false) }
            var otaDownloadedBytes by remember { mutableStateOf(0L) }
            var otaTotalBytes by remember { mutableStateOf(0L) }
            var otaErrorText by remember { mutableStateOf<String?>(null) }

            LaunchedEffect(Unit) {
                if (settings.autoCheckUpdates) {
                    delay(2500L)
                    val info = AppUpdateService.checkForUpdate(this@MainActivity)
                    if (info.success && info.hasUpdate &&
                        !info.latestVersion.equals(settings.skippedUpdateVersion, ignoreCase = true)
                    ) {
                        pendingOtaUpdate = info
                    }
                }
            }

            val isDark = when (settings.themeMode) {
                ThemeMode.DARK -> true
                ThemeMode.LIGHT -> false
                ThemeMode.SYSTEM -> isSystemInDarkTheme()
            }

            LaunchedEffect(isDark) {
                val barStyle = if (isDark) {
                    SystemBarStyle.dark(AndroidColor.TRANSPARENT)
                } else {
                    SystemBarStyle.light(AndroidColor.TRANSPARENT, AndroidColor.TRANSPARENT)
                }
                enableEdgeToEdge(statusBarStyle = barStyle, navigationBarStyle = barStyle)
                WindowCompat.getInsetsController(window, window.decorView).apply {
                    isAppearanceLightStatusBars = !isDark
                    isAppearanceLightNavigationBars = !isDark
                }
            }

            LaunchedEffect(settings.fastStart) {
                webController.setFastStart(settings.fastStart)
            }

            LaunchedEffect(activeProfile) {
                activeProfile?.let { webController.bindProfile(it) }
            }

            LaunchedEffect(settings.mobileUiPolish) {
                webController.setMobileUiPolish(settings.mobileUiPolish)
            }

            LaunchedEffect(settings.workspaceCompactScale) {
                webController.setWorkspaceCompactScale(settings.workspaceCompactScale)
            }

            LaunchedEffect(settings.appModeAutoSwitchOutput) {
                webController.setAppModeAutoSwitchOutput(settings.appModeAutoSwitchOutput)
            }

            LaunchedEffect(Unit) {
                viewModel.taskLifecycleEvents.collect { event ->
                    webController.notifyAppModeTaskEvent(event.name)
                }
            }

            LaunchedEffect(activeTab) {
                if (activeTab == AppTab.LORA_MANAGER) {
                    webController.triggerLoraRegistryRefresh()
                    delay(350L)
                    viewModel.refreshLoraRegistry()
                } else if (activeTab == AppTab.AUTO_BATCH) {
                    webController.triggerLoraRegistryRefresh()
                    delay(300L)
                    viewModel.refreshAutoBatchFoldersAndNodes(onlyIfEmpty = true)
                }
            }

            LaunchedEffect(bridgeBanner) {
                if (bridgeBanner != null) {
                    haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                }
            }

            LaunchedEffect(Unit) {
                viewModel.toastMessages.collect { msg ->
                    Toast.makeText(this@MainActivity, msg, Toast.LENGTH_SHORT).show()
                }
            }

            ComfyFlowTheme(themeMode = settings.themeMode) {
                if (activeProfile == null) {
                    OnboardingScreen(
                        onTestConnection = { viewModel.testServer(it) },
                        onSaveProfile = { profile -> viewModel.saveAndActivateProfile(profile) }
                    )
                } else {
                    val colors = LocalComfyColors.current
                    val showLoraWebView = activeTab == AppTab.LORA_MANAGER &&
                        (loraState.useWebViewMode || loraState.isLoraSettingsOpen)

                    Column(
                        modifier = Modifier
                            .fillMaxSize()
                            .background(colors.bgDeep)
                            .statusBarsPadding()
                            .navigationBarsPadding()
                    ) {
                        // Top bar ONLY for LoRA Manager tab!
                        // Workspace tab has ZERO top bar to maximize screen area (controls moved into Settings tab!)
                        AnimatedVisibility(visible = !isFullscreen && activeTab == AppTab.LORA_MANAGER) {
                            if (loraState.isLoraSettingsOpen) {
                                LoraSettingsTopBar(
                                    onBack = {
                                        webController.closeLoraManagerSettings()
                                        viewModel.setLoraSettingsOpen(false)
                                    },
                                    onReload = {
                                        webController.reloadLoraManager()
                                        scope.launch {
                                            delay(700L)
                                            webController.openLoraManagerSettings()
                                        }
                                    }
                                )
                            } else {
                                LoraTopBar(
                                    activeCategory = loraState.category,
                                    useWebViewMode = loraState.useWebViewMode,
                                    onSelectCategory = { cat ->
                                        viewModel.setLoraCategory(cat)
                                        if (loraState.useWebViewMode) {
                                            webController.navigateLoraSection(cat.apiPrefix)
                                        }
                                    },
                                    onToggleViewMode = {
                                        val nextWeb = !loraState.useWebViewMode
                                        viewModel.setLoraWebViewMode(nextWeb)
                                        if (nextWeb) {
                                            webController.navigateLoraSection(loraState.category.apiPrefix)
                                        }
                                    },
                                    onOpenLoraSettings = {
                                        viewModel.setLoraSettingsOpen(true)
                                        webController.openLoraManagerSettings()
                                    },
                                    onReload = {
                                        if (loraState.useWebViewMode) {
                                            webController.reloadLoraManager()
                                        } else {
                                            viewModel.reloadLoraBrowser(resetFilters = false)
                                        }
                                    },
                                    onToggleFullscreen = { viewModel.setFullscreen(true) }
                                )
                            }
                        }

                        // Main content container: keeps BOTH WebViews alive simultaneously
                        // Zero top progress banner compression — floating progress orb overlays cleanly!
                        Box(
                            modifier = Modifier
                                .weight(1f)
                                .fillMaxWidth()
                        ) {
                            DualKeepAliveWebViewHost(
                                controller = webController,
                                showWorkspace = activeTab == AppTab.WORKSPACE,
                                showLoraWeb = showLoraWebView,
                                modifier = Modifier.fillMaxSize()
                            )

                            if (activeTab == AppTab.WORKSPACE) {
                                WebViewOverlayFeedback(
                                    pageState = workspaceWebState,
                                    onRetry = { webController.reloadWorkspace() }
                                )
                            } else if (showLoraWebView) {
                                WebViewOverlayFeedback(
                                    pageState = loraWebState,
                                    onRetry = { webController.reloadLoraManager() }
                                )
                            }

                            // Native Jetpack Compose LoRA Manager (preserves exact scroll position across tab switches!)
                            if (activeTab == AppTab.LORA_MANAGER && !loraState.useWebViewMode && !loraState.isLoraSettingsOpen) {
                                NativeLoraManagerScreen(
                                    state = loraState,
                                    imageLoader = imageLoader,
                                    onSearchChange = { viewModel.updateLoraSearch(it) },
                                    onSelectFolder = { viewModel.selectLoraFolder(it) },
                                    onToggleFolderExpanded = { viewModel.toggleFolderExpanded(it) },
                                    onExpandAllFolders = { viewModel.expandAllFolders() },
                                    onCollapseAllFolders = { viewModel.collapseAllFolders() },
                                    onSaveFolderScroll = { idx, off -> viewModel.saveFolderScrollPosition(idx, off) },
                                    onSaveGridScroll = { idx, off -> viewModel.saveLoraGridScrollPosition(idx, off) },
                                    onSelectBaseModel = { viewModel.selectLoraBaseModel(it) },
                                    onToggleFavoritesOnly = { viewModel.toggleLoraFavoritesOnly() },
                                    onSelectSort = { viewModel.setLoraSort(it) },
                                    onRefreshList = { viewModel.reloadLoraBrowser(resetFilters = false) },
                                    onTriggerScan = { viewModel.triggerLoraScan() },
                                    onLoadMore = { viewModel.fetchLoraPage(reset = false) },
                                    onToggleFavorite = { viewModel.toggleFavoriteItem(it) },
                                    onRefreshRegistry = {
                                        webController.triggerLoraRegistryRefresh()
                                        scope.launch {
                                            delay(300L)
                                            viewModel.refreshLoraRegistry()
                                        }
                                    },
                                    onSendLora = { syntax, replace, nodes ->
                                        viewModel.sendLoraSyntaxToWorkflow(syntax, replace, nodes)
                                    },
                                    onSendText = { text, nodes, label ->
                                        viewModel.sendTextToWorkflowNodes(text, nodes, label)
                                    },
                                    onSendCheckpoint = { item, nodes, widgetName ->
                                        viewModel.sendCheckpointToWorkflowNodes(item, nodes, widgetName)
                                    },
                                    onSwitchToWebView = {
                                        viewModel.setLoraWebViewMode(true)
                                        webController.navigateLoraSection(loraState.category.apiPrefix)
                                    },
                                    onToast = { viewModel.emitToast(it) }
                                )
                            }

                            // Native Jetpack Compose Auto Batch Generation tab
                            if (activeTab == AppTab.AUTO_BATCH) {
                                AutoBatchScreen(
                                    state = autoBatchState,
                                    onUpdateConfig = { viewModel.updateAutoBatchConfig(it) },
                                    onRefreshFoldersAndNodes = {
                                        webController.triggerLoraRegistryRefresh()
                                        scope.launch {
                                            delay(250L)
                                            viewModel.refreshAutoBatchFoldersAndNodes(onlyIfEmpty = false)
                                        }
                                    },
                                    onToggleFolderExpanded = { viewModel.toggleAutoBatchFolderExpanded(it) },
                                    onExpandAllFolders = { viewModel.expandAllAutoBatchFolders() },
                                    onCollapseAllFolders = { viewModel.collapseAllAutoBatchFolders() },
                                    onScanQueue = { viewModel.scanAutoBatchQueue() },
                                    onStartBatch = {
                                        viewModel.startAutoBatch { activeWords, allWords, wordMeta, presets, batchCount ->
                                            webController.applyTriggersAndQueue(
                                                activeWords = activeWords,
                                                allWords = allWords,
                                                wordMeta = wordMeta,
                                                presets = presets,
                                                batchCount = batchCount
                                            )
                                        }
                                    },
                                    onTogglePause = { viewModel.togglePauseAutoBatch() },
                                    onStopBatch = { viewModel.stopAutoBatch() },
                                    onToggleTaskEnabled = { viewModel.toggleBatchTaskEnabled(it) },
                                    onSelectAllTasks = { viewModel.selectAllBatchTasks() },
                                    onInvertTasks = { viewModel.invertBatchTasks() },
                                    onResetTaskStates = { viewModel.resetBatchTaskStates() },
                                    onClearLogs = { viewModel.clearBatchLogs() },
                                    onJumpToWorkspace = { viewModel.selectTab(AppTab.WORKSPACE) }
                                )
                            }

                            // Native Remote-Only Gallery tab (ComfyUI History / SMB / FTP — Zero Phone Cache!)
                            if (activeTab == AppTab.GALLERY) {
                                GalleryScreen(
                                    items = galleryItems,
                                    folders = galleryFolders,
                                    currentPath = galleryCurrentPath,
                                    galleryConfig = settings.galleryConfig,
                                    isLoading = galleryLoading,
                                    errorMessage = galleryError,
                                    imageLoader = imageLoader,
                                    onRefresh = { viewModel.refreshGallery() },
                                    onOpenFolder = { viewModel.navigateGalleryFolder(it) },
                                    onNavigateUp = { viewModel.navigateGalleryUp() },
                                    onUpdateConfig = { viewModel.updateGalleryConfig(it) },
                                    onTestConfig = { viewModel.testGalleryConfig(it) },
                                    onCopyPrompt = { viewModel.emitToast(it) }
                                )
                            }

                            // Merged Settings & Workspace Controls & Server Profiles tab
                            if (activeTab == AppTab.SETTINGS) {
                                val status by webController.cacheStatus.collectAsState()
                                LaunchedEffect(activeProfile, settings.fastStart) {
                                    while (true) {
                                        webController.cacheCommand("status")
                                        delay(1500L)
                                    }
                                }
                                SettingsScreen(
                                    cacheStatus = status,
                                    cacheCommand = webController::cacheCommand,
                                    profiles = profiles,
                                    activeProfile = activeProfile,
                                    connectionStatus = generationState.connectionStatus,
                                    settings = settings,
                                    onSelectProfile = { id ->
                                        viewModel.activateProfile(id)
                                        viewModel.emitToast("已切换服务器")
                                    },
                                    onSaveProfile = { profile ->
                                        viewModel.saveAndActivateProfile(profile)
                                        webController.bindProfile(profile, forceReload = true)
                                    },
                                    onDeleteProfile = { viewModel.deleteProfile(it) },
                                    onTestConnection = { viewModel.testServer(it) },
                                    onUpdateSettings = { viewModel.updateSettings(it) },
                                    onOpenAppLibrary = {
                                        viewModel.refreshWorkflows()
                                        showAppLibrarySheet = true
                                    },
                                    onToggleAppMode = {
                                        viewModel.selectTab(AppTab.WORKSPACE)
                                        webController.toggleAppMode()
                                    },
                                    onReloadWorkspace = {
                                        viewModel.selectTab(AppTab.WORKSPACE)
                                        webController.reloadWorkspace()
                                    },
                                    onEnterFullscreen = {
                                        viewModel.selectTab(AppTab.WORKSPACE)
                                        viewModel.setFullscreen(true)
                                    },
                                    onClearCache = { webController.clearAllCache() },
                                    onCheckUpdateNow = {
                                        if (!isCheckingOta) {
                                            isCheckingOta = true
                                            scope.launch {
                                                try {
                                                    val info = AppUpdateService.checkForUpdate(this@MainActivity)
                                                    if (!info.success) {
                                                        viewModel.emitToast(info.errorMessage ?: "检测更新失败")
                                                    } else if (info.hasUpdate) {
                                                        otaErrorText = null
                                                        pendingOtaUpdate = info
                                                    } else {
                                                        viewModel.emitToast("当前 v${info.currentVersion} 已是最新版本")
                                                    }
                                                } finally {
                                                    isCheckingOta = false
                                                }
                                            }
                                        }
                                    },
                                    currentVersionName = currentVersionName,
                                    isCheckingUpdate = isCheckingOta,
                                    onToast = { viewModel.emitToast(it) }
                                )
                            }

                            // Right-edge compact chat bubble when LoRA is sent (never blocks bottom nav / buttons!)
                            LoraBridgeChatBubble(
                                event = bridgeBanner,
                                showJumpAction = activeTab != AppTab.WORKSPACE,
                                onJumpToWorkspace = { viewModel.selectTab(AppTab.WORKSPACE) },
                                onDismiss = { viewModel.dismissBridgeBanner() },
                                modifier = Modifier
                                    .align(Alignment.TopEnd)
                                    .padding(top = 64.dp)
                            )

                            // Fullscreen exit floating button
                            if (isFullscreen) {
                                Surface(
                                    color = Color(0xCC131722),
                                    border = BorderStroke(1.dp, Color.White.copy(alpha = 0.16f)),
                                    shape = RoundedCornerShape(14.dp),
                                    modifier = Modifier
                                        .align(Alignment.TopEnd)
                                        .padding(12.dp)
                                        .clickable { viewModel.setFullscreen(false) }
                                ) {
                                    Row(
                                        verticalAlignment = Alignment.CenterVertically,
                                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 7.dp)
                                    ) {
                                        Icon(
                                            imageVector = Icons.Rounded.CloseFullscreen,
                                            contentDescription = "退出全屏",
                                            tint = Color.White,
                                            modifier = Modifier.size(16.dp)
                                        )
                                        Spacer(Modifier.width(4.dp))
                                        Text("退出全屏", style = MaterialTheme.typography.labelSmall, color = Color.White)
                                    }
                                }
                            }
                        }

                        // Modern Bottom Navigation Bar (应用 / LoRA / 批量 / 画廊 / 设置)
                        AnimatedVisibility(visible = !isFullscreen) {
                            ModernBottomBar(
                                activeTab = activeTab,
                                isGenerating = generationState.isGenerating,
                                isBatchRunning = autoBatchState.isRunning,
                                connectionStatus = generationState.connectionStatus,
                                onSelectTab = { viewModel.selectTab(it) }
                            )
                        }
                    }

                    pendingOtaUpdate?.let { update ->
                        val colors = LocalComfyColors.current
                        val progressFraction = if (otaTotalBytes > 0L) {
                            (otaDownloadedBytes.toFloat() / otaTotalBytes.toFloat()).coerceIn(0f, 1f)
                        } else 0f
                        AlertDialog(
                            onDismissRequest = { if (!isDownloadingOta) pendingOtaUpdate = null },
                            containerColor = colors.surfaceCard,
                            title = {
                                Column {
                                    Text(
                                        text = "发现新版本 v${update.latestVersion}",
                                        style = MaterialTheme.typography.titleMedium,
                                        color = colors.textPrimary,
                                        fontWeight = FontWeight.Bold
                                    )
                                    Text(
                                        text = "当前 v${update.currentVersion} → 最新 v${update.latestVersion}" +
                                            if (update.formattedSize().isNotBlank()) " · ${update.formattedSize()}" else "",
                                        style = MaterialTheme.typography.labelSmall,
                                        color = colors.accentPrimary
                                    )
                                }
                            },
                            text = {
                                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                                    Surface(
                                        color = colors.bgDeep,
                                        border = BorderStroke(1.dp, colors.borderSubtle),
                                        shape = RoundedCornerShape(10.dp),
                                        modifier = Modifier
                                            .fillMaxWidth()
                                            .heightIn(max = 220.dp)
                                    ) {
                                        Text(
                                            text = update.releaseNotes,
                                            style = MaterialTheme.typography.bodySmall,
                                            color = colors.textSecondary,
                                            modifier = Modifier
                                                .verticalScroll(rememberScrollState())
                                                .padding(10.dp)
                                        )
                                    }
                                    if (isDownloadingOta) {
                                        val dlMb = otaDownloadedBytes / (1024.0 * 1024.0)
                                        val totMb = otaTotalBytes / (1024.0 * 1024.0)
                                        Text(
                                            text = if (otaTotalBytes > 0L) {
                                                String.format("正在下载更新：%.1f / %.1f MB (%d%%)", dlMb, totMb, (progressFraction * 100).toInt())
                                            } else {
                                                String.format("正在下载更新：%.1f MB...", dlMb)
                                            },
                                            style = MaterialTheme.typography.labelSmall,
                                            color = colors.accentPrimary
                                        )
                                        LinearProgressIndicator(
                                            progress = { progressFraction },
                                            modifier = Modifier.fillMaxWidth()
                                        )
                                    }
                                    otaErrorText?.let { err ->
                                        Text(err, style = MaterialTheme.typography.labelSmall, color = colors.statusRed)
                                    }
                                }
                            },
                            confirmButton = {
                                Button(
                                    enabled = !isDownloadingOta,
                                    onClick = {
                                        if (update.apkDownloadUrl.isBlank()) {
                                            runCatching {
                                                startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(update.releasePageUrl)))
                                            }
                                            pendingOtaUpdate = null
                                            return@Button
                                        }
                                        isDownloadingOta = true
                                        otaDownloadedBytes = 0L
                                        otaTotalBytes = update.apkSizeBytes
                                        otaErrorText = null
                                        scope.launch {
                                            try {
                                                val apk = AppUpdateService.downloadApk(
                                                    context = this@MainActivity,
                                                    info = update,
                                                    onProgress = { dl, tot ->
                                                        otaDownloadedBytes = dl
                                                        otaTotalBytes = tot
                                                    }
                                                )
                                                val launched = AppUpdateService.launchApkInstall(this@MainActivity, apk)
                                                if (!launched) {
                                                    viewModel.emitToast("请先开启「允许安装未知应用」权限后再次点击安装")
                                                } else {
                                                    pendingOtaUpdate = null
                                                }
                                            } catch (t: Throwable) {
                                                otaErrorText = t.message ?: "下载失败"
                                            } finally {
                                                isDownloadingOta = false
                                            }
                                        }
                                    }
                                ) {
                                    Text(if (isDownloadingOta) "下载中..." else "立即下载并安装")
                                }
                            },
                            dismissButton = {
                                Row {
                                    if (!isDownloadingOta) {
                                        TextButton(onClick = {
                                            viewModel.updateSettings { it.copy(skippedUpdateVersion = update.latestVersion) }
                                            viewModel.emitToast("已跳过 v${update.latestVersion}")
                                            pendingOtaUpdate = null
                                        }) {
                                            Text("跳过此版本", color = colors.textSecondary)
                                        }
                                        TextButton(onClick = { pendingOtaUpdate = null }) {
                                            Text("稍后", color = colors.textPrimary)
                                        }
                                    }
                                }
                            }
                        )
                    }

                    if (showAppLibrarySheet) {
                        AppLibraryBottomSheet(
                            workflows = workflows,
                            isLoading = workflowsLoading,
                            errorMessage = workflowsError,
                            onRefresh = { viewModel.refreshWorkflows() },
                            onSelectWorkflow = { entry ->
                                scope.launch {
                                    viewModel.loadWorkflowContent(entry)
                                        .onSuccess { jsonStr ->
                                            webController.loadWorkflowInWorkspace(
                                                workflowJson = jsonStr,
                                                workflowName = entry.displayName,
                                                preferAppMode = settings.preferAppModeOnLoad
                                            )
                                            viewModel.selectTab(AppTab.WORKSPACE)
                                            viewModel.emitToast("已加载：${entry.displayName}")
                                        }
                                        .onFailure { err ->
                                            viewModel.emitToast("加载失败：${err.message}")
                                        }
                                }
                            },
                            onDismiss = { showAppLibrarySheet = false }
                        )
                    }
                }
            }
        }
    }

    override fun onResume() {
        super.onResume()
        if (::webController.isInitialized) webController.cacheCommand("resume")
    }

    override fun onDestroy() {
        webController.destroy()
        super.onDestroy()
    }

    private fun requestNotificationPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            val granted = ContextCompat.checkSelfPermission(
                this,
                Manifest.permission.POST_NOTIFICATIONS
            ) == PackageManager.PERMISSION_GRANTED
            if (!granted) {
                notificationPermissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
            }
        }
    }
}

@Composable
private fun DualKeepAliveWebViewHost(
    controller: ComfyWebViewController,
    showWorkspace: Boolean,
    showLoraWeb: Boolean,
    modifier: Modifier = Modifier
) {
    AndroidView(
        factory = { ctx ->
            FrameLayout(ctx).apply {
                layoutParams = ViewGroup.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.MATCH_PARENT
                )
                (controller.workspaceWebView.parent as? ViewGroup)?.removeView(controller.workspaceWebView)
                (controller.loraWebView.parent as? ViewGroup)?.removeView(controller.loraWebView)
                addView(controller.workspaceWebView)
                addView(controller.loraWebView)
            }
        },
        update = {
            controller.workspaceWebView.visibility = if (showWorkspace) View.VISIBLE else View.INVISIBLE
            controller.loraWebView.visibility = if (showLoraWeb) View.VISIBLE else View.INVISIBLE
        },
        modifier = modifier
    )
}

@Composable
private fun LoraSettingsTopBar(
    onBack: () -> Unit,
    onReload: () -> Unit
) {
    val colors = LocalComfyColors.current
    Surface(
        color = colors.surfaceCard,
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 8.dp, vertical = 6.dp)
        ) {
            IconButton(onClick = onBack, modifier = Modifier.size(38.dp)) {
                Icon(
                    imageVector = Icons.AutoMirrored.Rounded.ArrowBack,
                    contentDescription = "返回",
                    tint = colors.textPrimary,
                    modifier = Modifier.size(21.dp)
                )
            }
            Spacer(Modifier.width(4.dp))
            Column(modifier = Modifier.weight(1f)) {
                Text(
                    text = "LoRA 管理器设置",
                    style = MaterialTheme.typography.titleMedium,
                    color = colors.textPrimary
                )
                Text(
                    text = "同步修改电脑端 ComfyUI-Lora-Manager 配置",
                    style = MaterialTheme.typography.labelSmall,
                    color = colors.textSecondary
                )
            }
            IconButton(onClick = onReload, modifier = Modifier.size(36.dp)) {
                Icon(Icons.Rounded.Refresh, contentDescription = "刷新", tint = colors.textSecondary, modifier = Modifier.size(19.dp))
            }
        }
    }
}

@Composable
private fun LoraTopBar(
    activeCategory: LoraCategory,
    useWebViewMode: Boolean,
    onSelectCategory: (LoraCategory) -> Unit,
    onToggleViewMode: () -> Unit,
    onOpenLoraSettings: () -> Unit,
    onReload: () -> Unit,
    onToggleFullscreen: () -> Unit
) {
    val colors = LocalComfyColors.current

    Surface(
        color = colors.surfaceCard,
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .padding(horizontal = 12.dp, vertical = 8.dp)
        ) {
            Row(
                horizontalArrangement = Arrangement.spacedBy(6.dp),
                modifier = Modifier
                    .weight(1f)
                    .horizontalScroll(rememberScrollState())
            ) {
                LoraCategory.entries.forEach { category ->
                    val selected = activeCategory == category
                    Surface(
                        color = if (selected) MaterialTheme.colorScheme.primaryContainer else colors.surfaceElevated,
                        border = BorderStroke(
                            1.dp,
                            if (selected) colors.accentPrimary else colors.borderSubtle
                        ),
                        shape = RoundedCornerShape(11.dp),
                        modifier = Modifier.clickable { onSelectCategory(category) }
                    ) {
                        Text(
                            text = category.label,
                            style = MaterialTheme.typography.labelMedium,
                            color = if (selected) colors.accentPrimary else colors.textSecondary,
                            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
                            modifier = Modifier.padding(horizontal = 11.dp, vertical = 6.dp)
                        )
                    }
                }
            }

            Spacer(Modifier.width(6.dp))

            Surface(
                color = if (useWebViewMode) colors.accentCyan.copy(alpha = 0.18f) else colors.surfaceElevated,
                border = BorderStroke(
                    1.dp,
                    if (useWebViewMode) colors.accentCyan else colors.borderSubtle
                ),
                shape = RoundedCornerShape(10.dp),
                modifier = Modifier.clickable(onClick = onToggleViewMode)
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    modifier = Modifier.padding(horizontal = 9.dp, vertical = 6.dp)
                ) {
                    Icon(
                        imageVector = if (useWebViewMode) Icons.Rounded.Dashboard else Icons.Rounded.Public,
                        contentDescription = "切换视图",
                        tint = if (useWebViewMode) colors.accentCyan else colors.textSecondary,
                        modifier = Modifier.size(14.dp)
                    )
                    Spacer(Modifier.width(4.dp))
                    Text(
                        text = if (useWebViewMode) "原生" else "网页",
                        style = MaterialTheme.typography.labelSmall,
                        color = if (useWebViewMode) colors.accentCyan else colors.textPrimary,
                        fontWeight = FontWeight.Medium
                    )
                }
            }

            IconButton(onClick = onOpenLoraSettings, modifier = Modifier.size(34.dp)) {
                Icon(
                    imageVector = Icons.Rounded.Settings,
                    contentDescription = "LoRA 管理器设置",
                    tint = colors.textPrimary,
                    modifier = Modifier.size(19.dp)
                )
            }
            IconButton(onClick = onReload, modifier = Modifier.size(34.dp)) {
                Icon(Icons.Rounded.Refresh, contentDescription = "刷新", tint = colors.textSecondary, modifier = Modifier.size(18.dp))
            }
            if (useWebViewMode) {
                IconButton(onClick = onToggleFullscreen, modifier = Modifier.size(34.dp)) {
                    Icon(Icons.Rounded.Fullscreen, contentDescription = "全屏", tint = colors.textSecondary, modifier = Modifier.size(19.dp))
                }
            }
        }
    }
}

@Composable
private fun WebViewOverlayFeedback(
    pageState: WebPageState,
    onRetry: () -> Unit
) {
    val colors = LocalComfyColors.current
    if (pageState.isLoading && pageState.progress < 100) {
        LinearProgressIndicator(
            progress = { (pageState.progress / 100f).coerceIn(0.05f, 1f) },
            color = colors.accentPrimary,
            trackColor = Color.Transparent,
            modifier = Modifier
                .fillMaxWidth()
                .height(2.5.dp)
        )
    }

    if (pageState.errorMessage != null) {
        Box(
            contentAlignment = Alignment.Center,
            modifier = Modifier
                .fillMaxSize()
                .background(colors.bgDeep.copy(alpha = 0.94f))
                .padding(28.dp)
        ) {
            Surface(
                color = colors.surfaceCard,
                border = BorderStroke(1.dp, colors.borderSubtle),
                shape = RoundedCornerShape(20.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier.padding(22.dp)
                ) {
                    Icon(
                        imageVector = Icons.Rounded.ErrorOutline,
                        contentDescription = null,
                        tint = colors.statusRed,
                        modifier = Modifier.size(36.dp)
                    )
                    Spacer(Modifier.height(10.dp))
                    Text(
                        text = "页面连接中断",
                        style = MaterialTheme.typography.titleMedium,
                        color = colors.textPrimary
                    )
                    Spacer(Modifier.height(6.dp))
                    Text(
                        text = pageState.errorMessage,
                        style = MaterialTheme.typography.bodyMedium,
                        color = colors.textSecondary
                    )
                    Spacer(Modifier.height(16.dp))
                    Button(
                        onClick = onRetry,
                        shape = RoundedCornerShape(12.dp),
                        colors = ButtonDefaults.buttonColors(containerColor = colors.actionFill, contentColor = Color.White)
                    ) {
                        Text("重新加载", color = Color.White)
                    }
                }
            }
        }
    }
}

@Composable
private fun ModernBottomBar(
    activeTab: AppTab,
    isGenerating: Boolean,
    isBatchRunning: Boolean,
    connectionStatus: ConnectionStatus,
    onSelectTab: (AppTab) -> Unit
) {
    val colors = LocalComfyColors.current
    val items: List<Pair<AppTab, ImageVector>> = listOf(
        AppTab.WORKSPACE to Icons.Rounded.Apps,
        AppTab.LORA_MANAGER to Icons.Rounded.Style,
        AppTab.AUTO_BATCH to Icons.Rounded.Bolt,
        AppTab.GALLERY to Icons.Rounded.PhotoLibrary,
        AppTab.SETTINGS to Icons.Rounded.Settings
    )
    val connDotColor = when (connectionStatus) {
        ConnectionStatus.CONNECTED -> colors.statusGreen
        ConnectionStatus.CONNECTING -> colors.statusAmber
        else -> colors.statusRed
    }

    Surface(
        color = colors.surfaceCard,
        tonalElevation = 0.dp,
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(
            horizontalArrangement = Arrangement.SpaceEvenly,
            verticalAlignment = Alignment.CenterVertically,
            modifier = Modifier
                .fillMaxWidth()
                .selectableGroup()
                .padding(horizontal = 6.dp, vertical = 4.dp)
        ) {
            items.forEach { (tab, icon) ->
                val selected = tab == activeTab
                val emphasis by animateFloatAsState(
                    targetValue = if (selected) 1f else 0f,
                    animationSpec = tween(180),
                    label = "Tab emphasis"
                )
                val ink by animateColorAsState(
                    targetValue = if (selected) colors.accentPrimary else colors.textSecondary,
                    animationSpec = tween(150),
                    label = "Tab tint"
                )
                Column(
                    horizontalAlignment = Alignment.CenterHorizontally,
                    modifier = Modifier
                        .weight(1f)
                        .clip(RoundedCornerShape(14.dp))
                        .selectable(selected = selected, role = Role.Tab) { onSelectTab(tab) }
                        .padding(vertical = 6.dp)
                ) {
                    Box(contentAlignment = Alignment.TopEnd) {
                        Box(
                            contentAlignment = Alignment.Center,
                            modifier = Modifier
                                .graphicsLayer {
                                    scaleX = 1f + 0.07f * emphasis
                                    scaleY = scaleX
                                }
                                .background(
                                    colors.accentPrimary.copy(alpha = 0.15f * emphasis),
                                    RoundedCornerShape(12.dp)
                                )
                                .padding(horizontal = 12.dp, vertical = 4.dp)
                        ) {
                            Icon(
                                imageVector = icon,
                                contentDescription = null,
                                tint = ink,
                                modifier = Modifier.size(22.dp)
                            )
                        }
                        if ((tab == AppTab.WORKSPACE && isGenerating) || (tab == AppTab.AUTO_BATCH && isBatchRunning)) {
                            Box(
                                modifier = Modifier
                                    .padding(top = 2.dp, end = 4.dp)
                                    .size(8.dp)
                                    .clip(CircleShape)
                                    .background(colors.accentCyan)
                            )
                        } else if (tab == AppTab.SETTINGS) {
                            Box(
                                modifier = Modifier
                                    .padding(top = 2.dp, end = 6.dp)
                                    .size(7.dp)
                                    .clip(CircleShape)
                                    .background(connDotColor)
                            )
                        }
                    }
                    Spacer(Modifier.height(2.dp))
                    Text(
                        text = tab.label,
                        style = MaterialTheme.typography.labelSmall,
                        color = ink,
                        fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Normal
                    )
                }
            }
        }
    }
}
