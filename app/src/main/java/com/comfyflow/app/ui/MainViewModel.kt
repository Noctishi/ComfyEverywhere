package com.comfyflow.app.ui

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import coil.ImageLoader
import com.comfyflow.app.data.AppSettings
import com.comfyflow.app.data.AppTab
import com.comfyflow.app.data.AutoBatchComboMode
import com.comfyflow.app.data.AutoBatchSortOption
import com.comfyflow.app.data.AutoBatchTaskItem
import com.comfyflow.app.data.AutoBatchTaskStatus
import com.comfyflow.app.data.AutoBatchTraversalMode
import com.comfyflow.app.data.BaseModelFilterOption
import com.comfyflow.app.data.BatchQueueResult
import com.comfyflow.app.data.BridgeActionType
import com.comfyflow.app.data.ConnectionTestResult
import com.comfyflow.app.data.FolderTreeBuilder
import com.comfyflow.app.data.FolderTreeNode
import com.comfyflow.app.data.GalleryItem
import com.comfyflow.app.data.GallerySourceConfig
import com.comfyflow.app.data.GallerySourceType
import com.comfyflow.app.data.GeneratedImageRef
import com.comfyflow.app.data.GenerationState
import com.comfyflow.app.data.LoraBridgeEvent
import com.comfyflow.app.data.LoraCategory
import com.comfyflow.app.data.LoraModelItem
import com.comfyflow.app.data.LoraSortOption
import com.comfyflow.app.data.ProfileStore
import com.comfyflow.app.data.RemoteDirectoryEntry
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.TriggerComboRuleEngine
import com.comfyflow.app.data.TriggerWordItemMeta
import com.comfyflow.app.data.TriggerWordPreset
import com.comfyflow.app.data.WorkflowEntry
import com.comfyflow.app.data.WorkflowTargetNode
import com.comfyflow.app.network.ComfyApiClient
import com.comfyflow.app.network.ComfyWebSocketMonitor
import com.comfyflow.app.network.LoraManagerApiClient
import com.comfyflow.app.network.RemoteGalleryClient
import com.comfyflow.app.network.TaskLifecycleEvent
import com.comfyflow.app.utils.MediaSaver
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale
import java.util.UUID

data class LoraBrowserState(
    val category: LoraCategory = LoraCategory.LORAS,
    val useWebViewMode: Boolean = false,
    val items: List<LoraModelItem> = emptyList(),
    val totalCount: Int = 0,
    val currentPage: Int = 1,
    val hasMore: Boolean = false,
    val isLoading: Boolean = false,
    val isLoadingMore: Boolean = false,
    val isScanning: Boolean = false,
    val errorMessage: String? = null,
    val searchQuery: String = "",
    val selectedFolder: String? = null,
    val selectedBaseModel: String? = null,
    val favoritesOnly: Boolean = false,
    val sortBy: LoraSortOption = LoraSortOption.DATE_DESC,
    val folders: List<String> = emptyList(),
    val folderTree: List<FolderTreeNode> = emptyList(),
    val expandedFolderPaths: Set<String> = emptySet(),
    val folderTreeInitialized: Boolean = false,
    val folderScrollIndex: Int = 0,
    val folderScrollOffset: Int = 0,
    val gridScrollIndex: Int = 0,
    val gridScrollOffset: Int = 0,
    val gridScrollResetNonce: Int = 0,
    val isLoraSettingsOpen: Boolean = false,
    val baseModels: List<BaseModelFilterOption> = emptyList(),
    val registryNodes: List<WorkflowTargetNode> = emptyList(),
    val registryError: String? = null
)

data class AutoBatchState(
    val folderTree: List<FolderTreeNode> = emptyList(),
    val expandedFolderPaths: Set<String> = emptySet(),
    val selectedFolder: String? = null,
    val traversalMode: AutoBatchTraversalMode = AutoBatchTraversalMode.HIERARCHICAL_BY_FOLDER,
    val sortBy: AutoBatchSortOption = AutoBatchSortOption.NAME_ASC,
    val comboMode: AutoBatchComboMode = AutoBatchComboMode.PRESETS_THEN_RULES,
    val includeAccessories: Boolean = true,
    val includeUnclassified: Boolean = true,
    val autoRenameAndPreview: Boolean = false,
    val presetNamePrefix: String = "套装",
    val batchCountText: String = "1",
    val overrideStrengthText: String = "",
    val cooldownSecText: String = "1.0",
    val targetNodes: List<WorkflowTargetNode> = emptyList(),
    val selectedNodeRegistryKey: String = "__AUTO__",
    val tasks: List<AutoBatchTaskItem> = emptyList(),
    val isScanning: Boolean = false,
    val isRunning: Boolean = false,
    val isPaused: Boolean = false,
    val progressDone: Int = 0,
    val progressTotal: Int = 0,
    val progressSummary: String = "尚未扫描队列",
    val queueStatsSummary: String = "0 个任务",
    val logs: List<String> = emptyList()
)

class MainViewModel(application: Application) : AndroidViewModel(application) {

    val profileStore = ProfileStore(application)
    val apiClient = ComfyApiClient()
    val loraApiClient = LoraManagerApiClient(apiClient)
    val remoteGalleryClient = RemoteGalleryClient()
    private val wsMonitor = ComfyWebSocketMonitor(apiClient, viewModelScope)

    val profiles: StateFlow<List<ServerProfile>> = profileStore.profiles
    val settings: StateFlow<AppSettings> = profileStore.settings
    val taskLifecycleEvents: SharedFlow<TaskLifecycleEvent> = wsMonitor.taskLifecycleEvents

    private val wsJson = Json { ignoreUnknownKeys = true; isLenient = true }
    private val _webViewLiveProgress = MutableStateFlow(GenerationState())

    // Combine server WS status with live events straight from ComfyUI WebView's own client_id WS
    // so FloatingGenerationOrb ALWAYS shows exact step-by-step progress!
    val generationState: StateFlow<GenerationState> = combine(
        wsMonitor.state,
        _webViewLiveProgress
    ) { mon, web ->
        val generating = mon.isGenerating || web.isGenerating
        val total = if (web.totalSteps > 0) web.totalSteps else mon.totalSteps
        val step = if (web.totalSteps > 0) web.currentStep else mon.currentStep
        val queue = maxOf(mon.queueRemaining, web.queueRemaining)
        mon.copy(
            isGenerating = generating,
            currentStep = if (generating) step else 0,
            totalSteps = if (generating) total else 0,
            queueRemaining = queue,
            currentNodeTitle = web.currentNodeTitle ?: mon.currentNodeTitle
        )
    }.stateIn(viewModelScope, SharingStarted.Eagerly, GenerationState())

    val activeProfile: StateFlow<ServerProfile?> = combine(
        profileStore.profiles,
        profileStore.activeProfileId
    ) { list, activeId ->
        list.firstOrNull { it.id == activeId } ?: list.firstOrNull()
    }.stateIn(viewModelScope, SharingStarted.Eagerly, profileStore.activeProfile)

