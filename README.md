<p align="center">
  <img src="docs/icon.png" width="128" height="128" alt="ComfyEverywhere Icon" style="border-radius: 28px;" />
</p>

<h1 align="center">ComfyEverywhere</h1>

<p align="center">
  <b>随时随地畅用 ComfyUI · 现代化的 Android 移动客户端</b><br/>
  局域网 / 公网 URL 直连 · ComfyUI 原生应用构建器深度适配 · 原生 LoRA 管理器联动 · 零本地缓存服务端画廊
</p>

<p align="center">
  <img src="https://img.shields.io/badge/Platform-Android%208.0%2B-3DDC84?logo=android&logoColor=white" alt="Android 8.0+"/>
  <img src="https://img.shields.io/badge/Kotlin-2.0%20%2B%20Jetpack%20Compose-7F52FF?logo=kotlin&logoColor=white" alt="Kotlin Compose"/>
  <img src="https://img.shields.io/badge/Version-v1.0.0-6352F6" alt="v1.0.0"/>
  <img src="https://img.shields.io/badge/License-MIT-blue" alt="MIT License"/>
</p>

---

## ✨ 核心特性

### 1. 极致沉浸的 ComfyUI 工作台 & 原生应用构建器支持
- **完整兼容 ComfyUI 原生应用构建器（App Mode）**：自动同步电脑端保存的 `.app.json` 与工作流列表，支持一键加载并在应用模式 / 节点画布间切换。
- **无顶栏全画幅体验**：工作台页去除冗余顶栏，所有工作台控制项（应用库、视图切换、刷新、全屏沉浸）收纳至右下角「设置」页，最大化手机操作空间。
- **应用视图智能流程跳转（可开关）**：在 ComfyUI 原生应用视图的「编辑与运行」页点击 **运行** 后自动跳转至 **输出** 页；单次任务完成或手动取消后自动切回 **编辑与运行** 页。
- **手机端专属排版优化**：修复桌面端浮动工具栏重叠与溢出、禁止误触双击放大，并针对常见第三方弹窗（如 `zml-image` 标签化提示词）做了移动端自适应排版。

