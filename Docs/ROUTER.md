# ROUTER.md — WirelessBatteryWidget 二级路由与动态配置

> 本文件承接 `AGENTS.md` 下沉的全部**任务路由、隐式入口、环境事实与开发速查**；新增模块、调整命令或变更协议只改这里，不改 `AGENTS.md`。
> **口径**：代码 > 文档。文档只记读代码读不出来的架构约束、隐式入口与踩坑红线。

## 任务路由表

| 要做什么 | 先看 |
|---|---|
| 2.4G 规则引擎、BLE GATT 自动发现与隐私/安全边界 | `Docs/10-硬件协议与安全边界.md` |
| 高复发踩坑与硬红线（HID 接口安全、任务栏停靠、超时防卡死） | `Docs/40-避坑与红线.md` |
| 门禁检查（改文档/路由后必跑） | `python Docs/doc_lint.py` |

## 隐式入口与结构硬事实（读代码看不出来）

| 位置 | 关键事实 |
|---|---|
| `WirelessBatteryWidget/devices.json` | 2.4G 厂商私有 HID 规则表：以嵌入式资源打入单文件 `.exe`，同时允许在 `.exe` 同目录或 `%LocalAppData%\WirelessBatteryWidget\devices.json` 放置外置覆盖/扩展规则 |
| `%LocalAppData%\WirelessBatteryWidget\settings.json` | 运行期用户配置（停靠目标等），严禁在开发中删除或清空 |
| `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WirelessBatteryWidget` | 开机启动注册表项，指向当前运行的 `.exe` 绝对路径 |
| `WirelessBatteryWidget.exe`（仓库根目录） | 单文件 Release 打包产物，改完代码需重新 publish 并替换根目录产物 |
| `tools/read_current_battery.py` | 一次性硬件读取诊断脚本（仅用于手动核对新设备报文，主程序已纯 C# 直读，不再调用 Python/`uv`） |

## 常用命令

```powershell
# 文档断链与结构门禁
python Docs/doc_lint.py

# Debug 构建
& 'C:\Program Files\dotnet\dotnet.exe' build .\WirelessBatteryWidget\WirelessBatteryWidget.csproj -c Debug

# 单文件 Release 发布并更新根目录可执行文件
& 'C:\Program Files\dotnet\dotnet.exe' publish .\WirelessBatteryWidget\WirelessBatteryWidget.csproj -c Release -r win-x64 --no-self-contained -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\WirelessBatteryWidget\bin\publish
Copy-Item .\WirelessBatteryWidget\bin\publish\WirelessBatteryWidget.exe .\WirelessBatteryWidget.exe -Force

# 一次性 CLI 硬件诊断（不启动 GUI，输出 JSON）
.\WirelessBatteryWidget.exe --probe

# 枚举本机厂商私有 HID 通道（仅 UsagePage >= 0xFF00，用于适配新 2.4G 设备）
.\WirelessBatteryWidget.exe --scan-hid
```

## 环境事实与开发速查

- **运行环境**：Windows 11 x64、.NET 8 SDK（WPF + 原生 Win32 `hid.dll`/`setupapi.dll`/`BluetoothAPIs.dll`/`cfgmgr32.dll`），零 WinRT SDK 巨型依赖、零 Python/Node/Electron 运行时依赖。
- **验证边界**：
  - 修改协议或 `devices.json` 后，必须先执行 `.\WirelessBatteryWidget.exe --probe` 核对真实设备返回，再验证任务栏 UI。
  - 修改 UI 后，必须重新构建并启动进程确认无异常、可响应。
  - 诊断脚本与 `--probe` 均为一次性读取，禁止为了调试持续高频轮询硬件。
- **Git 提交口径**（用户说「提交」或「提交推送」时直接执行）：
  1. 核对 `git status` 仅包含本仓库预期改动且不含密钥/运行态垃圾；
  2. 用简体中文写清整体概括与分项改动，`git add -A && git commit` 后推送上游分支。