    private val _activeTab = MutableStateFlow(AppTab.WORKSPACE)
    val activeTab: StateFlow<AppTab> = _activeTab.asStateFlow()

    private val _isFullscreen = MutableStateFlow(false)
    val isFullscreen: StateFlow<Boolean> = _isFullscreen.asStateFlow()

    private val _workflows = MutableStateFlow<List<WorkflowEntry>>(emptyList())
    val workflows: StateFlow<List<WorkflowEntry>> = _workflows.asStateFlow()

    private val _workflowsLoading = MutableStateFlow(false)
    val workflowsLoading: StateFlow<Boolean> = _workflowsLoading.asStateFlow()

    private val _workflowsError = MutableStateFlow<String?>(null)
    val workflowsError: StateFlow<String?> = _workflowsError.asStateFlow()

    private val _galleryItems = MutableStateFlow<List<GalleryItem>>(emptyList())
    val galleryItems: StateFlow<List<GalleryItem>> = _galleryItems.asStateFlow()

    private val _galleryFolders = MutableStateFlow<List<RemoteDirectoryEntry>>(emptyList())
    val galleryFolders: StateFlow<List<RemoteDirectoryEntry>> = _galleryFolders.asStateFlow()

    private val _galleryCurrentPath = MutableStateFlow("")
    val galleryCurrentPath: StateFlow<String> = _galleryCurrentPath.asStateFlow()

    private val _galleryLoading = MutableStateFlow(false)
    val galleryLoading: StateFlow<Boolean> = _galleryLoading.asStateFlow()

    private val _galleryError = MutableStateFlow<String?>(null)
    val galleryError: StateFlow<String?> = _galleryError.asStateFlow()

    // Initialize sortBy from persistent AppSettings so user choice survives app restarts
    private val _loraState = MutableStateFlow(
        LoraBrowserState(sortBy = profileStore.settings.value.loraSortBy)
    )
    val loraState: StateFlow<LoraBrowserState> = _loraState.asStateFlow()

    private val _autoBatchState = MutableStateFlow(AutoBatchState())
    val autoBatchState: StateFlow<AutoBatchState> = _autoBatchState.asStateFlow()

    private var batchRunJob: Job? = null
    @Volatile private var currentBatchWaiter: CompletableDeferred<String>? = null
    @Volatile private var batchExpectedCompletions: Int = 1
    @Volatile private var batchObservedCompletions: Int = 0
    @Volatile private var batchObservedStart: Boolean = false
    private val batchCaptureLock = Any()
    private var batchCapturedPromptId: String = ""
    private val batchCapturedImages = mutableListOf<GeneratedImageRef>()

    private val _bridgeBanner = MutableStateFlow<LoraBridgeEvent?>(null)
    val bridgeBanner: StateFlow<LoraBridgeEvent?> = _bridgeBanner.asStateFlow()

    private val _toastMessages = MutableSharedFlow<String>(extraBufferCapacity = 16)
    val toastMessages: SharedFlow<String> = _toastMessages.asSharedFlow()

    private val _coilImageLoader = MutableStateFlow(
        apiClient.buildCoilImageLoader(
            context = application,
            profile = profileStore.activeProfile,
            remoteGalleryClient = remoteGalleryClient,
            galleryConfigProvider = { profileStore.settings.value.galleryConfig }
        )
    )
    val coilImageLoader: StateFlow<ImageLoader> = _coilImageLoader.asStateFlow()

    private var lastConnectedProfileKey: String? = null
    private var bannerDismissJob: Job? = null
    private var loraSearchJob: Job? = null

    init {
        viewModelScope.launch {
            activeProfile.collect { profile ->
                if (profile == null) {
                    wsMonitor.disconnect()
                    lastConnectedProfileKey = null
                    return@collect
                }
                val key = "${profile.id}|${profile.baseUrl}|${profile.authType}|${profile.username}|${profile.bearerToken}|${profile.trustSelfSignedSsl}|${profile.customHeaders.hashCode()}"
                if (key != lastConnectedProfileKey) {
                    lastConnectedProfileKey = key
                    _coilImageLoader.value = apiClient.buildCoilImageLoader(
                        context = getApplication(),
                        profile = profile,
                        remoteGalleryClient = remoteGalleryClient,
                        galleryConfigProvider = { profileStore.settings.value.galleryConfig }
                    )
                    wsMonitor.connect(profile)
                    _galleryItems.value = emptyList()
                    _galleryFolders.value = emptyList()
                    _galleryCurrentPath.value = ""
                    _loraState.update {
                        it.copy(
                            items = emptyList(),
                            folders = emptyList(),
                            folderTree = emptyList(),
                            folderTreeInitialized = false,
                            gridScrollIndex = 0,
                            gridScrollOffset = 0
                        )
                    }
                    launch {
                        delay(2500L)
                        probeActiveProfileSilently(profile)
                    }
                }
            }
        }

        viewModelScope.launch {
            wsMonitor.onGenerationFinished.collect {
                if (_activeTab.value == AppTab.GALLERY) {
                    refreshGallery()
                }
                if (settings.value.enableNotifications) {
                    MediaSaver.showGenerationCompleteNotification(
                        getApplication(),
                        activeProfile.value?.name ?: "ComfyUI"
                    )
                }
            }
        }
    }

    fun selectTab(tab: AppTab) {
        _activeTab.value = tab
        if (tab == AppTab.GALLERY && _galleryItems.value.isEmpty() && !_galleryLoading.value) {
            refreshGallery()
        } else if (tab == AppTab.LORA_MANAGER) {
            refreshLoraRegistry()
            if (_loraState.value.items.isEmpty() && !_loraState.value.isLoading && !_loraState.value.useWebViewMode) {
                reloadLoraBrowser(resetFilters = false)
            }
        } else if (tab == AppTab.AUTO_BATCH) {
            refreshAutoBatchFoldersAndNodes(onlyIfEmpty = true)
        }
    }

    fun setFullscreen(fullscreen: Boolean) {
        _isFullscreen.value = fullscreen
    }

    // ---- Native LoRA Manager Actions ----

    fun setLoraCategory(category: LoraCategory) {
        val forceWeb = category == LoraCategory.RECIPES
        _loraState.update {
            it.copy(
                category = category,
                useWebViewMode = if (forceWeb) true else it.useWebViewMode,
                isLoraSettingsOpen = false,
                selectedFolder = null,
                selectedBaseModel = null,
                searchQuery = "",
                items = emptyList(),
                folders = emptyList(),
                folderTree = emptyList(),
                expandedFolderPaths = emptySet(),
                folderTreeInitialized = false,
                folderScrollIndex = 0,
                folderScrollOffset = 0,
                gridScrollIndex = 0,
                gridScrollOffset = 0,
                gridScrollResetNonce = it.gridScrollResetNonce + 1,
                errorMessage = null
            )
        }
        if (!forceWeb) {
            reloadLoraBrowser(resetFilters = false)
        }
    }

