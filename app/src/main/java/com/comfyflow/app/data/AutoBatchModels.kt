package com.comfyflow.app.data

data class TriggerWordItemMeta(
    val category: String = "",
    val code: String = "",
    val color: String = "",
    val note: String = "",
    val previewUrl: String = ""
)

data class TriggerWordPreset(
    val id: String = "",
    val name: String = "",
    val words: List<String> = emptyList(),
    val previewUrl: String = "",
    val note: String = ""
)

data class TriggerWordProfile(
    val items: Map<String, TriggerWordItemMeta> = emptyMap(),
    val presets: List<TriggerWordPreset> = emptyList()
) {
    val hasAnyClassification: Boolean get() = items.isNotEmpty()
    val hasAnyPresets: Boolean get() = presets.isNotEmpty()
}

enum class AutoBatchSortOption(val apiValue: String, val label: String) {
    NAME_ASC("name:asc", "名称 (A-Z)"),
    NAME_DESC("name:desc", "名称 (Z-A)"),
    DATE_DESC("date:desc", "添加日期 (最新)"),
    DATE_ASC("date:asc", "添加日期 (最旧)"),
    PUBLISHED_DESC("published:desc", "发布日期 (最新)"),
    PUBLISHED_ASC("published:asc", "发布日期 (最旧)"),
    SIZE_DESC("size:desc", "文件大小 (最大)"),
    SIZE_ASC("size:asc", "文件大小 (最小)"),
    USAGE_DESC("usage:desc", "使用次数 (最多)"),
    USAGE_ASC("usage:asc", "使用次数 (最少)"),
    VERSIONS_COUNT_DESC("versions_count:desc", "本地版本数 (从多到少)"),
    VERSIONS_COUNT_ASC("versions_count:asc", "本地版本数 (从少到多)"),
    RANDOM("random", "随机排序")
}

enum class AutoBatchTraversalMode(val label: String) {
    HIERARCHICAL_BY_FOLDER("按目录层级逐层遍历"),
    FLAT_RECURSIVE("跨子目录统一排序"),
    CURRENT_FOLDER_ONLY("仅当前选中目录")
}

enum class AutoBatchComboMode(val label: String) {
    PRESETS_THEN_RULES("预设组合优先（无预设按编号规则）"),
    BASE_ONLY("仅使用「角色基础」（搭配自定义服装）"),
    PRESETS_ONLY("仅使用「预设组合」（已保存预设）"),
    RULES_ONLY("严格按编号 [角色基础N + 服装N-M]")
}

enum class AutoBatchTaskStatus(val label: String) {
    PENDING("待执行"),
    RUNNING("生成中..."),
    COMPLETED("已完成"),
    FAILED("失败"),
    SKIPPED("已跳过")
}

data class AutoBatchTaskItem(
    val uid: String,
    val index: Int,
    val lora: LoraModelItem,
    val comboTitle: String,
    val ruleSource: String,
    val activeTriggerWords: List<String>,
    val allTriggerWords: List<String>,
    val effectiveStrength: Float,
    val effectiveClipStrength: Float?,
    val isEnabled: Boolean = true,
    val status: AutoBatchTaskStatus = AutoBatchTaskStatus.PENDING,
    val statusDetail: String = ""
) {
    val folderDisplay: String get() = lora.folder.ifBlank { "根目录" }
    val strengthDisplay: String get() = "×${LoraModelItem.formatStrength(effectiveStrength)}"
    val triggerPreview: String
        get() = if (activeTriggerWords.isEmpty()) "（无触发词）"
        else activeTriggerWords.joinToString(" | ").let { if (it.length > 120) it.take(120) + "..." else it }
}

data class GeneratedImageRef(
    val filename: String,
    val subfolder: String,
    val type: String
)

data class BatchQueueResult(
    val ok: Boolean,
    val updatedNodes: Int = 0,
    val error: String = ""
)

