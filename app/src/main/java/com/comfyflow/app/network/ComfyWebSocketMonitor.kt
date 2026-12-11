package com.comfyflow.app.network

import com.comfyflow.app.data.ConnectionStatus
import com.comfyflow.app.data.GenerationState
import com.comfyflow.app.data.ServerProfile
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.contentOrNull
import kotlinx.serialization.json.intOrNull
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import okio.ByteString
import java.util.UUID

enum class TaskLifecycleEvent {
    STARTED,
    COMPLETED,
    INTERRUPTED,
    ERROR
}

class ComfyWebSocketMonitor(
    private val apiClient: ComfyApiClient,
    private val scope: CoroutineScope
) {
    private val json = Json { ignoreUnknownKeys = true; isLenient = true }
    val monitorClientId: String = "comfyflow-mon-${UUID.randomUUID().toString().take(8)}"
    private val clientId: String get() = monitorClientId

    private val _state = MutableStateFlow(GenerationState())
    val state: StateFlow<GenerationState> = _state.asStateFlow()

    private val _onGenerationFinished = MutableSharedFlow<String>(extraBufferCapacity = 8)
    val onGenerationFinished: SharedFlow<String> = _onGenerationFinished.asSharedFlow()

    private val _taskLifecycleEvents = MutableSharedFlow<TaskLifecycleEvent>(extraBufferCapacity = 16)
    val taskLifecycleEvents: SharedFlow<TaskLifecycleEvent> = _taskLifecycleEvents.asSharedFlow()

    private var activeProfile: ServerProfile? = null
    private var webSocket: WebSocket? = null
    private var okHttpClient: OkHttpClient? = null
    private var reconnectJob: Job? = null
    private var reconnectAttempt = 0
    private var isStopped = true

    fun connect(profile: ServerProfile) {
        disconnect()
        activeProfile = profile
        isStopped = false
        reconnectAttempt = 0
        openSocket(profile)
    }

    fun disconnect() {
        isStopped = true
        reconnectJob?.cancel()
        reconnectJob = null
        webSocket?.close(1000, "Switching profile")
        webSocket = null
        activeProfile = null
        _state.value = GenerationState(connectionStatus = ConnectionStatus.DISCONNECTED)
    }

    private fun openSocket(profile: ServerProfile) {
        if (isStopped) return
        val wsUrl = buildWsUrl(profile.baseUrl) ?: return

        _state.update {
            it.copy(
                connectionStatus = ConnectionStatus.CONNECTING,
                lastError = null
            )
        }

        val client = apiClient.buildOkHttpClient(profile, timeoutSeconds = 20L)
            .newBuilder()
            .pingInterval(20, java.util.concurrent.TimeUnit.SECONDS)
            .build()
        okHttpClient = client

        val request = Request.Builder().url(wsUrl).build()
        webSocket = client.newWebSocket(request, object : WebSocketListener() {
            override fun onOpen(ws: WebSocket, response: Response) {
                reconnectAttempt = 0
                _state.update {
                    it.copy(
                        connectionStatus = ConnectionStatus.CONNECTED,
                        lastError = null
                    )
                }
            }

            override fun onMessage(ws: WebSocket, text: String) {
                handleTextMessage(text)
            }

            override fun onMessage(ws: WebSocket, bytes: ByteString) {
                // ComfyUI binary preview frames: 4-byte event type (1=PREVIEW_IMAGE), 4-byte format (1=JPEG, 2=PNG)
                if (bytes.size > 8) {
                    val raw = bytes.toByteArray()
                    val eventType = ((raw[0].toInt() and 0xFF) shl 24) or
                        ((raw[1].toInt() and 0xFF) shl 16) or
                        ((raw[2].toInt() and 0xFF) shl 8) or
                        (raw[3].toInt() and 0xFF)
                    if (eventType == 1) {
                        val imageBytes = raw.copyOfRange(8, raw.size)
                        _state.update { it.copy(previewImageBytes = imageBytes) }
                    }
                }
            }

            override fun onFailure(ws: WebSocket, t: Throwable, response: Response?) {
                if (isStopped) return
                _state.update {
                    it.copy(
                        connectionStatus = ConnectionStatus.ERROR,
                        lastError = t.message
                    )
                }
                scheduleReconnect()
            }

            override fun onClosed(ws: WebSocket, code: Int, reason: String) {
                if (isStopped) return
                _state.update { it.copy(connectionStatus = ConnectionStatus.DISCONNECTED) }
                scheduleReconnect()
            }
        })
    }

    private fun handleTextMessage(text: String) {
        runCatching {
            val root = json.parseToJsonElement(text).jsonObject
            val type = root["type"]?.jsonPrimitive?.contentOrNull ?: return
            val data = root["data"] as? JsonObject

            when (type) {
                "status" -> {
                    val remaining = data?.get("status")?.jsonObject
                        ?.get("exec_info")?.jsonObject
                        ?.get("queue_remaining")?.jsonPrimitive?.intOrNull
                    if (remaining != null) {
                        _state.update {
                            it.copy(
                                queueRemaining = remaining,
                                isGenerating = if (remaining == 0) false else it.isGenerating
                            )
                        }
                    }
                }
                "execution_start" -> {
                    val promptId = data?.get("prompt_id")?.jsonPrimitive?.contentOrNull
                    _state.update {
                        it.copy(
                            isGenerating = true,
                            activePromptId = promptId,
                            currentStep = 0,
                            totalSteps = 0,
                            previewImageBytes = null,
                            lastError = null
                        )
                    }
                    _taskLifecycleEvents.tryEmit(TaskLifecycleEvent.STARTED)
                }
                "executing" -> {
                    val nodeId = data?.get("node")?.jsonPrimitive?.contentOrNull
                    val promptId = data?.get("prompt_id")?.jsonPrimitive?.contentOrNull
                    if (nodeId == null) {
                        // Execution finished!
                        val finishedId = promptId ?: _state.value.activePromptId.orEmpty()
                        val wasGenerating = _state.value.isGenerating
                        _state.update {
                            it.copy(
                                isGenerating = false,
                                currentNodeId = null,
                                currentNodeTitle = null,
                                currentStep = 0,
                                totalSteps = 0,
                                lastCompletedPromptId = finishedId
                            )
                        }
                        if (wasGenerating) {
                            _taskLifecycleEvents.tryEmit(TaskLifecycleEvent.COMPLETED)
                            if (finishedId.isNotEmpty()) {
                                _onGenerationFinished.tryEmit(finishedId)
                            }
                        }
                    } else {
                        _state.update {
                            it.copy(
                                isGenerating = true,
                                currentNodeId = nodeId,
                                currentNodeTitle = "节点 #$nodeId"
                            )
                        }
                    }
                }
                "progress" -> {
                    val value = data?.get("value")?.jsonPrimitive?.intOrNull ?: 0
                    val max = data?.get("max")?.jsonPrimitive?.intOrNull ?: 0
                    val nodeId = data?.get("node")?.jsonPrimitive?.contentOrNull
                    _state.update {
                        it.copy(
                            isGenerating = true,
                            currentStep = value,
                            totalSteps = max,
                            currentNodeId = nodeId ?: it.currentNodeId
                        )
                    }
                }
                "executed" -> {
                    val promptId = data?.get("prompt_id")?.jsonPrimitive?.contentOrNull
                    if (!promptId.isNullOrBlank()) {
                        _state.update { it.copy(lastCompletedPromptId = promptId) }
                    }
                }
                "execution_interrupted" -> {
                    _state.update {
                        it.copy(
                            isGenerating = false,
                            currentNodeId = null,
                            currentNodeTitle = null,
                            currentStep = 0,
                            totalSteps = 0,
                            previewImageBytes = null
                        )
                    }
                    _taskLifecycleEvents.tryEmit(TaskLifecycleEvent.INTERRUPTED)
                }
                "execution_error" -> {
                    val errMsg = data?.get("exception_message")?.jsonPrimitive?.contentOrNull ?: "工作流执行出错"
                    _state.update {
                        it.copy(
                            isGenerating = false,
                            currentNodeId = null,
                            currentStep = 0,
                            totalSteps = 0,
                            lastError = errMsg
                        )
                    }
                    _taskLifecycleEvents.tryEmit(TaskLifecycleEvent.ERROR)
                }
            }
        }
    }

    private fun scheduleReconnect() {
        val profile = activeProfile ?: return
        reconnectJob?.cancel()
        reconnectJob = scope.launch {
            val backoffMs = (2000L * (1 shl reconnectAttempt.coerceAtMost(4))).coerceAtMost(15000L)
            reconnectAttempt++
            delay(backoffMs)
            if (!isStopped && activeProfile?.id == profile.id) {
                openSocket(profile)
            }
        }
    }

    private fun buildWsUrl(baseUrl: String): String? {
        val clean = baseUrl.trim().trimEnd('/')
        if (clean.isEmpty()) return null
        val wsBase = when {
            clean.startsWith("https://", ignoreCase = true) -> "wss://" + clean.removePrefix("https://")
            clean.startsWith("http://", ignoreCase = true) -> "ws://" + clean.removePrefix("http://")
            else -> "ws://$clean"
        }
        return "$wsBase/ws?clientId=$clientId"
    }
}