    fun setLoraWebViewMode(useWeb: Boolean) {
        val targetCategory = if (!useWeb && _loraState.value.category == LoraCategory.RECIPES) {
            LoraCategory.LORAS
        } else {
            _loraState.value.category
        }
        _loraState.update {
            it.copy(
                useWebViewMode = useWeb,
                isLoraSettingsOpen = false,
                category = targetCategory
            )
        }
        if (!useWeb && _loraState.value.items.isEmpty()) {
            reloadLoraBrowser(resetFilters = false)
        }
    }

    fun setLoraSettingsOpen(open: Boolean) {
        _loraState.update { it.copy(isLoraSettingsOpen = open) }
    }

    fun toggleFolderExpanded(fullPath: String) {
        _loraState.update { state ->
            val next = state.expandedFolderPaths.toMutableSet()
            if (!next.add(fullPath)) {
                next.remove(fullPath)
            }
            state.copy(expandedFolderPaths = next)
        }
    }

    fun expandAllFolders() {
        _loraState.update { state ->
            state.copy(expandedFolderPaths = FolderTreeBuilder.collectAllParentPaths(state.folderTree))
        }
    }

    fun collapseAllFolders() {
        _loraState.update { state ->
            state.copy(expandedFolderPaths = emptySet())
        }
    }

    fun saveFolderScrollPosition(index: Int, offset: Int) {
        _loraState.update { state ->
            if (state.folderScrollIndex == index && state.folderScrollOffset == offset) state
            else state.copy(folderScrollIndex = index, folderScrollOffset = offset)
        }
    }

    fun saveLoraGridScrollPosition(index: Int, offset: Int) {
        _loraState.update { state ->
            if (state.gridScrollIndex == index && state.gridScrollOffset == offset) state
            else state.copy(gridScrollIndex = index, gridScrollOffset = offset)
        }
    }

    fun updateLoraSearch(query: String) {
        _loraState.update {
            it.copy(
                searchQuery = query,
                gridScrollIndex = 0,
                gridScrollOffset = 0,
                gridScrollResetNonce = it.gridScrollResetNonce + 1
            )
        }
        loraSearchJob?.cancel()
        loraSearchJob = viewModelScope.launch {
            delay(320L)
            fetchLoraPage(reset = true)
        }
    }

    fun selectLoraFolder(folder: String?) {
        _loraState.update {
            it.copy(
                selectedFolder = folder,
                gridScrollIndex = 0,
                gridScrollOffset = 0,
                gridScrollResetNonce = it.gridScrollResetNonce + 1
            )
        }
        fetchLoraPage(reset = true)
    }

    fun selectLoraBaseModel(baseModel: String?) {
        _loraState.update {
            it.copy(
                selectedBaseModel = if (it.selectedBaseModel == baseModel) null else baseModel,
                gridScrollIndex = 0,
                gridScrollOffset = 0,
                gridScrollResetNonce = it.gridScrollResetNonce + 1
            )
        }
        fetchLoraPage(reset = true)
    }

    fun toggleLoraFavoritesOnly() {
        _loraState.update {
            it.copy(
                favoritesOnly = !it.favoritesOnly,
                gridScrollIndex = 0,
                gridScrollOffset = 0,
                gridScrollResetNonce = it.gridScrollResetNonce + 1
            )
        }
        fetchLoraPage(reset = true)
    }

    fun setLoraSort(sortOption: LoraSortOption) {
        profileStore.updateSettings { it.copy(loraSortBy = sortOption) }
        _loraState.update {
            it.copy(
                sortBy = sortOption,
                gridScrollIndex = 0,
                gridScrollOffset = 0,
                gridScrollResetNonce = it.gridScrollResetNonce + 1
            )
        }
        fetchLoraPage(reset = true)
    }

    fun reloadLoraBrowser(resetFilters: Boolean = false) {
        val profile = activeProfile.value ?: return
        if (resetFilters) {
            _loraState.update {
                it.copy(
                    selectedFolder = null,
                    selectedBaseModel = null,
                    favoritesOnly = false,
                    searchQuery = "",
                    gridScrollIndex = 0,
                    gridScrollOffset = 0,
                    gridScrollResetNonce = it.gridScrollResetNonce + 1
                )
            }
        }
        val category = _loraState.value.category
        if (category == LoraCategory.RECIPES) return

        fetchLoraPage(reset = true)
        viewModelScope.launch {
            loraApiClient.fetchFolders(profile, category).onSuccess { folders ->
                val tree = FolderTreeBuilder.buildTree(folders)
                _loraState.update { current ->
                    val expanded = if (!current.folderTreeInitialized) {
                        tree.filter { it.hasChildren }.map { it.fullPath }.toSet()
                    } else {
                        current.expandedFolderPaths
                    }
                    current.copy(
                        folders = folders,
                        folderTree = tree,
                        expandedFolderPaths = expanded,
                        folderTreeInitialized = true
                    )
                }
            }
        }
        viewModelScope.launch {
            loraApiClient.fetchBaseModels(profile, category).onSuccess { models ->
                _loraState.update { it.copy(baseModels = models) }
            }
        }
        refreshLoraRegistry()
    }

    fun fetchLoraPage(reset: Boolean) {
        val profile = activeProfile.value ?: return
        val current = _loraState.value
        if (current.category == LoraCategory.RECIPES) return
        if (!reset && (current.isLoading || current.isLoadingMore || !current.hasMore)) return

        val nextPage = if (reset) 1 else current.currentPage + 1
        viewModelScope.launch {
            _loraState.update {
                it.copy(
                    isLoading = reset,
                    isLoadingMore = !reset,
                    errorMessage = if (reset) null else it.errorMessage
                )
            }
            val latest = _loraState.value
            loraApiClient.fetchModelsPage(
                profile = profile,
                category = latest.category,
                page = nextPage,
                pageSize = 36,
                sortBy = latest.sortBy,
                folder = latest.selectedFolder,
                search = latest.searchQuery,
                baseModel = latest.selectedBaseModel,
                favoritesOnly = latest.favoritesOnly
            ).onSuccess { res ->
                _loraState.update { state ->
                    val merged = if (reset) res.items else (state.items + res.items).distinctBy { it.id }
                    state.copy(
                        items = merged,
                        totalCount = res.total,
                        currentPage = res.page,
                        hasMore = res.hasMore,
                        isLoading = false,
                        isLoadingMore = false,
                        errorMessage = null
                    )
                }
            }.onFailure { err ->
                _loraState.update {
                    it.copy(
                        isLoading = false,
                        isLoadingMore = false,
                        errorMessage = err.message ?: "无法加载 LoRA 列表"
                    )
                }
            }
        }
    }

    fun triggerLoraScan() {
        val profile = activeProfile.value ?: return
        val category = _loraState.value.category
        if (category == LoraCategory.RECIPES) return
        viewModelScope.launch {
            _loraState.update { it.copy(isScanning = true) }
            loraApiClient.triggerScan(profile, category)
                .onSuccess {
                    emitToast("扫描完成，正在刷新列表")
                    reloadLoraBrowser(resetFilters = false)
                }
                .onFailure { err ->
                    emitToast(err.message ?: "扫描失败")
                }
            _loraState.update { it.copy(isScanning = false) }
        }
    }