object TriggerComboRuleEngine {

    data class GeneratedCombo(
        val title: String,
        val ruleSource: String,
        val activeWords: List<String>
    )

    private data class Entry(
        val word: String,
        val category: String,
        val code: String,
        val mainGroup: String,
        val subGroup: String
    )

    private data class OutfitBucket(
        val code: String,
        val mainGroup: String,
        val categoryName: String,
        val words: MutableList<String>
    )

    private data class CodeKey(
        val hasNum: Int,
        val mainNum: Int,
        val hasSub: Int,
        val subNum: Int,
        val raw: String
    ) : Comparable<CodeKey> {
        override fun compareTo(other: CodeKey): Int {
            return compareValuesBy(this, other, { it.hasNum }, { it.mainNum }, { it.hasSub }, { it.subNum }, { it.raw })
        }
    }

    private val digitsRegex = Regex("\\d+")

    private fun splitCode(code: String): Pair<String, String> {
        val clean = code.trim().replace('_', '-').replace('.', '-')
        if (clean.isEmpty()) return "" to ""
        val parts = clean.split('-', limit = 2).map { it.trim() }
        return if (parts.size == 2) parts[0] to parts[1] else parts[0] to ""
    }

    private fun codeSortKey(code: String): CodeKey {
        val clean = code.trim()
        if (clean.isEmpty()) return CodeKey(1, Int.MAX_VALUE, 1, Int.MAX_VALUE, "")
        val (main, sub) = splitCode(clean)
        val mainN = digitsRegex.find(main)?.value?.toIntOrNull()
        val subN = digitsRegex.find(sub)?.value?.toIntOrNull()
        return CodeKey(
            hasNum = if (mainN != null) 0 else 1,
            mainNum = mainN ?: Int.MAX_VALUE,
            hasSub = when {
                sub.isEmpty() -> 0
                subN != null -> 1
                else -> 2
            },
            subNum = subN ?: Int.MAX_VALUE,
            raw = clean
        )
    }

    private fun isBaseCategory(cat: String): Boolean {
        if (cat.isBlank()) return false
        return listOf("基础", "人物", "角色", "base", "character").any { cat.contains(it, ignoreCase = true) }
    }

    private fun isOutfitCategory(cat: String): Boolean {
        if (cat.isBlank()) return false
        return listOf("服装", "套装", "皮肤", "服饰", "outfit", "costume", "cloth").any { cat.contains(it, ignoreCase = true) }
    }

    private fun isAccessoryCategory(cat: String): Boolean {
        if (cat.isBlank()) return false
        return listOf("配饰", "饰品", "道具", "accessor").any { cat.contains(it, ignoreCase = true) }
    }

    fun collectAllWords(lora: LoraModelItem): List<String> {
        val list = mutableListOf<String>()
        val seen = linkedSetOf<String>()
        fun addWord(raw: String) {
            val t = raw.trim()
            if (t.isNotEmpty() && seen.add(t.lowercase())) list.add(t)
        }
        lora.trainedWords.forEach { addWord(it) }
        lora.triggerWordProfile?.items?.keys?.forEach { addWord(it) }
        lora.triggerWordProfile?.presets?.forEach { p -> p.words.forEach { addWord(it) } }
        return list
    }

