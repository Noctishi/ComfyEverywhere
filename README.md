<p align="center">
  <img src="docs/icon.png" width="128" height="128" alt="ComfyEverywhere Icon" style="border-radius: 28px;" />
</p>

<h1 align="center">ComfyEverywhere</h1>

<p align="center">
  <b>随时随地畅用 ComfyUI · 现代化的 Windows 桌面端 + Android 移动端双端工作台</b><br/>
  本地后端启动器 · 现代化插件管理器 · 原生应用模式 · 魔改 LoRA 管理器一键安装 · 自动化批量生图 · 零缓存多协议画廊
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Windows-WPF%20%2B%20.NET%208-0078D4?logo=windows&logoColor=white" alt="Windows .NET 8"/>
  <img src="https://img.shields.io/badge/Android-8.0%2B%20Compose-3DDC84?logo=android&logoColor=white" alt="Android 8.0+"/>
  <img src="https://img.shields.io/badge/Version-v1.5.0-6352F6" alt="v1.5.0"/>
  <img src="https://img.shields.io/badge/License-MIT-blue" alt="MIT License"/>
</p>

---

## 极速启动

Android 在「设置 → 极速启动」中默认保留工作台。系统回收进程后，重新打开会先向后端核对节点版本。Windows 支持关闭到托盘，恢复时继续使用原工作台。

要启用持久节点缓存，请从 [Releases](../../releases) 下载 `ComfyEverywhere-FastStart-v1.2.0.zip`，解压到后端的 `ComfyUI/custom_nodes/`，确认 `ComfyEverywhere-FastStart/__init__.py` 在该目录下，升级时覆盖旧版并重启后端。无需改动 ComfyUI 核心。

手机通过局域网直连单用户后端时，首次完整加载后按服务器保存节点，后续仅传输变化的节点或核对版本。可在手机上同步或清空当前服务器的手机缓存。Windows 在「设置 → 工作台与性能 → 极速启动」中管理本机缓存。详见 [插件说明](ComfyEverywhere-FastStart/README.md)。

## ✨ 核心特性

### 1. Windows 桌面端专属能力（`windows-client/`）
- **本地 ComfyUI 后端管理器（对标 Comfy Desktop）**：
  - 支持一键 **启动 / 停止 / 重启** 本地 ComfyUI 后端，自动探测运行中的本地或外部端口实例，并在左侧栏实时显示状态圆点。
  - **概览 / 文件夹 / 启动参数 / 终端** 四大面板：支持查看 Git 构建详情与磁盘占用、通过托管配置添加额外模型目录、内置可搜索的 **可视化启动参数面板**（显存、精度、Sage/Flash Attention、预览与缓存，与命令行双向同步）、环境变量编辑器，以及支持 `(venv)` 环境的交互式终端与实时后端日志。
- **现代化插件管理器（Fluent UI）**：
  - **ComfyUI 内核更新**：检查更新、`git pull`、一键安装核心依赖、支持在最近 40 次提交中一键切换/回退版本。
  - **已装插件管理**：并发检查全部更新、勾选批量更新、单插件切换历史版本、启用/禁用（`.disabled`）、安装依赖与卸载。
  - **官方插件市场**：支持本地缓存秒开与在线拉取、GitHub 加速镜像（官方 / `gh-proxy` / `ghfast` / 自定义）、按节点名称搜索、隐藏已安装及自定义 GitHub 链接安装。
  - **工作流缺失节点识别**：导入本地 `.json` 工作流，自动扫描缺失的自定义节点包并支持一键批量安装。
- **复杂节点图性能加速引擎**：内置「极速 / 平衡 / 画质」三档渲染优化与多浏览器打开方式（内置浏览器窗口 / Edge / Chrome / Firefox / Brave / 自定义）。

