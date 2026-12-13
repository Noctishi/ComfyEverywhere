# ComfyEverywhere 插件起步模板

以下提供三套可直接复制修改的最小可运行模板，覆盖 ComfyUI 插件、Windows 客户端功能页扩展及画廊协议扩展。

---

## 模板 A：兼容 ComfyEverywhere 的 ComfyUI 节点与前端扩展

### 目录结构
```text
ComfyUI-MyEverywhereNode/
├── __init__.py
├── nodes.py
├── requirements.txt
└── web/
    └── my_everywhere_ext.js
```

### `__init__.py`
```python
from .nodes import NODE_CLASS_MAPPINGS, NODE_DISPLAY_NAME_MAPPINGS

WEB_DIRECTORY = "./web"
__all__ = ["NODE_CLASS_MAPPINGS", "NODE_DISPLAY_NAME_MAPPINGS", "WEB_DIRECTORY"]
```

### `nodes.py`
```python
class MyPromptPresetNode:
    @classmethod
    def INPUT_TYPES(cls):
        return {
            "required": {
                "base_prompt": ("STRING", {"multiline": True, "default": ""}),
                "style_tag": (["anime", "cinematic", "watercolor"], {"default": "anime"}),
            }
        }

    RETURN_TYPES = ("STRING",)
    RETURN_NAMES = ("prompt",)
    FUNCTION = "compose"
    CATEGORY = "ComfyEverywhere/Prompt"

    def compose(self, base_prompt: str, style_tag: str):
        clean = base_prompt.strip()
        return (f"{clean}, {style_tag}" if clean else style_tag,)


NODE_CLASS_MAPPINGS = {
    "CE_MyPromptPresetNode": MyPromptPresetNode,
}

NODE_DISPLAY_NAME_MAPPINGS = {
    "CE_MyPromptPresetNode": "My Prompt Preset (ComfyEverywhere)",
}
```

### `web/my_everywhere_ext.js`（适配移动端与性能模式）
```javascript
import { app } from "../../scripts/app.js";

app.registerExtension({
  name: "ComfyEverywhere.MyPromptPreset",
  async beforeRegisterNodeDef(nodeType, nodeData) {
    if (nodeData.name !== "CE_MyPromptPresetNode") return;
    const origCreated = nodeType.prototype.onNodeCreated;
    nodeType.prototype.onNodeCreated = function () {
      const r = origCreated?.apply(this, arguments);
      // 保持轻量，不在 onDrawForeground 中执行重型 DOM 操作或阴影模糊
      return r;
    };
  },
});
```

---

## 模板 B：ComfyEverywhere Windows 客户端新增功能页签

### 1. 注册页签枚举（`windows-client/Models/AppModels.cs`）
```csharp
public enum AppTab
{
    Backend,
    Workspace,
    LoraManager,
    AutoBatch,
    Plugins,
    Gallery,
    MyCustomPlugin, // <-- 新增页签
    Settings
}
```

### 2. 创建自适应暗/亮主题的视图（`windows-client/Views/MyCustomPluginView.xaml`）
```xml
<UserControl x:Class="ComfyEverywhere.Views.MyCustomPluginView"
             xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             Background="{DynamicResource BgDeepBrush}">
    <Grid Margin="24">
        <Border Background="{DynamicResource BgSurfaceBrush}"
                BorderBrush="{DynamicResource BorderSubtleBrush}"
                BorderThickness="1" CornerRadius="14" Padding="20">
            <StackPanel>
                <TextBlock Text="我的社区扩展面板" FontSize="18" FontWeight="Bold"
                           Foreground="{DynamicResource TextPrimaryBrush}" />
                <TextBlock Text="所有颜色均使用 DynamicResource，自动兼容暗色与亮色主题。"
                           FontSize="12.5" Foreground="{DynamicResource TextSecondaryBrush}"
                           Margin="0,6,0,16" />
                <Button Content="执行操作" Style="{StaticResource PrimaryButtonStyle}"
                        HorizontalAlignment="Left" Click="RunAction_Click" />
            </StackPanel>
        </Border>
    </Grid>
</UserControl>
```

### 3. 在 `MainWindow.xaml` 与 `MainWindow.xaml.cs` 中挂载
- 在左侧栏 `StackPanel` 添加对应的 `RailNavButtonStyle` 按钮（`Tag="MyCustomPlugin"`）。
- 在 `MainWindow` 构造函数中实例化并加入 `ContentHost.Children`，在 `SelectTab(AppTab tab)` 中切换其 `Visibility`，并转发 `ShowBubbleRequested` 事件即可。

---

## 模板 C：提交与发布检查清单
1. 确认未包含任何个人路径、API Token、`settings.json`、`__pycache__` 或本地预览缓存图片。
2. 暗色模式与亮色模式下文字对比度、边框与按钮状态均清晰正常。
3. Windows 端请确保 `dotnet publish -c Release -r win-x64` 0 错误 0 警告；Android 端确保 `gradle assembleDebug` 编译通过。
4. 在你的插件 README 中注明适用的 ComfyEverywhere 版本与安装命令（或提供一键 GitHub 链接供插件管理器直接安装）。
