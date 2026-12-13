# ComfyEverywhere API 与通信协议参考

本文档列出 ComfyEverywhere 与 ComfyUI 服务端、WebView 工作台、魔改版 LoRA Manager 及画廊/插件系统之间的核心接口契约。

---

## 1. WebView2 / Android WebView 双向通信协议

### 重要规范（避坑必读）
在 Windows WebView2 中，对 `async` JS 函数直接调用 `ExecuteScriptAsync(...)` 只会返回序列化后的空 Promise `"{}"`。
**所有涉及异步操作的 JS ↔ 原生交互必须采用 `postMessage` + `reqId` 回调模式：**

#### JS 端发送回原生端
```javascript
// Windows WebView2
window.chrome?.webview?.postMessage(JSON.stringify({
  type: "my_plugin_result",
  reqId: "uuid-1234",
  ok: true,
  data: { /* payload */ }
}));

// Android WebView (已注入 window.ComfyBridge)
window.ComfyBridge?.onPluginMessage?.(JSON.stringify({
  type: "my_plugin_result",
  reqId: "uuid-1234",
  ok: true,
  data: { /* payload */ }
}));
```

#### 已内置核心 Bridge 事件类型
| `type` | 方向 | 说明 |
|---|---|---|
| `open_lora` | Web → Native | 请求切换至原生 LoRA 管理器页签 |
| `open_settings` | Web → Native | 请求切换至设置页签 |
| `batch_queue_result` | Web → Native | `AutoBatch` 触发当前工作流队列运行后的异步结果回传（含 `reqId`、`ok`、`promptId`、`error`） |
| `perf_stats` | Web → Native | 节点图性能加速引擎上报当前 FPS 与节点总数 |

---

## 2. 魔改版 LoRA Manager REST API 契约

对应仓库：[Noctishi/ComfyUI-Lora-Manager-Enhanced](https://github.com/Noctishi/ComfyUI-Lora-Manager-Enhanced)（基于 `willmiao/ComfyUI-Lora-Manager`）。

### 2.1 模型列表与目录树
- `GET /api/lm/loras/list?page=1&page_size=48&sort_by=name:asc&folder=<path>&search=<q>&base_model=<bm>&favorites_only=false`
  - 支持 `sort_by`：`name:asc`、`name:desc`、`date:desc`、`date:asc`、`published:desc`、`published:asc`、`size:desc`、`size:asc`、`usage:desc`、`usage:asc`、`versions_count:desc`、`versions_count:asc`、`random`。
- `GET /api/lm/loras/folders` — 返回全部相对子目录列表。
- `GET /api/lm/loras/base-models` — 返回基础模型统计列表。

### 2.2 触发词分类、备注、预览图与预设组合 API（魔改增强）
- `GET /api/lm/loras/trigger-profiles?file_path=<path>` — 读取指定 LoRA 的触发词分类与预设配置（省略 `file_path` 时返回全局分类列表）。
- `POST /api/lm/loras/trigger-profiles` — 保存触发词分类、备注、预览图绑定及预设组合。
- `POST /api/lm/loras/trigger-previews` — 上传触发词或预设组合预览图（`multipart/form-data` 或 base64），返回可访问的静态预览 URL。

#### `trigger_word_profiles.json` 数据结构示例
```json
{
  "categories": ["角色基础", "服装", "配饰"],
  "profiles": {
    "D:/AI/ComfyUI/models/loras/Illustrious/角色/sample.safetensors": {
      "word_meta": {
        "pink hair, yellow eyes": {
          "category": "角色基础",
          "number": "1",
          "note": "默认常服发型",
          "preview_url": "/api/lm/trigger-previews/tw_xxxx.jpg"
        },
        "black bodysuit, long gloves": {
          "category": "服装",
          "number": "1-1",
          "note": "战斗紧身衣",
          "preview_url": "/api/lm/trigger-previews/tw_yyyy.jpg"
        }
      },
      "presets": [
        {
          "id": "preset_1",
          "name": "套装1",
          "words": ["pink hair, yellow eyes", "black bodysuit, long gloves"],
          "preview_url": "/api/lm/trigger-previews/tw_zzzz.jpg"
        }
      ]
    }
  }
}
```
> **关键规范**：所有作为 `word_meta` 键或 `presets[].words` 元素的触发词字符串必须经过 `.trim()` 标准化处理，防止首尾空格导致前后端匹配漂移。

### 2.3 工作流节点写入 API
- `GET /api/lm/workflow/registry` — 查询当前活跃工作流中的可接收 LoRA / 提示词节点列表。
- `POST /api/lm/update-lora-code` — 向指定节点发送 `<lora:folder/name:strength>`（支持 `mode: "append" | "replace"`）。
- `POST /api/lm/update-prompt-text` — 向指定提示词节点写入触发词组合文本。

---

## 3. 画廊数据源提供者契约（Zero-Cache Gallery Provider）

所有画廊协议必须严格遵循 **零磁盘缓存原则**（预览图和原图均通过 `byte[]` 纯内存流式解码）：

```csharp
// 读取接口
Task<RemoteGalleryListing> ListDirectoryAsync(GallerySourceConfig cfg, string subPath, CancellationToken ct);
Task<byte[]> ReadBytesAsync(GallerySourceConfig cfg, string remotePath, CancellationToken ct);

// 读写权限接口（LocalFolder / SMB / FTP / WebDAV 均已实现）
Task CreateDirectoryAsync(GallerySourceConfig cfg, GallerySourceType source, string currentSubPath, string newFolderName, CancellationToken ct);
Task RenameItemAsync(GallerySourceConfig cfg, GallerySourceType source, string itemPath, bool isFolder, string currentSubPath, string newName, CancellationToken ct);
Task MoveItemAsync(GallerySourceConfig cfg, GallerySourceType source, string itemPath, string leafName, bool isFolder, string targetSubPath, string? absoluteLocalDestDir, CancellationToken ct);
Task DeleteItemAsync(GallerySourceConfig cfg, GallerySourceType source, string itemPath, bool isFolder, CancellationToken ct);
```

---

## 4. 插件市场与工作流缺失节点识别规范

ComfyEverywhere 插件管理器原生兼容 `ComfyUI-Manager` 元数据格式：
- **插件列表 (`custom-node-list.json`)**：
  ```json
  {
    "custom_nodes": [
      {
        "author": "YourName",
        "title": "ComfyUI-MyAwesomePlugin",
        "reference": "https://github.com/YourName/ComfyUI-MyAwesomePlugin",
        "files": ["https://github.com/YourName/ComfyUI-MyAwesomePlugin"],
        "install_type": "git-clone",
        "description": "Concise description of what your plugin does."
      }
    ]
  }
  ```
- **节点映射 (`extension-node-map.json`)**：将仓库 URL 映射到你的 `NODE_CLASS_MAPPINGS` 键列表，即可让 ComfyEverywhere 的「工作流缺失节点」功能自动识别并一键安装你的插件。
- **自定义主题颜色资源键（Windows WPF）**：
  - 背景层级：`BgDeepBrush` / `BgSurfaceBrush` / `BgElevatedBrush` / `BgCardHoverBrush` / `InputBgBrush`
  - 边框与文本：`BorderSubtleBrush` / `TextPrimaryBrush` / `TextSecondaryBrush` / `TextMutedBrush`
  - 强调与状态：`AccentPrimaryBrush` / `AccentSoftBrush` / `AccentCyanBrush` / `SuccessBrush` / `WarningBrush` / `DangerBrush`
