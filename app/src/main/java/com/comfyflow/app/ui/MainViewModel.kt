package com.comfyflow.app.ui

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import coil.ImageLoader
import com.comfyflow.app.data.AppSettings
import com.comfyflow.app.data.AppTab
import com.comfyflow.app.data.BaseModelFilterOption
import com.comfyflow.app.data.BridgeActionType
import com.comfyflow.app.data.ConnectionTestResult
import com.comfyflow.app.data.FolderTreeBuilder
import com.comfyflow.app.data.FolderTreeNode
import com.comfyflow.app.data.GalleryItem
import com.comfyflow.app.data.GallerySourceConfig
import com.comfyflow.app.data.GallerySourceType
import com.comfyflow.app.data.GenerationState
import com.comfyflow.app.data.LoraBridgeEvent
import com.comfyflow.app.data.LoraCategory
import com.comfyflow.app.data.LoraModelItem
import com.comfyflow.app.data.LoraSortOption
import com.comfyflow.app.data.ProfileStore
import com.comfyflow.app.data.RemoteDirectoryEntry
import com.comfyflow.app.data.ServerProfile
import com.comfyflow.app.data.WorkflowEntry
import com.comfyflow.app.data.WorkflowTargetNode
import com.comfyflow.app.network.ComfyApiClient
import com.comfyflow.app.network.ComfyWebSocketMonitor
import com.comfyflow.app.network.LoraManagerApiClient
import com.comfyflow.app.network.RemoteGalleryClient
import com.comfyflow.app.network.TaskLifecycleEvent
import com.comfyflow.app.utils.MediaSaver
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
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject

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
                    }
                }
                "execution_start" -> {
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = true, currentStep = 0, totalSteps = 0)
                    }
                }
                "executing" -> {
                    val nodeId = (data["node"] as? JsonPrimitive)?.contentOrNull
                    if (nodeId == null) {
                        _webViewLiveProgress.update {
                            it.copy(isGenerating = false, currentStep = 0, totalSteps = 0, currentNodeTitle = null)
                        }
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
                "execution_success", "execution_interrupted", "execution_error" -> {
                    _webViewLiveProgress.update {
                        it.copy(isGenerating = false, currentStep = 0, totalSteps = 0, currentNodeTitle = null)
                    }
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
