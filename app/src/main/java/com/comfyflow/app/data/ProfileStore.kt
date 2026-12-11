package com.comfyflow.app.data

import android.content.Context
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.serialization.encodeToString
import kotlinx.serialization.json.Json

class ProfileStore(context: Context) {

    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val json = Json {
        ignoreUnknownKeys = true
        encodeDefaults = true
    }

    private val _profiles = MutableStateFlow(loadProfiles())
    val profiles: StateFlow<List<ServerProfile>> = _profiles.asStateFlow()

    private val _activeProfileId = MutableStateFlow(loadActiveProfileId())
    val activeProfileId: StateFlow<String?> = _activeProfileId.asStateFlow()

    private val _settings = MutableStateFlow(loadSettings())
    val settings: StateFlow<AppSettings> = _settings.asStateFlow()

    val activeProfile: ServerProfile?
        get() = _profiles.value.firstOrNull { it.id == _activeProfileId.value } ?: _profiles.value.firstOrNull()

    fun saveProfile(profile: ServerProfile, setActive: Boolean = true) {
        val normalized = profile.copy(
            baseUrl = normalizeBaseUrl(profile.baseUrl),
            lastUsedAt = System.currentTimeMillis()
        )
        val current = _profiles.value.toMutableList()
        val existingIdx = current.indexOfFirst { it.id == normalized.id }
        if (existingIdx >= 0) {
            current[existingIdx] = normalized
        } else {
            current.add(0, normalized)
        }
        persistProfiles(current)
        if (setActive || _activeProfileId.value == null) {
            setActiveProfile(normalized.id)
        }
    }

    fun deleteProfile(profileId: String) {
        val updated = _profiles.value.filterNot { it.id == profileId }
        persistProfiles(updated)
        if (_activeProfileId.value == profileId) {
            setActiveProfile(updated.firstOrNull()?.id)
        }
    }

    fun setActiveProfile(profileId: String?) {
        _activeProfileId.value = profileId
        prefs.edit().putString(KEY_ACTIVE_ID, profileId).apply()
    }

    fun updateProfileHealth(
        profileId: String,
        latencyMs: Long?,
        gpuName: String?,
        loraManagerDetected: Boolean
    ) {
        val updated = _profiles.value.map { profile ->
            if (profile.id == profileId) {
                profile.copy(
                    lastLatencyMs = latencyMs,
                    gpuName = gpuName ?: profile.gpuName,
                    loraManagerDetected = loraManagerDetected,
                    lastUsedAt = System.currentTimeMillis()
                )
            } else {
                profile
            }
        }
        persistProfiles(updated)
    }

    fun updateSettings(transform: (AppSettings) -> AppSettings) {
        val updated = transform(_settings.value)
        _settings.value = updated
        prefs.edit().putString(KEY_SETTINGS, json.encodeToString(updated)).apply()
    }

    private fun persistProfiles(list: List<ServerProfile>) {
        _profiles.value = list
        prefs.edit().putString(KEY_PROFILES, json.encodeToString(list)).apply()
    }

    private fun loadProfiles(): List<ServerProfile> {
        val raw = prefs.getString(KEY_PROFILES, null) ?: return emptyList()
        return runCatching { json.decodeFromString<List<ServerProfile>>(raw) }.getOrDefault(emptyList())
    }

    private fun loadActiveProfileId(): String? = prefs.getString(KEY_ACTIVE_ID, null)

    private fun loadSettings(): AppSettings {
        val raw = prefs.getString(KEY_SETTINGS, null) ?: return AppSettings()
        return runCatching { json.decodeFromString<AppSettings>(raw) }.getOrDefault(AppSettings())
    }

    companion object {
        private const val PREFS_NAME = "comfyflow_store_v1"
        private const val KEY_PROFILES = "server_profiles"
        private const val KEY_ACTIVE_ID = "active_profile_id"
        private const val KEY_SETTINGS = "app_settings"

        fun normalizeBaseUrl(rawInput: String): String {
            var url = rawInput.trim()
            if (url.isEmpty()) return ""
            if (!url.startsWith("http://", ignoreCase = true) &&
                !url.startsWith("https://", ignoreCase = true)
            ) {
                url = "http://$url"
            }
            url = url.trimEnd('/')
            // If user accidentally pasted /loras or /index.html, strip the suffix
            val suffixes = listOf("/loras", "/checkpoints", "/recipes", "/index.html")
            for (suffix in suffixes) {
                if (url.endsWith(suffix, ignoreCase = true)) {
                    url = url.dropLast(suffix.length)
                }
            }
            return url.trimEnd('/')
        }

        fun isLoopbackUrl(rawInput: String): Boolean {
            val lower = rawInput.lowercase()
            return lower.contains("127.0.0.1") || lower.contains("localhost") || lower.contains("::1")
        }
    }
}