### 2. 原生 LoRA 管理器 & 一键安装魔改版插件
- **深度联动 LoRA 管理器**：原生构建流畅的瀑布流与多级可折叠目录树，支持 **LoRAs / Checkpoints / Embeddings / Recipes**，记忆排序与浏览滚动位置，支持一键追加/替换发送至指定工作流节点。
- **内置一键安装魔改版 LoRA Manager（Windows 端）**：在「LoRA 管理器」页顶部或未安装提示卡片中点击 **「✨ 安装魔改版」**，即可一键安装基于 [willmiao/ComfyUI-Lora-Manager](https://github.com/willmiao/ComfyUI-Lora-Manager) 增强的 [**ComfyUI-Lora-Manager-Enhanced**](https://github.com/Noctishi/ComfyUI-Lora-Manager-Enhanced)（如已安装原版会自动备份并迁移您的配置与数据），获得：
  - 提示词自定义分类、联动编号（`1-x` / `2-x`）与多选批量分类
  - 触发词备注、预览图与角色预设组合（即时自动保存）
  - 升级版 `[触发词切换]` 节点（悬浮预览图卡片、点击预设支持反选）

### 3. 双端自动化批量生图（`⚡ 批量`）
- 严格遵循 LoRA 管理器的多级目录层级与 13 种排序方式，自动扫描指定目录并批量展开生图队列。
- 支持多种提示词生成模式：**预设优先 / 仅使用角色基础（适配自定义统一服装）/ 仅预设组合 / 仅分类规则**。
- 内置可开关的后处理脚本：单组生成完成后，自动在对应 LoRA 内将预设重命名为 `套装1 / 套装2 / 套装3...` 并将本次成图回填为预设预览图。

### 4. 极致沉浸工作台 & 原生应用构建器
- 完整兼容 ComfyUI 原生应用构建器（App Mode），修复应用视图中重命名节点重启失效问题，支持点击运行自动跳转输出页、任务完成/取消自动跳回编辑页。
- 支持双端 **暗色 / 亮色** 主题切换。

### 5. 零本地缓存多协议画廊（支持完整文件管理）
- 按需独立开关数据源：**ComfyUI 历史 / 本地文件夹（Windows）/ SMB (SMB2/SMB3) / FTP (含 PASV) / WebDAV（兼容 Alist / 群晖 / Nextcloud / PikPak）**。
- **自适应显示器分辨率预览**：大图灯箱严格按屏幕可用视口等比缩放，支持滚轮无级缩放、放大拖拽平移与双击复原。
- **完整画廊文件权限**：支持在画廊内 **新建文件夹、重命名文件/文件夹、单个或批量移动、删除**（支持多选批量管理与右键菜单）。
- 严格零磁盘缓存，所有预览图均由内存流式解码。

### 6. 多级目录式设置中心 & 双端 OTA 在线更新
- **三栏分级目录设置（Windows 端）**：采用自适应三栏分级目录视图（一级分类 → 二级子项 → 三级详情配置），自动填满宽屏余白、间距统一、层级清晰。
- **Windows 安装版 + 双端 OTA 自动升级**：
  - Windows 端以标准安装程序（`ComfyEverywhere-Setup-vX.Y.Z-x64.exe`）发布，支持桌面快捷方式、开始菜单与卸载程序。
  - Windows 与 Android 双端均内置 **OTA 在线检测与一键升级**，启动时自动检测 GitHub Releases 新版本（支持关闭自动检测、手动检查、跳过指定版本，下载完成后软件内直接触发升级安装）。

---

## 🧩 社区插件开发（文档 + AI Agent Skill）
欢迎社区开发者为 ComfyEverywhere 与 ComfyUI 生态开发扩展插件！仓库内置完整的开发文档与 AI Agent Skill：
- **开发指南**：[`docs/plugin-development/README.md`](docs/plugin-development/README.md)
- **API 与通信协议参考**：[`docs/plugin-development/API_REFERENCE.md`](docs/plugin-development/API_REFERENCE.md)
- **起步代码模板**：[`docs/plugin-development/PLUGIN_TEMPLATE.md`](docs/plugin-development/PLUGIN_TEMPLATE.md)
- **AI Agent Skill**：[`skills/comfyeverywhere-plugin-dev/SKILL.md`](skills/comfyeverywhere-plugin-dev/SKILL.md)（可直接导入 Antigravity / Claude Code / Cursor / Codex 辅助开发）

---

## 📦 下载与快速开始

前往本仓库 [**Releases**](../../releases) 页面下载最新 **`v1.5.0`** 双端客户端：
- **Windows 桌面端（安装版）**：下载 `ComfyEverywhere-Setup-v1.5.0-x64.exe`，双击按向导安装即可（后续新版本可在软件内直接 OTA 在线升级；需已安装 [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) 及 WebView2 运行时）。
- **Android 移动端**：下载 `ComfyEverywhere-Android-v1.5.0.apk` 安装至 Android 8.0 及以上设备（后续新版本支持软件内直接 OTA 下载并唤起安装）。

### 搭配魔改版 LoRA 管理器使用
- 桌面端首次进入「LoRA」页，点击右上角 **「✨ 安装魔改版」** 即可自动完成克隆、旧版备份与依赖安装；或手动安装仓库：[`Noctishi/ComfyUI-Lora-Manager-Enhanced`](https://github.com/Noctishi/ComfyUI-Lora-Manager-Enhanced)。

---

## 🛠️ 从源码构建

### Android 客户端（仓库根目录）
- 环境要求：JDK 17 + Android SDK Platform 35 + Gradle 8.10.2
```bash
gradle assembleDebug
```

### Windows 桌面端（`windows-client/`）
- 环境要求：.NET 8 SDK (Windows)
```powershell
dotnet publish windows-client/ComfyEverywhere.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```

---

## 🙏 致谢
- [ComfyUI](https://github.com/comfyanonymous/ComfyUI) & [ComfyUI_frontend](https://github.com/Comfy-Org/ComfyUI_frontend)
- [willmiao/ComfyUI-Lora-Manager](https://github.com/willmiao/ComfyUI-Lora-Manager)（魔改版 [`ComfyUI-Lora-Manager-Enhanced`](https://github.com/Noctishi/ComfyUI-Lora-Manager-Enhanced) 基于此原版 GPL-3.0 开源项目构建）

## 📄 开源协议
本项目（ComfyEverywhere 双端客户端）基于 [MIT License](LICENSE) 开源。
