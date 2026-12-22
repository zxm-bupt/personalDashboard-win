# CLAUDE.md

本文件给在这个仓库里工作的 Claude Code 提供指引。

## 项目

个人工作台的 Windows 原生版本：C# / WPF / .NET 10，UI 用 WPF-UI（Fluent Design，Mica 背景）。
macOS 版是**另一个仓库**（SwiftUI 原生应用，macOS 15+），两边的数据通过用户自己的同步服务器互通。
界面文字、注释、README 一律用中文。

## 命令

```bash
dotnet build PersonalWorkbench.slnx
dotnet test  PersonalWorkbench.slnx                  # 73 个测试，Linux / macOS 上也能跑
dotnet run --project src/PersonalWorkbench.App       # 只能在 Windows 上运行
dotnet format PersonalWorkbench.slnx --verify-no-changes
```

验证 = `dotnet build`（警告即错误）+ `dotnet test`。WPF 部分只能在 Linux 上做**编译**检查
（`EnableWindowsTargeting`），托盘、系统通知、Mica、DPAPI 这些运行时行为必须在 Windows 上验证。

发布：

```bash
dotnet publish src/PersonalWorkbench.App/PersonalWorkbench.App.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none -o dist/win-x64
```

必须带 `IncludeNativeLibrariesForSelfExtract`，否则 SQLite 的 `e_sqlite3.dll` 不会进单文件。

## 架构

### Core 与 App 的分工

`src/PersonalWorkbench.Core` 是平台无关的全部业务逻辑，测试只覆盖它；`src/PersonalWorkbench.App`
只放 WPF 相关代码（视图模型、页面、对话框、托盘、通知、DPAPI）。Core 里不要引用任何 WPF 类型。

Core 的目录：

- `Models/Records.cs` — 记录模型，JSON 字段名和 macOS 版 `src/types.ts` 一一对应
- `Time/Iso.cs`、`Time/Format.cs` — ISO 时间和中文时间/时长文字（措辞和 macOS 版一致）
- `Domain/` — `WorkbenchService`（所有修改操作）、`RecordOps`（墓碑、实时视图）、`Summaries`（统计规则）
- `Storage/SqliteRepository.cs` — SQLite，`records(kind, id, data)` 一个表，`data` 是整条记录的 JSON
- `Pomodoro/PomodoroTimer.cs` — 番茄钟状态机，由 App 的 250ms 定时器驱动 `Tick()`
- `Sync/` — 协议、合并、同步引擎、HTTPS 传输、配置

### 数据不变量

- **删除只打墓碑**（`deletedAt`），从不物理删除；否则另一台设备的旧数据下次同步会把记录带回来。
- **每次修改都要盖 `updatedAt`**：用 `RecordOps.UpdateLive`（只改未删除的记录，自动盖时间）。
  两者漏一个，冲突解决就会静默出错。
- 界面用 `WorkbenchState` 的实时视图（`RecordOps.LiveView`），同步和落盘用完整状态（含墓碑）。
- SQLite 保存是增量 upsert（`StoreChanges` 只包含引用变化的记录和变化的设置），一个事务。
  `WorkbenchService.Apply` 是唯一入口。

### 打卡有两条刻意不同的规则

- **实时视角**（仪表盘、时间页、托盘）用 `Summaries.SummarizeCheckins`：没打下班卡的这一段按“现在”
  实时累加，并且会把前一天开始、还没关闭的那段折进来。
- **回顾统计**（本月统计、历史列表）用 `Summaries.SummarizeCompleted`：没有 `clockOutAt` 的记录整条不算。
  否则忘记下班的那一段会一直按“现在”累加，月度总时长每天变大。
- 不要对历史打卡直接调 `Summaries.DurationSeconds(c.ClockInAt, c.ClockOutAt)`：`ClockOutAt` 可能是
  `null`，`DurationSeconds` 会静默退化成 `Date.Now`，这正是上面那个 bug。

### 补卡（`AddCheckin` / `UpdateCheckin`）

- `AddCheckin` **不结束**当前进行中的打卡（那是写过去，不是开始现在），并写 `note: "补卡"` 供历史行标记。
- `date` 永远由 `clockInAt` 用 `DateKeys.Of` 重新推导，编辑时间可能换日。
- `CheckinDialogViewModel` 在提交前校验：`HH:mm` 解析、下班不晚于上班时视为跨夜（`Iso.AddDays`）、
  不能填未来、和已有打卡重叠（首尾相接允许，没下班的那条视为延伸到无穷远）。保存按钮只在合法时可点。

### 打卡导出（CSV）