    fun generateForLora(
        lora: LoraModelItem,
        mode: AutoBatchComboMode,
        includeMatchingAccessories: Boolean,
        includeUnclassifiedFallback: Boolean
    ): List<GeneratedCombo> {
        val profile = lora.triggerWordProfile
        val allWords = collectAllWords(lora)

        // 0. BaseOnly mode: emit ONLY each LoRA's 「角色基础」 groups (ideal for batching characters with custom outfits)
        if (mode == AutoBatchComboMode.BASE_ONLY) {
            if (profile != null && profile.hasAnyClassification) {
                val itemLookup = profile.items.entries.associate { it.key.trim().lowercase() to it.value }
                val baseEntries = mutableListOf<Entry>()
                for (word in allWords) {
                    val meta = itemLookup[word.trim().lowercase()] ?: continue
                    val cat = meta.category.trim()
                    if (!isBaseCategory(cat)) continue
                    val code = meta.code.trim()
                    val (main, sub) = splitCode(code)
                    baseEntries.add(Entry(word, cat, code, main, sub))
                }
                if (baseEntries.isNotEmpty()) {
                    return baseEntries
                        .groupBy { it.mainGroup }
                        .entries
                        .sortedBy { codeSortKey(it.key) }
                        .map { (gKey, list) ->
                            val baseCatName = list.first().category
                            val label = if (gKey.isEmpty()) baseCatName else "$baseCatName$gKey"
                            GeneratedCombo(
                                title = "$label（仅基础）",
                                ruleSource = "仅角色基础",
                                activeWords = list.map { it.word }.distinctBy { it.lowercase() }
                            )
                        }
                }
            }
            if (!includeUnclassifiedFallback) return emptyList()
            return listOf(
                GeneratedCombo(
                    title = if (allWords.isNotEmpty()) "默认全部触发词 (${allWords.size})" else "无触发词（直接生图）",
                    ruleSource = "未分类默认",
                    activeWords = allWords
                )
            )
        }

        // 1. Saved Presets
        if ((mode == AutoBatchComboMode.PRESETS_THEN_RULES || mode == AutoBatchComboMode.PRESETS_ONLY) &&
            profile != null && profile.hasAnyPresets
        ) {
            return profile.presets
                .filter { it.words.isNotEmpty() }
                .map { p ->
                    GeneratedCombo(
                        title = p.name,
                        ruleSource = "已保存预设",
                        activeWords = p.words.distinctBy { it.lowercase() }
                    )
                }
        }
        if (mode == AutoBatchComboMode.PRESETS_ONLY) return emptyList()

        // 2. Hierarchical Numbering Rule Engine: [角色基础N + 服装N / N-1 / N-2 ...] + matching 配饰
        if (profile != null && profile.hasAnyClassification) {
            val itemLookup = profile.items.entries.associate { it.key.trim().lowercase() to it.value }
            val entries = mutableListOf<Entry>()
            for (word in allWords) {
                val meta = itemLookup[word.trim().lowercase()] ?: continue
                val cat = meta.category.trim()
                val code = meta.code.trim()
                if (cat.isEmpty() && code.isEmpty()) continue
                val (main, sub) = splitCode(code)
                entries.add(Entry(word, cat, code, main, sub))
            }

            if (entries.isNotEmpty()) {
                val bases = entries.filter { isBaseCategory(it.category) }
                val outfits = entries.filter { isOutfitCategory(it.category) }
                val accessories = if (includeMatchingAccessories) {
                    entries.filter { isAccessoryCategory(it.category) }
                } else emptyList()

                val combos = buildNumberedCombos(bases, outfits, accessories)
                if (combos.isNotEmpty()) return combos

                val byGroup = entries.groupBy { it.mainGroup }.entries.sortedBy { codeSortKey(it.key) }
                val customCombos = byGroup.map { (key, list) ->
                    val label = if (key.isEmpty()) list.map { it.category }.distinct().joinToString(" + ") else "分组 $key"
                    GeneratedCombo(
                        title = label,
                        ruleSource = "自定义分类编号",
                        activeWords = list.map { it.word }.distinctBy { it.lowercase() }
                    )
                }
                if (customCombos.isNotEmpty()) return customCombos
            }
        }

        // 3. Unclassified fallback
        if (!includeUnclassifiedFallback) return emptyList()
        return listOf(
            GeneratedCombo(
                title = if (allWords.isNotEmpty()) "默认全部触发词 (${allWords.size})" else "无触发词（直接生图）",
                ruleSource = "未分类默认",
                activeWords = allWords
            )
        )
    }

