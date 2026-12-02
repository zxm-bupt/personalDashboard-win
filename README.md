# 个人工作台 · Windows

个人工作台的 Windows 原生版本：C# / WPF / .NET 10，界面使用 [WPF-UI](https://github.com/lepoco/wpfui)（Fluent Design），
按照 Windows 11 的原生观感设计。macOS 版是另一个项目（Tauri + React），两者可以通过同一个同步服务器共享数据。

## 功能

- **任务**：标题、描述、DDL、四级重要程度、关联资源（网页 / 文件 / 应用），完成、进行中、待办三种状态
- **打卡**：上班 / 下班打卡、今日工作时长、补卡与订正历史记录、时间重叠检测、本月统计、导出打卡记录（CSV，可选月份）
- **番茄钟**：专注 / 短休息 / 长休息，时长可配置；到点弹应用内提醒，窗口在后台时发 Windows 系统通知（带「开始休息 / 开始专注」按钮）
- **系统托盘**：左键打开窗口，右键菜单查看番茄钟倒计时、上下班打卡、退出；关闭窗口只是隐藏，计时继续
- **多设备同步**：通过自己的 HTTPS 服务器和 macOS 版互通；冲突按记录级「最后写入者胜出」处理
- **本地存储**：SQLite，位于 `%LOCALAPPDATA%\PersonalWorkbench\workbench.sqlite3`

## 环境要求

- 运行：Windows 10 1809+ / Windows 11（x64 或 arm64）
- 开发：.NET 10 SDK
- 其他平台可以 `dotnet build` 做编译检查（`EnableWindowsTargeting`），但无法运行 WPF

## 开发

```bash
dotnet build PersonalWorkbench.slnx
dotnet test  PersonalWorkbench.slnx     # Core 的单元测试（协议、合并、统计、番茄钟状态机）
dotnet run --project src/PersonalWorkbench.App
```

## 打包

```bash
dotnet publish src/PersonalWorkbench.App/PersonalWorkbench.App.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none \
  -o dist/win-x64
```

arm64 把 `-r` 换成 `win-arm64`。产物是单个 `PersonalWorkbench.exe`，目标机器不需要安装 .NET。
（SQLite 的原生库需要 `IncludeNativeLibrariesForSelfExtract` 才能打进单文件。）

版本号只在 `Directory.Build.props` 里维护，和 macOS 版保持同一个版本号（当前 0.9.0）。**发布不用手动打 tag**：升版本号后推送到 `main`，CI 构建测试通过就自动打 `v<版本>` tag 并发布 `personal-workbench_<版本>_windows-<架构>.zip`；版本号没变则只构建测试，版本号倒退会直接失败。

## 同步

在「设置 → 多设备同步」里填三项：

1. **服务器地址**：`https://<公网IP>:8443`
2. **令牌**：服务器部署时生成（至少 32 个字符），本机用 Windows DPAPI 加密后存进 SQLite，只有当前 Windows 用户能解密
3. **CA 证书**：服务器 `server/certs/ca.crt` 的全部内容。客户端只信任这张 CA，系统根证书一概不用

协议与 macOS 版完全一致（对应 macOS 仓库的 `server/src/protocol.ts`），所以两边可以同步同一份数据。

## 目录结构

```
src/PersonalWorkbench.Core/   平台无关：数据模型、SQLite、统计规则、番茄钟状态机、同步（协议 / 合并 / 引擎）
src/PersonalWorkbench.App/    WPF 界面：视图模型、页面、对话框、托盘、通知、DPAPI
tests/PersonalWorkbench.Core.Tests/   Core 的测试（在 Linux / macOS 上也能跑）
tools/gen-icon.py             生成 icon.ico（蓝→靛蓝圆角方块 + 白色对勾，16–256 共 10 个尺寸；需要 Pillow）
```

## 与 macOS 版的关系

- 数据记录（任务、专注记录、打卡）的 JSON 字段名、ISO 时间格式、冲突比较规则必须两边一致；修改
  `Core/Sync/Protocol.cs` 时也要同步修改 macOS 仓库的 `server/src/protocol.ts`。
- 业务规则（补卡、重叠检测、未打下班卡不计入月度统计等）和 macOS 版刻意保持一致，具体见 `CLAUDE.md`。