`Core/Domain/CheckinExport.cs` ↔ macOS 版 `src/data/checkinExport.ts`，**输出逐字节一致**：UTF-8 带 BOM、CRLF、
列“日期, 上班时间, 下班时间, 时长（小时）, 补卡, 时间重叠, 备注”，时间是本地 `yyyy-MM-dd HH:mm`，
没打下班卡的时长记 0 并备注“未下班”（和本月统计同一规则），重叠按全部记录判断，最后一行合计。
两边测试用同一组数据和同一份期望字符串（含 0.125 小时的舍入中间值），改格式必须两边一起改。
时间页“打卡历史”标题右侧选**年份 + 月份**（“全部年份” / “全年”），**同一个范围既筛选历史列表也决定导出内容**（`CheckinExport.Period/Filter`，period = null / "yyyy" / "yyyy-MM"）；`SaveFileDialog` 选位置；CSV 开头已有 BOM 字符，写文件用不带 BOM 的编码。

### 同步（和 macOS 版共用一个服务器）

- **协议镜像**：`Core/Sync/Protocol.cs` ↔ macOS 仓库的 `server/src/protocol.ts`。改规则必须两边同时改，
  包括规范 JSON（键序、JS 字符串转义、数字格式）和逐条比较。
- **冲突**：记录级 last-writer-wins，比较 `updatedAt`，相同时间用规范 JSON 内容做决胜（tie-break），
  保证所有客户端选出同一个赢家。两台设备同时改一条任务的不同字段会丢一个编辑（单人使用可以接受）。
- **“改了什么”用服务器的 `seq` 游标判断，不用设备时钟**；时钟只用于冲突。
- **推送水位线**：`sync.pushedUntil` = 上次成功同步的开始时刻，带 60 秒重叠；服务器忽略不更新的写入，重推无害。
- **`serverId` 变化**（服务器数据被重建）时从零重新同步。
- **批量删除保护**：一次同步要删超过 20 条本机可见记录时先问用户；拒绝则不写入、游标不动、暂停自动同步，
  直到手动同步。
- **不写半份脏数据**：响应里任何一条记录解析失败，整批拒绝。
- 自动同步（和 macOS 版 `useSync.ts` 相同的时机）：启动时一次、每 60 秒一次、窗口激活时一次（10 秒内同步过则跳过）、本地记录列表变化 5 秒后一次。前三个负责拉取别的设备的改动，不能删。
  本地变化的触发只监听 `tasks` / `timeEntries` / `checkins` 的引用变化，
  否则同步时间戳的更新会触发下一次同步，形成 5 秒循环。

### 同步令牌

`DpapiTokenProtector` 用 Windows DPAPI（`CurrentUser` 范围）加密令牌后存进 `settings` 表。
只有当前 Windows 用户能解密；换用户或重装系统后解不开，当作没有令牌处理（`SyncSettings.Token` 返回 null）。

### 界面

- `NavigationView` 用 `Activator` 创建页面，**页面构造函数必须无参**；服务统一从
  `App.Current.Services` 取。每次导航都会重建页面，所以页面里不要放必须跨导航存活的状态——
  番茄钟状态在 `PomodoroViewModel`（App 级单例），不在 `TimePage` 里。
- **设计令牌都在 `App.xaml`**：字体（Segoe UI → 微软雅黑 UI）、页面边距 `PageMargin`(32,24)、
  最大宽度 `PageMaxWidth`/`FormMaxWidth`、文字样式（`PageTitleText`、`SectionTitleText`、`CardTitleText`、
  `CaptionText`、`HintText`、`MetricText`、`HeroNumberText`…，都基于 WPF-UI 字阶 12/14/20/28/40）、
  卡片（`SectionCard`、`ListCard` + `ListRow`）、`IconButton`(32×32)、`ChipButton`。页面里不要再写裸字号和随手的边距。
- **页面布局固定写法**：`ScrollViewer` → `Grid Margin=PageMargin`（第一列 `Width="*" MaxWidth=…`，第二列 `Auto`）
  → 内容。**不要**用 `StackPanel HorizontalAlignment="Left" MaxWidth=…` 包内容：里面的 `*` 列会退化成按内容
  定宽，几张卡片宽窄不一（第一版界面的错位就是这个）。`ScrollViewer.Padding` 在 WPF-UI 模板里不可靠，边距放内层。
- **等宽并排**用 `Grid` 的 `* / Gap / *` 列；**列表行**里会变长的列用 `SharedSizeGroup`（外层 `Grid.IsSharedSizeScope`），
  否则每行的时长、按钮位置对不齐。