    private fun buildNumberedCombos(
        bases: List<Entry>,
        outfits: List<Entry>,
        accessories: List<Entry>
    ): List<GeneratedCombo> {
        val result = mutableListOf<GeneratedCombo>()
        if (bases.isEmpty() && outfits.isEmpty()) return result

        val baseGroups = bases.groupBy { it.mainGroup }.entries.sortedBy { codeSortKey(it.key) }
        val sortedOutfits = outfits.sortedBy { codeSortKey(it.code) }

        val outfitBuckets = mutableListOf<OutfitBucket>()
        for (o in sortedOutfits) {
            val existing = if (o.code.isNotEmpty()) {
                outfitBuckets.firstOrNull { it.code.equals(o.code, ignoreCase = true) }
            } else null
            if (existing != null) {
                existing.words.add(o.word)
            } else {
                outfitBuckets.add(OutfitBucket(o.code, o.mainGroup, o.category, mutableListOf(o.word)))
            }
        }

        fun findMatchingAccessories(groupKey: String, outfitCode: String): Pair<List<String>, String> {
            val matched = accessories.filter { a ->
                (outfitCode.isNotEmpty() && a.code.equals(outfitCode, ignoreCase = true)) ||
                    (a.subGroup.isEmpty() && groupKey.isNotEmpty() && a.mainGroup.equals(groupKey, ignoreCase = true))
            }
            if (matched.isEmpty()) return emptyList<String>() to ""
            val lbl = " + " + matched.map { "${it.category}${it.code}" }.distinct().joinToString("+")
            return matched.map { it.word } to lbl
        }

        val usedOutfitIndices = hashSetOf<Int>()
        val singleBaseCoversAll = baseGroups.size == 1

        for ((gKey, baseList) in baseGroups) {
            val baseWords = baseList.map { it.word }
            val baseLabel = "${baseList.first().category}$gKey"

            val matchedIndices = mutableListOf<Int>()
            outfitBuckets.forEachIndexed { oi, ob ->
                if (oi in usedOutfitIndices) return@forEachIndexed
                val matches = (gKey.isNotEmpty() && ob.mainGroup.equals(gKey, ignoreCase = true)) ||
                    (gKey.isEmpty() && ob.mainGroup.isEmpty()) ||
                    singleBaseCoversAll
                if (matches) matchedIndices.add(oi)
            }

            if (matchedIndices.isEmpty()) {
                val (accWords, accLbl) = findMatchingAccessories(gKey, gKey)
                val words = (baseWords + accWords).distinctBy { it.lowercase() }
                result.add(GeneratedCombo("$baseLabel$accLbl", "编号规则", words))
            } else {
                matchedIndices.forEachIndexed { k, oi ->
                    usedOutfitIndices.add(oi)
                    val ob = outfitBuckets[oi]
                    val outfitLabel = if (ob.code.isEmpty()) "${ob.categoryName}#${k + 1}" else "${ob.categoryName}${ob.code}"
                    val (accWords, accLbl) = findMatchingAccessories(gKey.ifEmpty { ob.mainGroup }, ob.code)
                    val words = (baseWords + ob.words + accWords).distinctBy { it.lowercase() }
                    result.add(GeneratedCombo("$baseLabel + $outfitLabel$accLbl", "编号规则", words))
                }
            }
        }

        outfitBuckets.forEachIndexed { oi, ob ->
            if (oi in usedOutfitIndices) return@forEachIndexed
            val outfitLabel = if (ob.code.isEmpty()) "${ob.categoryName}#${oi + 1}" else "${ob.categoryName}${ob.code}"
            val (accWords, accLbl) = findMatchingAccessories(ob.mainGroup, ob.code)
            val words = (ob.words + accWords).distinctBy { it.lowercase() }
            result.add(GeneratedCombo("$outfitLabel$accLbl", "编号规则", words))
        }

        return result
    }
}