### 2. 专为手机重做的原生 LoRA 管理器（深度联动 `ComfyUI-Lora-Manager`）
- **告别网页端窄屏挤压**：直接对接 [willmiao/ComfyUI-Lora-Manager](https://github.com/willmiao/ComfyUI-Lora-Manager) 后端 REST API，用 Jetpack Compose 全新构建流畅的双列瀑布流界面，支持 **LoRAs / 模型 (Checkpoints) / 词嵌入 (Embeddings)**，并保留一键切换至移动端修复版原网页（支持 Recipes、下载管理与插件完整设置）。
- **多级可折叠目录树**：完整还原电脑端多级子目录结构，支持逐层独立展开/收起，并在开关抽屉及切换标签页后精确记住展开状态与列表滚动位置。
- **实时联动发送至工作流**：工作台与 LoRA 管理器双端保活，支持卡片一键直发、详情页调节 Model / CLIP 权重、触发词复制/注入提示词节点、多目标节点选择，以及追加/替换模式，发送成功后以轻量侧边气泡提示。
- **持久记忆筛选偏好**：排序方式（最新添加 / 名称正序·倒序 / 最常使用）重启 APP 自动保留。

### 3. 零本地缓存的服务端画廊（支持 ComfyUI 历史 / SMB / FTP / WebDAV）
- **按需开关数据源**：在「数据源」面板中独立控制每种画廊源的启停，只显示你需要使用的来源，界面干净清爽。
- **严格零磁盘缓存**：所有生图作品仅保留在服务端，手机端不自动保存也不产生磁盘缓存文件，预览图全程内存流式解码。
- **多协议远程直连**：支持直接读取 **ComfyUI `/history`**（查看原图与 Prompt / 模型 / LoRA / 采样器参数），也支持通过 **SMB (SMB2/SMB3)**、**FTP (含被动模式 PASV)** 或 **WebDAV (兼容 Alist / 群晖 NAS / Nextcloud / rclone)** 直连服务端指定出图目录并浏览多级子文件夹。

### 4. 局域网与公网穿透全场景连接
- 支持局域网 HTTP 明文（如 `http://192.168.x.x:8188`）与公网 HTTPS / FRP / Cloudflare Tunnel / Tailscale。
- 支持多服务器配置管理、连通性延迟与显卡型号检测、Basic Auth / Bearer Token / 自定义请求头及自签名证书。
- 支持生图完成系统通知提醒、**暗色 / 亮色** 主题切换，以及「高级选项」次级菜单收纳移动端缩放与触控微调。

---

## 📱 快速开始

### 1. 安装 APK
前往本仓库 [Releases](../../releases) 页面下载最新 `ComfyEverywhere-v1.1.0.apk` 安装到 Android 8.0 及以上手机。

### 2. 电脑端 ComfyUI 准备
- **局域网访问**：启动 ComfyUI 时确保包含 `--listen 0.0.0.0` 参数，并在 Windows 防火墙放行 `8188` 端口。
- **公网访问**：通过 FRP、Cloudflare Tunnel 或 Tailscale 映射本地 `8188` 端口即可。
- **LoRA 管理器联动**：在电脑端安装 [ComfyUI-Lora-Manager](https://github.com/willmiao/ComfyUI-Lora-Manager) 插件，工作流中放置 `Lora Loader (LoraManager)` 或 `Lora Stacker (LoraManager)` 等兼容节点即可实现手机一键发送。

### 3. （可选）按需开启 SMB / FTP / WebDAV 远程画廊
- **SMB**：共享电脑上的 ComfyUI `output` 目录，在 APP「画廊 → 数据源」中开启 SMB 开关并填写主机 IP、端口（局域网默认 `445`，FRP 则填映射端口）、共享名与账号密码即可。
- **FTP**：可使用任意 FTP 服务端或仓库自带的轻量只读脚本 [`scripts/comfy_ftp_server.example.py`](scripts/comfy_ftp_server.example.py)（基于 `pyftpdlib`，支持 UTF-8 中文目录与 FRP 被动模式）。
- **WebDAV**：开启 WebDAV 开关后填写 WebDAV 服务地址（如 Alist / 群晖 NAS / Nextcloud）、子目录、账号密码及自签名证书选项即可直连浏览。

---

## 🛠️ 从源码构建

### 环境要求
- JDK 17
- Android SDK Platform 35 & Build-Tools 35.0.0
- Gradle 8.10.2（或使用 Android Studio 直接打开项目）

### 命令行编译
```bash
# 1. 创建 local.properties 指向你的 Android SDK 路径
# sdk.dir=/path/to/Android/Sdk

# 2. 编译 Debug APK
gradle assembleDebug
```
构建产物位于 `app/build/outputs/apk/debug/app-debug.apk`。仓库同时内置了 `.github/workflows/build-apk.yml`，推送到 GitHub 后可通过 GitHub Actions 自动打包 APK。

---

## 🧱 技术栈
- **UI**：Kotlin 2.0 + Jetpack Compose (Material 3)
- **网络与实时状态**：OkHttp 4 (HTTP + WebSocket) + Kotlinx Serialization + Coroutines / StateFlow
- **远程文件协议**：`smbj` (SMB2/SMB3) + Apache `commons-net` (FTP)
- **图像渲染**：Coil 2（自定义 SMB/FTP 内存 Fetcher，全局禁用磁盘缓存）

---

## 🙏 致谢
- [ComfyUI](https://github.com/comfyanonymous/ComfyUI) & [ComfyUI_frontend](https://github.com/Comfy-Org/ComfyUI_frontend)
- [ComfyUI-Lora-Manager](https://github.com/willmiao/ComfyUI-Lora-Manager)

## 📄 开源协议
本项目基于 [MIT License](LICENSE) 开源。