- **单行输入统一 32 高**（`App.xaml` 里 `ui:TextBox`、`ui:PasswordBox`、`ComboBox`、`DatePicker` 的隐式样式），
  和按钮一样高；多行输入框自己设 `Height` 并把 `VerticalContentAlignment` 设回 `Top`。
- **页面滚动**：WPF-UI 的 `NavigationViewContentPresenter` 会按页面的 `ScrollViewer.CanContentScroll` 决定要不要在页面外再包一层 `DynamicScrollViewer`。我们的页面自带 `ScrollViewer`，所以每个 `Page` 必须写 `ScrollViewer.CanContentScroll="False"` 关掉外层；否则内层拿到无限高度、不出滚动条，滚轮又被内层吞掉，页面滚不动（0.8.2 的问题）。
- **页面文字颜色**：`NavigationView` 用 `Frame` 承载页面，`Frame` 会切断属性继承，页面拿不到窗口的前景色、默认是黑色（深色模式下看不见）。每个 `Page` 都要写 `Foreground="{DynamicResource TextFillColorPrimaryBrush}"`。
- **覆盖 WPF-UI 的隐式样式**要 `BasedOn` 它的具名样式（`DefaultUiTextBoxStyle`、`DefaultUiPasswordBoxStyle`、`DefaultComboBoxStyle`、`DefaultDatePickerStyle`），**不要**写 `{StaticResource {x:Type ComboBox}}`：键和自己相同，查找会落到系统经典样式，控件变成白底旧样式且不跟随深色模式。带自己 `x:Key` 的样式用 `{x:Type …}` 没问题。
- WPF-UI 的 `DatePicker` 日历按钮外边距写死在模板里（需 36 高），32 高靠 `App.OnDatePickerLoaded` 修正；优先级色条用 `DynamicResource` 触发器而不是转换器，才会跟随明暗主题切换。
- WPF-UI 的 `CheckBox` 默认 `MinWidth=120`、`MinHeight=32`，不带文字当勾选框用时要显式设 `Width/Height/MinWidth/MinHeight`。
- 图标一律用 `ui:SymbolIcon`，不要用 Unicode 符号（▤ ↗ 之类走字体回退，大小基线对不齐）。
- **侧栏**：`NavigationView PaneDisplayMode="Left"` + `IsPaneToggleVisible`，左上角按钮在“图标+文字 / 只有图标(40px)”
  之间切换；状态存本机设置 `ui_nav_pane_open`（不同步）。收起时导航项用 `ToolTip` 显示名字。设置项在 `FooterMenuItems`。
  `LeftFluent` 模式不能收起，不要换回去。
- **XAML 里的枚举值编译时不检查，写错了要到运行时加载那个页面才崩溃**（第一版首次启动就因为
  `Appearance="Subtle"` 崩溃）。WPF-UI 4.3 的 `ControlAppearance` 只有 Primary / Secondary / Info / Dark /
  Light / Danger / Success / Caution / Transparent；WinUI 的 “subtle” 按钮在这里对应 `Transparent`。
  新写的枚举值和 `SymbolIcon` 名字要到 WPF-UI 源码里核对。
- 只有 `ui:Button` 才有 `Appearance` 属性；普通 `Button` 加上会编译失败。图标用
  `{ui:SymbolIcon Add24}` 这种写法，符号名在 WPF-UI 的 `SymbolRegular` 里查。
- WPF-UI 4.3 的 `NavigationView` 没有 `IsSettingsVisible`（设置项自己加），不要照搬网上旧示例。
- `MainViewModel` 管底栏的日期 / 同步状态 / 版本；页面各自持有自己的视图模型，订阅
  `WorkbenchService.Changed` 刷新。

### 托盘、关闭窗口、通知

- 关闭窗口调用 `e.Cancel = true; Hide();`，计时继续跑。**只有**托盘菜单的“退出”会真正退出
  （`App.Quit()` 会 `AllowClose`、释放托盘图标和服务，然后 `Shutdown`）。系统注销 / 关机走
  `SessionEnding` 放行。
- **隐藏到托盘后回收内存（`Services/MemoryTrimmer.cs` + `Views/AppNavigationView.cs`）**：窗口隐藏满 3 秒，卸载当前页 → 完整 GC（压缩大对象堆）→ `SetProcessWorkingSetSize(-1,-1)`；窗口重新显示（任何途径，监听 `IsVisibleChanged`）时按原类型重建那一页。前后对比写进 `logs/memory.log`。
  页面能被回收的前提，三条都不能破坏：① 页面视图模型实现 `IDisposable` 退订服务事件，页面 `Unloaded` 时 Dispose 并清空 DataContext；② `AppNavigationView` 每次导航后清空 Frame 后退栈；③ 同时清理 WPF-UI 只增不删的 `PageToNavigationItemDictionary`。新增页面或在视图模型里订阅新的服务事件时，照同样方式退订，否则每切一次页就泄漏一整页。
  `AppNavigationView` 是子类，WPF-UI 的隐式样式不会自动套上，XAML 里显式写了 `Style="{StaticResource {x:Type ui:NavigationView}}"`。
