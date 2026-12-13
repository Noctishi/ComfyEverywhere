# ComfyEverywhere 社区插件开发指南

欢迎为 **ComfyEverywhere** 与 **ComfyUI** 生态构建插件与扩展！本文档与配套的 AI Agent Skill（[`skills/comfyeverywhere-plugin-dev/SKILL.md`](../../skills/comfyeverywhere-plugin-dev/SKILL.md)）旨在帮助社区开发者快速理解 ComfyEverywhere 的双端架构、通信协议与扩展规范。

---

## 🧭 整体架构一览

```mermaid
flowchart LR
    subgraph Client["ComfyEverywhere 客户端（Windows WPF / Android Compose）"]
        WS["工作台 Workspace<br/>(WebView2 / Android WebView + JS Bridge)"]
        LM["原生 LoRA 管理器<br/>(REST API + 魔改版一键安装)"]
        AB["自动化批量生图 AutoBatch<br/>(目录遍历 + 预设回填脚本)"]
        GL["零缓存多协议画廊 Gallery<br/>(Local / SMB / FTP / WebDAV)"]
        BK["本地后端 & 插件管理器<br/>(Windows 专属)"]
    end

    subgraph Server["ComfyUI 服务端"]
        API["ComfyUI HTTP & WS API<br/>(/prompt, /history, /object_info, /system_stats)"]
        FE["ComfyUI Frontend / App Mode<br/>(LiteGraph + 自定义前端扩展)"]
        LMP["ComfyUI-Lora-Manager-Enhanced<br/>(/api/lm/* 扩展路由)"]
        CN["社区自定义节点插件<br/>(custom_nodes/*)"]
    end

    WS <-->|"HTTP + WebSocket + JS Bridge"| FE
    LM <-->|"REST JSON"| LMP
    AB <-->|"REST + WebView postMessage"| LMP
    AB <-->|"Queue / History"| API
    GL <-->|"SMB / FTP / WebDAV / Local"| Server
    BK <-->|"Process / Git / Pip"| CN
```

---

## 🧩 支持的三类社区扩展方式

### 1. ComfyUI 自定义节点与前端扩展（最推荐，双端通用）
你编写的标准 ComfyUI 插件可以直接被 **ComfyEverywhere 插件管理器** 一键安装、更新、切换版本，并被 **工作流缺失节点扫描器** 自动识别。
要让你的节点在 ComfyEverywhere（桌面端 + 移动端 + 性能加速模式 + 原生应用视图）获得最佳体验，请遵循：
- **标准目录与元数据**：根目录提供 `__init__.py`、`requirements.txt`（如有 Python 依赖）与 `web/`（前端 JS 扩展）。
- **兼容性能加速引擎**：在节点绘制 `onDrawForeground` 中避免每帧创建重型离屏 Canvas 或阴影模糊；尽量使用标准 LiteGraph widget，以便在「极速模式」拖拽时正常隐藏与恢复 DOM 控件。
- **兼容原生应用模式（App Mode）**：使用标准输入槽位与 widget 名称，避免硬编码全局 DOM 坐标；移动端弹窗宽度请使用 `max-width: min(94vw, 680px)` 防止手机窄屏溢出。
- **联动 LoRA 管理器（可选）**：若你的节点需要接收来自 ComfyEverywhere LoRA 管理器的 `<lora:...>` 或提示词文本，请参考 [`API_REFERENCE.md`](API_REFERENCE.md) 中的节点注册契约。

### 2. ComfyEverywhere Windows 桌面端模块扩展（`windows-client/`）
桌面端基于 **.NET 8 + WPF + WebView2**，采用清晰的 `Models / Services / Views / Helpers` 分层：
- **新增左侧功能页签**：在 `Models/AppModels.cs` 的 `AppTab` 注册枚举，创建 `Views/<YourFeature>View.xaml(.cs)`，并在 `MainWindow.xaml(.cs)` 中挂载（保持 `Visibility` 切换以保活状态与滚动位置）。
- **新增画廊数据源协议**：在 `Models/AppModels.cs` 扩展 `GallerySourceType` 与 `GallerySourceConfig`，在 `Services/RemoteGalleryService.cs` 实现列表、内存字节流读取与 CRUD（新建文件夹/重命名/移动/删除），并在 `Views/SettingsView` 的「画廊数据源」二级目录下新增配置项。
- **新增 WebView2 增强脚本**：在 `Services/WebViewScripts.cs` 中注册注入脚本，使用 `window.chrome.webview.postMessage(...)` 与 C# 进行异步双向通信（不要直接依赖 `ExecuteScriptAsync` 返回 `Promise`）。
- **统一主题系统**：所有颜色必须使用 `{DynamicResource ...}`（如 `BgDeepBrush`、`BgSurfaceBrush`、`BgElevatedBrush`、`BorderSubtleBrush`、`TextPrimaryBrush`、`AccentPrimaryBrush`），自动适配暗色/亮色主题切换。

### 3. ComfyEverywhere Android 移动端模块扩展（根目录 `app/`）
移动端基于 **Kotlin 2.0 + Jetpack Compose (Material 3) + OkHttp 4**：
- 在 `app/src/main/java/com/comfyflow/app/data/` 添加可序列化模型（`@Serializable`）。
- 在 `network/` 添加对应的异步 `suspend` API 方法（复用 `ComfyApiClient` 的认证头与自签名 SSL 配置）。
- 在 `ui/screens/` 新增 Compose 屏幕，并在 `MainViewModel.kt` 暴露 `StateFlow` 状态。

---

## 🤖 使用 AI Agent Skill 极速开发插件

本仓库内置了遵循通用 Agent Skills 规范的开发技能文件：
- **Skill 路径**：[`skills/comfyeverywhere-plugin-dev/SKILL.md`](../../skills/comfyeverywhere-plugin-dev/SKILL.md)

### 如何在你的 AI 编程助手中启用
1. **Antigravity / Codex / Cursor / Claude Code**：将本仓库的 `skills/comfyeverywhere-plugin-dev` 文件夹复制到你的全局或项目 `.agents/skills/`（或 `.claude/skills/`）目录中。
2. 直接告诉 AI 你的需求，例如：
   > “使用 `comfyeverywhere-plugin-dev` skill，帮我开发一个支持 ComfyEverywhere 原生应用模式和手机端自适应的 Prompt 收藏夹节点插件。”
   > “使用 `comfyeverywhere-plugin-dev` skill，帮我给 ComfyEverywhere Windows 端新增一个 S3/R2 零缓存画廊数据源。”

AI 将自动读取架构规范、API 契约、常见避坑点以及编译校验命令，一次性产出符合项目风格的高质量代码。

---

## 📚 进阶文档
- **[API 与通信协议参考 (`API_REFERENCE.md`)](API_REFERENCE.md)** — WebView Bridge 消息协议、魔改 LoRA Manager REST API、画廊 CRUD 接口、插件市场 JSON 规范
- **[插件起步代码模板 (`PLUGIN_TEMPLATE.md`)](PLUGIN_TEMPLATE.md)** — ComfyUI 节点模板、Windows 端视图/服务扩展模板、画廊协议扩展模板
- **[AI Agent Skill (`SKILL.md`)](../../skills/comfyeverywhere-plugin-dev/SKILL.md)** — 供 AI 编程代理直接加载的完整技能指令