    fun toggleFavoriteItem(item: LoraModelItem) {
        val profile = activeProfile.value ?: return
        val newFav = !item.favorite
        _loraState.update { state ->
            state.copy(
                items = state.items.map { if (it.id == item.id) it.copy(favorite = newFav) else it }
            )
        }
        viewModelScope.launch {
            loraApiClient.toggleFavorite(profile, item, newFav)
                .onSuccess {
                    emitToast(if (newFav) "已加入收藏" else "已取消收藏")
                }
                .onFailure { err ->
                    _loraState.update { state ->
                        state.copy(
                            items = state.items.map { if (it.id == item.id) it.copy(favorite = item.favorite) else it }
                        )
                    }
                    emitToast(err.message ?: "收藏操作失败")
                }
        }
    }

    fun refreshLoraRegistry(onComplete: ((List<WorkflowTargetNode>) -> Unit)? = null) {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            loraApiClient.fetchWorkflowRegistry(profile)
                .onSuccess { nodes ->
                    _loraState.update { it.copy(registryNodes = nodes, registryError = null) }
                    onComplete?.invoke(nodes)
                }
                .onFailure { err ->
                    _loraState.update { it.copy(registryNodes = emptyList(), registryError = err.message) }
                    onComplete?.invoke(emptyList())
                }
        }
    }

    fun sendLoraSyntaxToWorkflow(
        loraSyntax: String,
        replaceMode: Boolean,
        targetNodes: List<WorkflowTargetNode>
    ) {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            loraApiClient.sendLoraToWorkflow(profile, loraSyntax, replaceMode, targetNodes)
                .onSuccess {
                    val modeText = if (replaceMode) "替换模式" else "追加模式"
                    onBridgeEvent(
                        LoraBridgeEvent(
                            actionType = BridgeActionType.LORA,
                            summary = "已发送 LoRA 至工作流（$modeText）"
                        )
                    )
                }
                .onFailure { err ->
                    emitToast(err.message ?: "发送 LoRA 失败")
                }
        }
    }

    fun sendTextToWorkflowNodes(
        text: String,
        targetNodes: List<WorkflowTargetNode>,
        successLabel: String = "已发送至工作流提示词节点"
    ) {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            loraApiClient.sendTextToWorkflow(profile, text, targetNodes, replaceMode = false)
                .onSuccess {
                    onBridgeEvent(
                        LoraBridgeEvent(
                            actionType = BridgeActionType.WIDGET,
                            summary = successLabel
                        )
                    )
                }
                .onFailure { err ->
                    emitToast(err.message ?: "发送失败")
                }
        }
    }

    fun sendCheckpointToWorkflowNodes(
        item: LoraModelItem,
        targetNodes: List<WorkflowTargetNode>,
        widgetName: String
    ) {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            loraApiClient.sendCheckpointToWorkflow(profile, item, targetNodes, widgetName)
                .onSuccess {
                    onBridgeEvent(
                        LoraBridgeEvent(
                            actionType = BridgeActionType.WIDGET,
                            summary = "已切换模型：${item.modelName}"
                        )
                    )
                }
                .onFailure { err ->
                    emitToast(err.message ?: "切换模型失败")
                }
        }
    }

    // ---- Remote Gallery Actions (ComfyUI History / SMB / FTP / WebDAV — Zero Phone Disk Cache) ----

    fun updateGalleryConfig(config: GallerySourceConfig) {
        val resolved = config.resolvedActiveSource()
        val normalized = if (resolved != null) config.copy(sourceType = resolved) else config
        profileStore.updateSettings { it.copy(galleryConfig = normalized) }
        _galleryCurrentPath.value = ""
        _galleryFolders.value = emptyList()
        _galleryItems.value = emptyList()
        refreshGallery()
    }

    suspend fun testGalleryConfig(config: GallerySourceConfig): Result<String> {
        return when (config.sourceType) {
            GallerySourceType.SMB -> remoteGalleryClient.testSmb(config)
            GallerySourceType.FTP -> remoteGalleryClient.testFtp(config)
            GallerySourceType.WEBDAV -> remoteGalleryClient.testWebDav(config)
            GallerySourceType.COMFY_HISTORY -> {
                val profile = activeProfile.value
                    ?: return Result.failure(IllegalStateException("未连接 ComfyUI 服务器"))
                apiClient.fetchHistory(profile, maxItems = 10)
                    .map { "ComfyUI 历史接口正常（最近读取到 ${it.size} 张图片）" }
            }
        }
    }

    fun navigateGalleryFolder(subPath: String) {
        _galleryCurrentPath.value = subPath
        refreshGallery()
    }

    fun navigateGalleryUp() {
        val curr = _galleryCurrentPath.value.trim('/')
        val parent = if (curr.contains('/')) curr.substringBeforeLast('/') else ""
        navigateGalleryFolder(parent)
    }

    fun refreshGallery() {
        val galleryCfg = settings.value.galleryConfig
        val activeSource = galleryCfg.resolvedActiveSource()
        viewModelScope.launch {
            _galleryLoading.value = true
            _galleryError.value = null

            when (activeSource) {
                null -> {
                    _galleryFolders.value = emptyList()
                    _galleryItems.value = emptyList()
                    _galleryError.value = "尚未开启任何画廊数据源，请点击右上角「数据源」开启至少一种"
                }
                GallerySourceType.COMFY_HISTORY -> {
                    val profile = activeProfile.value
                    if (profile == null) {
                        _galleryError.value = "未连接 ComfyUI 服务器"
                    } else {
                        apiClient.fetchHistory(profile, maxItems = 60)
                            .onSuccess { list ->
                                _galleryFolders.value = emptyList()
                                _galleryItems.value = list
                            }
                            .onFailure { err ->
                                _galleryError.value = err.message ?: "无法读取出图历史"
                            }
                    }
                }
                GallerySourceType.SMB -> {
                    remoteGalleryClient.listSmbDirectory(galleryCfg, _galleryCurrentPath.value)
                        .onSuccess { listing ->
                            _galleryCurrentPath.value = listing.currentPath
                            _galleryFolders.value = listing.folders
                            _galleryItems.value = listing.images
                        }
                        .onFailure { err ->
                            _galleryError.value = err.message ?: "SMB 连接失败"
                        }
                }
                GallerySourceType.FTP -> {
                    remoteGalleryClient.listFtpDirectory(galleryCfg, _galleryCurrentPath.value)
                        .onSuccess { listing ->
                            _galleryCurrentPath.value = listing.currentPath
                            _galleryFolders.value = listing.folders
                            _galleryItems.value = listing.images
                        }
                        .onFailure { err ->
                            _galleryError.value = err.message ?: "FTP 连接失败"
                        }
                }
                GallerySourceType.WEBDAV -> {
                    remoteGalleryClient.listWebDavDirectory(galleryCfg, _galleryCurrentPath.value)
                        .onSuccess { listing ->
                            _galleryCurrentPath.value = listing.currentPath
                            _galleryFolders.value = listing.folders
                            _galleryItems.value = listing.images
                        }
                        .onFailure { err ->
                            _galleryError.value = err.message ?: "WebDAV 连接失败"
                        }
                }
            }
            _galleryLoading.value = false
        }
    }

    // ---- Auto Batch Automation Actions ----

    fun refreshAutoBatchFoldersAndNodes(onlyIfEmpty: Boolean = false) {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            if (!onlyIfEmpty || _autoBatchState.value.folderTree.isEmpty()) {
                loraApiClient.fetchFolders(profile, LoraCategory.LORAS).onSuccess { rawFolders ->
                    val tree = FolderTreeBuilder.buildTree(rawFolders)
                    _autoBatchState.update { cur ->
                        val expanded = if (cur.expandedFolderPaths.isEmpty()) {
                            tree.filter { it.hasChildren }.map { it.fullPath }.toSet()
                        } else cur.expandedFolderPaths
                        cur.copy(folderTree = tree, expandedFolderPaths = expanded)
                    }
                }.onFailure { err ->
                    appendBatchLog("加载 LoRA 目录失败：${err.message}")
                }
            }
            loraApiClient.fetchWorkflowRegistry(profile).onSuccess { nodes ->
                val loraNodes = nodes.filter { it.supportsLora }
                _autoBatchState.update { cur ->
                    val keepSelected = cur.selectedNodeRegistryKey == "__AUTO__" ||
                        loraNodes.any { it.registryKey == cur.selectedNodeRegistryKey }
                    cur.copy(
                        targetNodes = loraNodes,
                        selectedNodeRegistryKey = if (keepSelected) cur.selectedNodeRegistryKey else "__AUTO__"
                    )
                }
            }.onFailure {
                _autoBatchState.update { it.copy(targetNodes = emptyList(), selectedNodeRegistryKey = "__AUTO__") }
            }
        }
    }

    fun updateAutoBatchConfig(transform: (AutoBatchState) -> AutoBatchState) {
        _autoBatchState.update(transform)
    }

    fun toggleAutoBatchFolderExpanded(path: String) {
        _autoBatchState.update { cur ->
            val next = cur.expandedFolderPaths.toMutableSet()
            if (!next.add(path)) next.remove(path)
            cur.copy(expandedFolderPaths = next)
        }
    }

    fun expandAllAutoBatchFolders() {
        _autoBatchState.update { cur ->
            cur.copy(expandedFolderPaths = FolderTreeBuilder.collectAllParentPaths(cur.folderTree))
        }
    }

    fun collapseAllAutoBatchFolders() {
        _autoBatchState.update { it.copy(expandedFolderPaths = emptySet()) }
    }

    fun scanAutoBatchQueue() {
        val profile = activeProfile.value ?: run {
            emitToast("请先配置 ComfyUI 服务器")
            return
        }
        val st = _autoBatchState.value
        if (st.isRunning) {
            emitToast("批量任务运行中，请先停止后再扫描")
            return
        }
        viewModelScope.launch {
            _autoBatchState.update { it.copy(isScanning = true) }
            try {
                var roots = _autoBatchState.value.folderTree
                if (roots.isEmpty()) {
                    loraApiClient.fetchFolders(profile, LoraCategory.LORAS).onSuccess { raw ->
                        roots = FolderTreeBuilder.buildTree(raw)
                        _autoBatchState.update { it.copy(folderTree = roots) }
                    }
                }
                val latest = _autoBatchState.value
                val scopeLabel = latest.selectedFolder.orEmpty().ifBlank { "全部目录" }
                appendBatchLog("开始扫描：目录=[$scopeLabel]，遍历=[${latest.traversalMode.label}]，排序=[${latest.sortBy.label}]")

                val loras = loraApiClient.fetchLorasForAutoBatch(
                    profile = profile,
                    selectedFolder = latest.selectedFolder,
                    traversalMode = latest.traversalMode,
                    sortBy = latest.sortBy,
                    folderRoots = roots
                ).getOrElse { throw it }

                val overrideStrength = latest.overrideStrengthText.trim().toFloatOrNull()
                val newTasks = mutableListOf<AutoBatchTaskItem>()
                var idx = 1
                var classifiedCount = 0

                for (lora in loras) {
                    val p = lora.triggerWordProfile
                    if (p != null && (p.hasAnyClassification || p.hasAnyPresets)) classifiedCount++
                    val combos = TriggerComboRuleEngine.generateForLora(
                        lora = lora,
                        mode = latest.comboMode,
                        includeMatchingAccessories = latest.includeAccessories,
                        includeUnclassifiedFallback = latest.includeUnclassified
                    )
                    val allWords = TriggerComboRuleEngine.collectAllWords(lora)
                    for (c in combos) {
                        newTasks.add(
                            AutoBatchTaskItem(
                                uid = UUID.randomUUID().toString(),
                                index = idx++,
                                lora = lora,
                                comboTitle = c.title,
                                ruleSource = c.ruleSource,
                                activeTriggerWords = c.activeWords,
                                allTriggerWords = allWords,
                                effectiveStrength = overrideStrength ?: lora.defaultStrength,
                                effectiveClipStrength = if (overrideStrength != null) null else lora.defaultClipStrength
                            )
                        )
                    }
                }

                _autoBatchState.update {
                    it.copy(
                        tasks = newTasks,
                        isScanning = false,
                        progressDone = 0,
                        progressTotal = newTasks.size,
                        progressSummary = "就绪：0 / ${newTasks.size}",
                        queueStatsSummary = "共 ${loras.size} 个 LoRA（已分类 $classifiedCount 个）→ ${newTasks.size} 个任务"
                    )
                }
                appendBatchLog("扫描完成：${loras.size} 个 LoRA 展开为 ${newTasks.size} 个生成任务")
                emitToast("已生成 ${newTasks.size} 个批量任务")
            } catch (e: Exception) {
                _autoBatchState.update { it.copy(isScanning = false) }
                appendBatchLog("扫描失败：${e.message}")
                emitToast("扫描失败：${e.message}")
            }
        }
    }

    fun toggleBatchTaskEnabled(uid: String) {
        _autoBatchState.update { st ->
            st.copy(tasks = st.tasks.map { if (it.uid == uid) it.copy(isEnabled = !it.isEnabled) else it })
        }
    }

    fun selectAllBatchTasks() {
        _autoBatchState.update { st -> st.copy(tasks = st.tasks.map { it.copy(isEnabled = true) }) }
    }

    fun invertBatchTasks() {
        _autoBatchState.update { st -> st.copy(tasks = st.tasks.map { it.copy(isEnabled = !it.isEnabled) }) }
    }

    fun resetBatchTaskStates() {
        if (_autoBatchState.value.isRunning) return
        _autoBatchState.update { st ->
            st.copy(
                tasks = st.tasks.map { it.copy(status = AutoBatchTaskStatus.PENDING, statusDetail = "") },
                progressDone = 0,
                progressTotal = st.tasks.size,
                progressSummary = "已重置：0 / ${st.tasks.size}"
            )
        }
    }

    fun clearBatchLogs() {
        _autoBatchState.update { it.copy(logs = emptyList()) }
    }

    fun togglePauseAutoBatch() {
        if (!_autoBatchState.value.isRunning) return
        val next = !_autoBatchState.value.isPaused
        _autoBatchState.update { it.copy(isPaused = next) }
        appendBatchLog(if (next) "已暂停（当前张生成完成后暂停）" else "已恢复批量执行")
    }

    fun stopAutoBatch() {
        if (!_autoBatchState.value.isRunning) return
        batchRunJob?.cancel()
        currentBatchWaiter?.cancel()
        activeProfile.value?.let { profile ->
            viewModelScope.launch { apiClient.interruptGeneration(profile) }
        }
    }

    fun startAutoBatch(
        applyTriggersAndQueue: suspend (
            activeWords: List<String>,
            allWords: List<String>,
            wordMeta: Map<String, TriggerWordItemMeta>?,
            presets: List<TriggerWordPreset>?,
            batchCount: Int
        ) -> BatchQueueResult
    ) {
        val profile = activeProfile.value ?: run {
            emitToast("请先配置 ComfyUI 服务器")
            return
        }
        val st = _autoBatchState.value
        if (st.isRunning) return

        val pendingUids = st.tasks
            .filter { it.isEnabled && it.status != AutoBatchTaskStatus.COMPLETED }
            .map { it.uid }
        if (pendingUids.isEmpty()) {
            emitToast("没有待执行的任务（可点「重置状态」重跑）")
            return
        }

        val batchCount = (st.batchCountText.trim().toIntOrNull() ?: 1).coerceIn(1, 50)
        val cooldownMs = ((st.cooldownSecText.trim().toDoubleOrNull() ?: 1.0).coerceIn(0.2, 30.0) * 1000.0).toLong()
        val selectedTargetNode = st.targetNodes.firstOrNull { it.registryKey == st.selectedNodeRegistryKey }
        val targetList = if (selectedTargetNode != null) listOf(selectedTargetNode) else emptyList()

        batchRunJob?.cancel()
        batchRunJob = viewModelScope.launch {
            _autoBatchState.update {
                it.copy(
                    isRunning = true,
                    isPaused = false,
                    progressDone = 0,
                    progressTotal = pendingUids.size
                )
            }
            appendBatchLog("=== 开始自动批量生产：共 ${pendingUids.size} 个任务，每组 $batchCount 张 ===")

            var doneCount = 0
            var failedCount = 0
            try {
                for (uid in pendingUids) {
                    while (_autoBatchState.value.isPaused) {
                        delay(250L)
                    }
                    val task = _autoBatchState.value.tasks.firstOrNull { it.uid == uid } ?: continue
                    if (!task.isEnabled) {
                        updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.SKIPPED) }
                        continue
                    }

                    updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.RUNNING, statusDetail = "切换 LoRA...") }
                    _autoBatchState.update {
                        it.copy(
                            progressDone = doneCount + failedCount,
                            progressSummary = "执行中 #${task.index}: ${task.lora.modelName} [${task.comboTitle}]"
                        )
                    }

                    try {
                        val preQueueIds = if (_autoBatchState.value.autoRenameAndPreview) {
                            apiClient.fetchRecentHistoryPromptIds(profile, maxItems = 8)
                        } else null

                        synchronized(batchCaptureLock) {
                            batchCapturedPromptId = ""
                            batchCapturedImages.clear()
                        }

                        // Step 1: Replace LoRA via ComfyUI-Lora-Manager API
                        val loraSyntax = task.lora.buildLoraSyntax(task.effectiveStrength, task.effectiveClipStrength)
                        appendBatchLog("[#${task.index}] 发送 LoRA: $loraSyntax | 组合: ${task.comboTitle}")
                        loraApiClient.sendLoraToWorkflow(profile, loraSyntax, replaceMode = true, targetNodes = targetList)
                            .getOrElse { throw it }

                        delay(550L)

                        // Step 2: Arm WS waiter BEFORE queuing prompt
                        batchExpectedCompletions = batchCount
                        batchObservedCompletions = 0
                        batchObservedStart = false
                        val waiter = CompletableDeferred<String>()
                        currentBatchWaiter = waiter

                        updateTaskRow(uid) { it.copy(statusDetail = "应用触发词并入队...") }
                        val qRes = applyTriggersAndQueue(
                            task.activeTriggerWords,
                            task.allTriggerWords,
                            task.lora.triggerWordProfile?.items,
                            task.lora.triggerWordProfile?.presets,
                            batchCount
                        )
                        if (!qRes.ok) {
                            throw IllegalStateException(qRes.error.ifBlank { "入队失败" })
                        }

                        updateTaskRow(uid) {
                            it.copy(
                                statusDetail = if (qRes.updatedNodes > 0) "生成中 (${batchCount}张)" else "已入队(无切换节点)"
                            )
                        }

                        // Step 3: Wait for completion via WS + /queue fallback
                        val outcome = waitForBatchTaskFinish(profile, waiter)
                        if (outcome == "COMPLETED") {
                            if (_autoBatchState.value.autoRenameAndPreview) {
                                val prefix = _autoBatchState.value.presetNamePrefix.trim().ifEmpty { "套装" }
                                updateTaskRow(uid) { it.copy(statusDetail = "更新预设与预览图...") }
                                runPostGenRenameAndPreview(profile, task, prefix, preQueueIds)
                            } else {
                                updateTaskRow(uid) { it.copy(statusDetail = "完成 (${batchCount}张)") }
                            }
                            updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.COMPLETED) }
                            doneCount++
                            val latestTitle = _autoBatchState.value.tasks.firstOrNull { it.uid == uid }?.comboTitle ?: task.comboTitle
                            appendBatchLog("[#${task.index}] 完成：${task.lora.modelName} [$latestTitle]")
                        } else if (outcome == "INTERRUPTED") {
                            updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.FAILED, statusDetail = "任务被中断") }
                            appendBatchLog("[#${task.index}] ComfyUI 任务被中断，停止队列")
                            break
                        } else {
                            updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.FAILED, statusDetail = outcome) }
                            failedCount++
                            appendBatchLog("[#${task.index}] 执行失败：$outcome")
                        }
                    } catch (ce: CancellationException) {
                        updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.PENDING, statusDetail = "已取消") }
                        throw ce
                    } catch (e: Exception) {
                        updateTaskRow(uid) { it.copy(status = AutoBatchTaskStatus.FAILED, statusDetail = e.message ?: "出错") }
                        failedCount++
                        appendBatchLog("[#${task.index}] 出错：${e.message}")
                    } finally {
                        currentBatchWaiter = null
                    }

                    val finished = doneCount + failedCount
                    _autoBatchState.update {
                        it.copy(
                            progressDone = finished,
                            progressSummary = "已完成 $doneCount / 失败 $failedCount / 共 ${pendingUids.size}"
                        )
                    }
                    if (finished < pendingUids.size) {
                        delay(cooldownMs)
                    }
                }
                appendBatchLog("=== 批量生产结束：成功 $doneCount，失败 $failedCount ===")
                emitToast("批量生产完成：$doneCount 项" + if (failedCount > 0) "，失败 $failedCount 项" else "")
            } catch (_: CancellationException) {
                appendBatchLog("=== 批量任务已手动停止 ===")
                emitToast("已停止批量生产")
            } finally {
                currentBatchWaiter = null
                _autoBatchState.update { it.copy(isRunning = false, isPaused = false) }
            }
        }
    }

    private suspend fun waitForBatchTaskFinish(
        profile: ServerProfile,
        waiter: CompletableDeferred<String>
    ): String {
        val startMs = System.currentTimeMillis()
        var emptyQueueConsecutive = 0
        while (!waiter.isCompleted) {
            val res = withTimeoutOrNull(3000L) { waiter.await() }
            if (res != null) return res
            if (System.currentTimeMillis() - startMs >= 3500L) {
                val (running, pending) = apiClient.getQueueCounts(profile)
                if (running == 0 && pending == 0) {
                    emptyQueueConsecutive++
                    if (emptyQueueConsecutive >= 2 || batchObservedStart) {
                        waiter.complete("COMPLETED")
                        return "COMPLETED"
                    }
                } else if (running > 0 || pending > 0) {
                    batchObservedStart = true
                    emptyQueueConsecutive = 0
                }
            }
        }
        return waiter.await()
    }

    private suspend fun runPostGenRenameAndPreview(
        profile: ServerProfile,
        task: AutoBatchTaskItem,
        prefix: String,
        preQueueHistoryIds: Set<String>?
    ) {
        try {
            if (task.lora.filePath.isBlank()) {
                appendBatchLog("[#${task.index}] 后处理跳过：未获取到 LoRA 文件路径")
                return
            }
            var candidates: MutableList<GeneratedImageRef>
            var promptIdSnap: String
            synchronized(batchCaptureLock) {
                promptIdSnap = batchCapturedPromptId
                candidates = batchCapturedImages.toMutableList()
            }
            if (candidates.isEmpty() || candidates.none { it.type.equals("output", ignoreCase = true) }) {
                delay(350L)
                val fromHistory = apiClient.fetchPromptOutputImages(profile, promptIdSnap, preQueueHistoryIds)
                candidates.addAll(fromHistory)
            }

            var uploadedPreviewUrl = ""
            if (candidates.isNotEmpty()) {
                val chosenImg = candidates.lastOrNull { it.type.equals("output", ignoreCase = true) } ?: candidates.last()
                val viewUrl = apiClient.buildViewImageUrl(profile, chosenImg.filename, chosenImg.subfolder, chosenImg.type)
                val bytes = apiClient.downloadBytes(profile, viewUrl).getOrElse { throw it }
                if (bytes.isNotEmpty()) {
                    uploadedPreviewUrl = loraApiClient.uploadTriggerWordPreviewBytes(profile, bytes, chosenImg.filename)
                        .getOrElse { throw it }
                }
            } else {
                appendBatchLog("[#${task.index}] 后处理提示：未捕获到本次生图输出，仅执行预设重命名")
            }

            val (twProfile, globalCats) = loraApiClient
                .fetchTriggerWordProfile(profile, task.lora.filePath, task.lora.fileName)
                .getOrElse { throw it }

            fun normSet(words: List<String>): Set<String> = words
                .map { it.trim().trimEnd(',').trim().lowercase() }
                .filter { it.isNotEmpty() }
                .toSet()

            val targetSet = normSet(task.activeTriggerWords)
            val presetsMutable = twProfile.presets.toMutableList()
            val matchIndex = if (targetSet.isNotEmpty()) {
                presetsMutable.indexOfFirst { normSet(it.words) == targetSet }
            } else -1

            val usedNames = presetsMutable.mapIndexedNotNull { idx, p ->
                if (idx == matchIndex) null else p.name.trim().lowercase()
            }.toSet()

            var seq = 1
            var nextName: String
            while (true) {
                nextName = "$prefix$seq"
                if (nextName.lowercase() !in usedNames) break
                seq++
            }

            if (matchIndex >= 0) {
                val old = presetsMutable[matchIndex]
                presetsMutable[matchIndex] = old.copy(
                    name = nextName,
                    previewUrl = uploadedPreviewUrl.ifBlank { old.previewUrl }
                )
            } else if (task.activeTriggerWords.isNotEmpty()) {
                presetsMutable.add(
                    TriggerWordPreset(
                        id = "preset_${System.currentTimeMillis()}_$seq",
                        name = nextName,
                        words = task.activeTriggerWords.map { it.trim() }.filter { it.isNotEmpty() },
                        previewUrl = uploadedPreviewUrl
                    )
                )
            } else {
                appendBatchLog("[#${task.index}] 后处理跳过：该任务无可用触发词")
                updateTaskRow(task.uid) { it.copy(statusDetail = "完成(无触发词)") }
                return
            }

            val saved = loraApiClient.saveTriggerWordProfile(
                profile = profile,
                filePath = task.lora.filePath,
                twProfile = twProfile.copy(presets = presetsMutable),
                globalCategories = globalCats
            ).getOrElse { throw it }

            updateTaskRow(task.uid) {
                it.copy(
                    lora = it.lora.copy(triggerWordProfile = saved),
                    comboTitle = nextName,
                    statusDetail = if (uploadedPreviewUrl.isBlank()) "已改名: $nextName" else "✓ $nextName+预览图"
                )
            }
            appendBatchLog(
                "[#${task.index}] 后处理完成：预设已改为「$nextName」" +
                    if (uploadedPreviewUrl.isBlank()) "（无预览图）" else "并替换预览图"
            )
        } catch (e: Exception) {
            appendBatchLog("[#${task.index}] 后处理脚本异常（不影响生图）：${e.message}")
            updateTaskRow(task.uid) { it.copy(statusDetail = "生图完成(后处理失败)") }
        }
    }

    private fun updateTaskRow(uid: String, transform: (AutoBatchTaskItem) -> AutoBatchTaskItem) {
        _autoBatchState.update { st ->
            st.copy(tasks = st.tasks.map { if (it.uid == uid) transform(it) else it })
        }
    }

    private fun appendBatchLog(msg: String) {
        val ts = SimpleDateFormat("HH:mm:ss", Locale.US).format(Date())
        val line = "[$ts] $msg"
        _autoBatchState.update { st ->
            val next = (st.logs + line).takeLast(120)
            st.copy(logs = next)
        }
    }

    private fun notifyBatchWsEvent(eventName: String, queueRemaining: Int = -1) {
        val waiter = currentBatchWaiter ?: return
        if (waiter.isCompleted) return
        when (eventName) {
            "STARTED" -> batchObservedStart = true
            "ERROR" -> waiter.complete("ComfyUI 执行报错")
            "INTERRUPTED" -> waiter.complete("INTERRUPTED")
            "COMPLETED" -> {
                batchObservedCompletions++
                if (queueRemaining == 0 || batchObservedCompletions >= batchExpectedCompletions) {
                    waiter.complete("COMPLETED")
                }
            }
            "STATUS" -> {
                if (queueRemaining == 0 && batchObservedStart) {
                    waiter.complete("COMPLETED")
                }
            }
        }
    }

    // ---- Server & App Actions ----

    suspend fun testServer(profile: ServerProfile): ConnectionTestResult {
        val normalized = profile.copy(baseUrl = ProfileStore.normalizeBaseUrl(profile.baseUrl))
        val result = apiClient.testConnection(normalized)
        if (result.success) {
            profileStore.updateProfileHealth(
                profileId = normalized.id,
                latencyMs = result.latencyMs,
                gpuName = result.gpuName,
                loraManagerDetected = result.loraManagerAvailable
            )
        }
        return result
    }

    fun saveAndActivateProfile(profile: ServerProfile) {
        profileStore.saveProfile(profile, setActive = true)
        _activeTab.value = AppTab.WORKSPACE
    }

    fun activateProfile(profileId: String) {
        profileStore.setActiveProfile(profileId)
    }

    fun deleteProfile(profileId: String) {
        profileStore.deleteProfile(profileId)
    }

    fun updateSettings(transform: (AppSettings) -> AppSettings) {
        profileStore.updateSettings(transform)
    }

    fun refreshWorkflows() {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            _workflowsLoading.value = true
            _workflowsError.value = null
            apiClient.fetchWorkflows(profile)
                .onSuccess { list -> _workflows.value = list }
                .onFailure { err -> _workflowsError.value = err.message ?: "获取应用列表失败" }
            _workflowsLoading.value = false
        }
    }

    suspend fun loadWorkflowContent(entry: WorkflowEntry): Result<String> {
        val profile = activeProfile.value ?: return Result.failure(IllegalStateException("未连接服务器"))
        return apiClient.fetchWorkflowJson(profile, entry.path)
    }

    fun interruptGeneration() {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            val ok = apiClient.interruptGeneration(profile)
            emitToast(if (ok) "已发送中断请求" else "中断请求发送失败")
        }
    }

    fun clearQueue() {
        val profile = activeProfile.value ?: return
        viewModelScope.launch {
            val ok = apiClient.clearQueue(profile)
            emitToast(if (ok) "已清空等待队列" else "清空队列失败")
        }
    }

    fun onWorkspaceWsMessage(type: String, payloadJson: String) {
        runCatching {
            val data = wsJson.parseToJsonElement(payloadJson) as? JsonObject ?: JsonObject(emptyMap())
            val promptId = (data["prompt_id"] as? JsonPrimitive)?.contentOrNull.orEmpty()
            if (promptId.isNotBlank()) {
                synchronized(batchCaptureLock) { batchCapturedPromptId = promptId }
            }
            when (type) {
                "status" -> {
                    val rem = ((data["status"] as? JsonObject)?.get("exec_info") as? JsonObject)
                        ?.get("queue_remaining")?.let { (it as? JsonPrimitive)?.intOrNull }
                    if (rem != null) {
                        _webViewLiveProgress.update {
                            it.copy(
                                queueRemaining = rem,
                                isGenerating = if (rem == 0) false else it.isGenerating,
                                currentStep = if (rem == 0) 0 else it.currentStep,
                                totalSteps = if (rem == 0) 0 else it.totalSteps
                            )
                        }
                        if (rem > 0) notifyBatchWsEvent("STARTED", rem)
                        else notifyBatchWsEvent("STATUS", 0)
                    }
                }
                "execution_start" -> {
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = true, currentStep = 0, totalSteps = 0)
                    }
                    notifyBatchWsEvent("STARTED")
                }
                "executed" -> {
                    val outObj = data["output"] as? JsonObject
                    if (outObj != null) {
                        val captured = mutableListOf<GeneratedImageRef>()
                        listOfNotNull(outObj["images"] as? JsonArray, outObj["gifs"] as? JsonArray).forEach { arr ->
                            arr.forEach { el ->
                                val im = el as? JsonObject ?: return@forEach
                                val fn = (im["filename"] as? JsonPrimitive)?.contentOrNull.orEmpty()
                                if (fn.isNotBlank()) {
                                    val sub = (im["subfolder"] as? JsonPrimitive)?.contentOrNull.orEmpty()
                                    val tp = (im["type"] as? JsonPrimitive)?.contentOrNull ?: "output"
                                    captured.add(GeneratedImageRef(fn, sub, tp))
                                }
                            }
                        }
                        if (captured.isNotEmpty()) {
                            synchronized(batchCaptureLock) { batchCapturedImages.addAll(captured) }
                        }
                    }
                }
                "executing" -> {
                    val nodeId = (data["node"] as? JsonPrimitive)?.contentOrNull
                    if (nodeId == null) {
                        _webViewLiveProgress.update {
                            it.copy(isGenerating = false, currentStep = 0, totalSteps = 0, currentNodeTitle = null)
                        }
                        notifyBatchWsEvent("COMPLETED")
                    } else {
                        _webViewLiveProgress.update {
                            it.copy(isGenerating = true, currentNodeTitle = "节点 #$nodeId")
                        }
                    }
                }
                "progress" -> {
                    val value = (data["value"] as? JsonPrimitive)?.intOrNull ?: 0
                    val max = (data["max"] as? JsonPrimitive)?.intOrNull ?: 0
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = true, currentStep = value, totalSteps = max)
                    }
                }
                "execution_success" -> {
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = false, currentStep = 0, totalSteps = 0, currentNodeTitle = null)
                    }
                    notifyBatchWsEvent("COMPLETED")
                }
                "execution_interrupted" -> {
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = false, currentStep = 0, totalSteps = 0, currentNodeTitle = null)
                    }
                    notifyBatchWsEvent("INTERRUPTED")
                }
                "execution_error" -> {
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = false, currentStep = 0, totalSteps = 0, currentNodeTitle = null)
                    }
                    notifyBatchWsEvent("ERROR")
                }
            }
        }
    }

    fun onBridgeEvent(event: LoraBridgeEvent) {
        _bridgeBanner.value = event
        bannerDismissJob?.cancel()
        bannerDismissJob = viewModelScope.launch {
            // Short, snappy 2-second side chat bubble duration
            delay(2000L)
            _bridgeBanner.value = null
        }
        if (settings.value.autoSwitchAfterLoraSend || event.actionType == BridgeActionType.WORKFLOW) {
            _activeTab.value = AppTab.WORKSPACE
        }
    }

    fun dismissBridgeBanner() {
        bannerDismissJob?.cancel()
        _bridgeBanner.value = null
    }

    fun emitToast(message: String) {
        _toastMessages.tryEmit(message)
    }

    private fun probeActiveProfileSilently(profile: ServerProfile) {
        viewModelScope.launch {
            val result = apiClient.testConnection(profile)
            if (result.success) {
                profileStore.updateProfileHealth(
                    profileId = profile.id,
                    latencyMs = result.latencyMs,
                    gpuName = result.gpuName,
                    loraManagerDetected = result.loraManagerAvailable
                )
            }
        }
    }

    override fun onCleared() {
        super.onCleared()
        wsMonitor.disconnect()
    }
}