- **托盘兜底（`Services/TrayKeeper.cs`）**：WPF-UI 的 NotifyIcon 只在第一次 OnRender 注册一次、不看 `Shell_NotifyIcon(ADD)` 返回值，也不处理 `TaskbarCreated`。TrayKeeper 启动后用 `NIM_MODIFY` 检查图标是否真的存在（找 WPF-UI 的隐藏窗口 `wpfui_th_<主窗口句柄>_<Id>`），不在就重新注册，最多 5 次、间隔递增；资源管理器重启时重新注册。过程写进 `%LOCALAPPDATA%\PersonalWorkbench\logs\tray.log`。升级 WPF-UI 后要确认这个窗口命名还成立。
- 单实例：第二个进程通过 `Local\PersonalWorkbench.Activate` 事件把已有窗口叫到前台，然后自己退出。
- 应用用 `ShutdownMode="OnExplicitShutdown"`。
- 番茄钟阶段自然走完才触发提醒（跳过 / 重置不触发）。前台（窗口可见、未最小化、有焦点）弹应用内
  `ContentDialog`；后台发 Windows toast。两边文案都来自 `PhaseCompleted.Describe()`，不要各写一份。
- Toast 的按钮参数用 `ToastArguments` 解析；只有番茄钟确实停在该阶段时才 `StartIfStoppedAt`（防止点旧通知
  开错阶段或把正在跑的计时暂停）；点按钮不打开窗口，点通知本体才 `ShowFromTray()`。
- `App.xaml.cs` 里的 toast 事件名 / 参数名和 `ToastService` 常量必须一致，不一致运行时静默失效。

### 加字段的检查清单

1. `Models/Records.cs` 加属性（`[JsonPropertyName]`，可空字段给默认值）
2. 需要和历史记录兼容就给 `null` 默认值，并在读取处兜底
3. 新字段若要同步：`Protocol.cs` 无需改动（记录内容是整份 JSON），但要确认 macOS 版能原样透传；
   `[JsonExtensionData]` 已经保证不认识的字段不会丢
4. 补测试：序列化往返 + 和 macOS 版的规范 JSON 向量（`tests/.../Fixtures/canonical-json-vectors.json`）
5. 若是资源内部字段，`tasks.resources` 是整段 JSON，无需改表结构

## 约定

- 时间一律 `Iso.Now` / `Iso.Format`（`2026-12-01T08:30:00.000Z`，和 JS `toISOString()` 一致），不要自己拼。
- 日期桶用本地时区的 `DateKeys`，不是 UTC 日期。
- ID 用 `Guid.NewGuid().ToString()`；界面文字用中文；注释解释“为什么”，不解释“是什么”。
- 版本号只在 `Directory.Build.props`（当前 0.9.2），**和 macOS 版保持一致**：两边发同一个版本号，功能对齐后一起升。
- Conventional Commits。

## CI

`.github/workflows/build.yml`，**发布由版本号驱动，不要手动打 tag**：

- 每次 push / PR 都在 `windows-2025` 上 build + test。
- 推送到 `main` 时，`.github/scripts/release-version.sh` 看 `Directory.Build.props` 的版本号：
  - `v<版本号>` 还不存在 → 额外发布 win-x64 / win-arm64 自包含单文件，打 tag，创建 Release
    （`personal-workbench_<版本>_windows-<架构>.zip`）。
  - 已存在 → 只构建测试，不发布（不会覆盖已有 Release）。
  - 低于已发布的最新版本，或不是 X.Y.Z → CI 失败。
- 所以：**要发新版本就升 `Directory.Build.props` 的版本号再推送**（和 macOS 版同号）；只改代码不升版本号不会发布。
- 发布任务用 `concurrency` 串行，避免两次推送抢同一个版本。改规则后用临时 clone 跑一遍脚本的几种情况
  （首次发布、PR、版本未变、升版本、倒退、格式错误）。
- **不要引用框架已自带的包**（例如 `System.Security.Cryptography.ProtectedData` 已在 WindowsDesktop 框架里）：Windows 上 restore 会报 NU1510，在警告即错误下 CI 失败，而 Linux 本地构建看不到。CI 失败时错误会写成注解，可在运行摘要页直接看到。
- 不要给 WPF 开 trimming（XAML 反射会挂）。
