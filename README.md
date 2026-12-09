# OurNotesPlayer

OurNotesPlayer 是面向《BanG Dream! Our Notes》国际服的 Windows 谱面演奏器。支持按曲下载、安全预演、MuMu 首音同步和手动倒计时。本仓库提供源码，运行所需的第三方组件由使用者按下文配置。

## 环境要求

- **构建与预演**需要 Windows 10/11 x64 和 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。安全预演无需连接设备。
- **连接演奏**需要 MuMu 12 与可连接的 ADB。自动同步要求 **1920×1080 横屏**，建议稳定在 **60 FPS 或以上**。在游戏内将**节奏图示速度设为 5.00**。当前目标为国际服包名 `com.bilibili.sirius.official`。
- **曲库与谱面**通过 [Moenotes](https://bdon.moe/zh-tw/tools/chart-data) 刷新和下载。已下载的谱面可重复使用。

## 配置触控与同步

以下路径相对于仓库根目录。先放好资源，再构建或运行，项目会将它们复制到输出目录。

1. **ADB**。下载 [Android SDK Platform-Tools（Windows）](https://developer.android.com/tools/releases/platform-tools)，将 `adb.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll` 放到 `resources/adb/`。
2. **自动开局**。安装 [Python 3.11 或以上的 Windows x64 版本](https://www.python.org/downloads/windows/)。从 [OurNotes-Auto v0.1.3](https://github.com/ChissaQAQ/OurNotes-Auto/releases/tag/v0.1.3) 源码中取出 `ournotes_auto` 包目录，放到 `resources/reference-core/ournotes_auto/`，与本仓库的 `worker.py` 同级。使用同一个 Python 安装依赖并启动本应用。

   ```powershell
   $env:OURNOTES_PYTHON = 'C:\Path\To\Python\python.exe'
   & $env:OURNOTES_PYTHON -m pip install numpy opencv-python-headless PyYAML
   ```

   应用依次查找 `OURNOTES_PYTHON`、本地 `resources/reference-core/python/python.exe` 和 `PATH` 中的 `python`。自动模式可用 MuMu IPC 触控，也可选装 [MaaFramework](https://github.com/MaaXYZ/MaaFramework) 的 Python 包 `MaaFw`，使用其 `MaaAgentBinary` 提供的 minitouch。
3. **手动实机触控**。将与模拟器 ABI 对应的 [minitouch](https://github.com/DeviceFarmer/minitouch) 可执行文件放到 `resources/assets/minitouch/<ABI>/minitouch`，例如 `resources/assets/minitouch/x86_64/minitouch`。连接预检也使用该文件。

## 构建与运行

```powershell
dotnet build OurNotesPlayer.sln -c Release
dotnet run --project tests/OurNotesPlayer.SelfTest/OurNotesPlayer.SelfTest.csproj -c Release
dotnet run --project src/OurNotesPlayer.App/OurNotesPlayer.App.csproj -c Release
```

## 第一次演奏

1. 点击「刷新曲目列表」，选好歌曲和难度，再点「下载选中谱面」。点「检查谱面」后，可保持「安全预演」开启验证演奏计划。
2. 启动 MuMu 和游戏，在应用里点击「连接 MuMu」，确认设备与分辨率。在游戏内选好同一首歌和难度。
3. 关闭安全预演。自动模式保持「自动识别开局」开启，点「等待开局并演奏」，看到「参考核心已就绪」后在游戏里开始歌曲。手动模式关闭「自动识别开局」，用「手动倒计时」对齐开局。
4. 整体偏早时增加相应校准值，偏晚时减小。自动模式调「轨迹校准」，手动模式调「总偏移」，单位为毫秒。点击「停止」可中断当前演奏。

连接或同步异常时，可查看 `%LOCALAPPDATA%\OurNotesPlayer-OpenSource\latest.log`。启动日志和设置也在同一目录。

## 许可

本仓库原创代码采用 [MIT License](LICENSE)。自动演奏所用的 OurNotes-Auto 由 ChissaQAQ 开发，按 AGPL-3.0-only 开源，另有署名及修改标记条款。 [上游源码和条款](https://github.com/ChissaQAQ/OurNotes-Auto/blob/v0.1.3/TERMS_OF_SERVICE.md)

游戏谱面与素材的权利归原权利人。仓库公开范围为源码，不附旧 Standalone 包、游戏资源、加密谱面导入器、旧兼容核心和第三方运行时。 [Moenotes 版权说明](https://bdon.moe/zh-tw/licenses)

自动输入可能受游戏服务条款限制。请用于授权的测试环境。
