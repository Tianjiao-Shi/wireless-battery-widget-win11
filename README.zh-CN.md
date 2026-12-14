# WirelessBatteryWidget

[English](README.md) | **简体中文**

[![Platform](https://img.shields.io/badge/Platform-Windows%2011%20x64-0078D6?logo=windows11)](https://github.com/Tianjiao-Shi/wireless-battery-widget-win11/releases)
[![Runtime](https://img.shields.io/badge/.NET-8.0%20Desktop-512BD4)](https://dotnet.microsoft.com/download/dotnet/8.0)
[![Size](https://img.shields.io/badge/单文件体积-~255%20KB-10B981)](https://github.com/Tianjiao-Shi/wireless-battery-widget-win11/releases)
[![License](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

极简超轻量（单文件仅 **~255 KB**）的 Windows 11 任务栏无线键鼠电量指示器，同时支持 **蓝牙（BLE / 经典蓝牙）** 与 **2.4G 无线接收器** 键盘、鼠标。

纯 C# (.NET 8 WPF) + 原生 Win32 API（`hid.dll`、`setupapi.dll`、`BluetoothAPIs.dll`、`cfgmgr32.dll`）直读，无 Electron、无 Python 运行时、无后台服务，纯本地离线运行。

<p align="center">
  <img src="assets/preview.png" alt="WirelessBatteryWidget Win11 任务栏实拍预览" width="560" />
</p>

---

## 核心特性

- **无缝融入 Win11 任务栏**：双行微电池条设计（键盘 + 鼠标），悬停轻高亮、低电量（≤ 20% 且未充电）自动展开脉冲「充电」提醒；目标屏幕被全屏应用覆盖时自动隐藏。
- **多屏停靠 & 深浅色自适应**：
  - 自动跟随 Windows 系统任务栏深/浅色主题实时切换配色；
  - 右键菜单支持二级菜单 **停靠位置 ▸ 主屏任务栏 / 副屏任务栏 / 主屏右下角**；
  - 支持一键勾选 **开机启动**。
- **蓝牙键鼠开箱即用**：
  - **BLE GATT (`0x180F` / `0x2A19`)**：纯 Win32 `BluetoothAPIs.dll` 自动识别现代蓝牙键盘/鼠标并读取实时电量；
  - **Windows 蓝牙 PnP 兜底 (`DEVPKEY_Bluetooth_Battery`)**：补充兼容经典蓝牙及系统已识别电量的蓝牙外设，并自动过滤耳机、音箱、手表、手柄。
- **2.4G 无线键鼠支持**：
  - **Logitech 罗技 HID++ 2.0 原生内置**：覆盖 Unifying / Logi Bolt / Lightspeed 接收器与无线键鼠（自动协商 `0x1004` / `0x1000` / `0x1001`）；
  - **声明式 `devices.json` 规则引擎**：几十行 JSON 即可扩展新 2.4G 设备；内置规则已打包进单文件，同时支持在 `.exe` 同目录或 `%LocalAppData%\WirelessBatteryWidget\devices.json` 外置覆盖扩展。
- **低功耗刷新**：每 10 分钟静默自动刷新一次，左键点击即刻手动刷新并播放进度条动画；读取失败显示 `—`，绝不伪造电量。

---

## 快速使用

1. 前往 [Releases](https://github.com/Tianjiao-Shi/wireless-battery-widget-win11/releases/latest) 下载最新单文件 `WirelessBatteryWidget.exe`（仅 ~255 KB）。
2. 确保系统已安装 [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)（多数 Win11 环境已自带或安装极快）。
3. 双击 `WirelessBatteryWidget.exe` 即可绿色运行，无需安装。
4. **左键点击**立即刷新电量；**右键点击**切换停靠位置、勾选开机启动或退出。

---

## 隐私与安全承诺

1. **只读电池通道，绝不触碰键鼠输入**：
   - 2.4G HID 枚举层在代码中硬编码拦截所有 `UsagePage < 0xFF00` 的接口，**绝不**打开标准键盘（`0x01 / 0x06`）或鼠标（`0x01 / 0x02`）输入流。
2. **零全局钩子**：
   - 不注册任何 `WH_KEYBOARD_LL` / `WH_MOUSE_LL` / Raw Input 钩子。
3. **100% 纯本地离线**：
   - 无任何网络请求、无遥测上报、无云端同步；绝不读取浏览器 Cookie、密码、令牌或剪贴板。

---

## 支持的设备范围

| 连接方式 | 覆盖范围 | 说明 |
|---|---|---|
| **蓝牙 LE (BLE GATT)** | 市面绝大部分现代蓝牙键鼠 | 自动读取标准 `0x180F` / `0x2A19` + `DeviceContainer_Category`（如 RK R75 Pro 蓝牙模式） |
| **经典蓝牙 / Windows PnP** | 老式蓝牙及系统已追踪设备兜底 | 只读 `DEVPKEY_Bluetooth_Battery` |
| **Logitech 罗技 2.4G (HID++ 2.0)** | Unifying / Logi Bolt / Lightspeed | 内置 `LogitechHidppProvider`（如 G502 X LIGHTSPEED） |
| **Ticktype / NuPhy 2.4G (`0x19F5`)** | `EVO75s`（实机验证）及 NuPhyIO 2.4G 家族 | 内置 `devices.json` |
| **YJX / K-snake 2.4G (`0xA8A5`)** | `K-snake X9`（实机验证）及 YJX 鼠标家族 | 内置 `devices.json` |

---

## 识别不到你的设备？欢迎用 AI Agent 一起适配并提 PR！

市面上的无线键鼠和 2.4G 私有协议非常多，**非常欢迎每一位用户把你自己的设备适配提交回来**！即使你不熟悉 C#，也可以直接借助 AI Agent（如 **Antigravity、Claude Code、Cursor、Windsurf** 等）几分钟内完成排查、适配和 PR。

### 第一步：克隆本项目并用 AI Agent 打开

```powershell
git clone https://github.com/Tianjiao-Shi/wireless-battery-widget-win11.git
cd wireless-battery-widget-win11
```

用你的 AI Agent 工具打开这个文件夹即可。（仓库已内置 `AGENTS.md` 与 `Docs/ROUTER.md`，AI Agent 会自动理解项目架构和安全红线。）

### 第二步：直接把下面这段话发给 AI Agent

> 我运行 `WirelessBatteryWidget.exe` 时识别不到我的无线键鼠电量（型号：`<填你的设备型号>`，当前连接方式：`<2.4G 接收器 / 蓝牙>`）。
> 请先阅读 `AGENTS.md` 和 `Docs/ROUTER.md`，然后帮我运行 `--probe` 和 `--scan-hid` 排查设备兼容性；如果硬件支持只读电量查询，请帮我补充到兼容库并重新打包根目录的 `WirelessBatteryWidget.exe` 完成实机验证。

### 第三步：AI Agent 排查与适配要点（小白 & Agent 必读）

1. **先跑内置命令行诊断（不弹窗口，纯输出 JSON）**：
   ```powershell
   # 一次性硬件电量探测（查看当前各提供器的读数与诊断）
   .\WirelessBatteryWidget.exe --probe

   # 枚举本机厂商私有 HID 通道（仅 UsagePage >= 0xFF00）
   .\WirelessBatteryWidget.exe --scan-hid
   ```
2. **如果设备是蓝牙（BLE / 经典蓝牙）连接**：
   - 先确认在 Windows「蓝牙和其他设备」中该设备处于**已连接**状态（仅配对但离线不会显示电量）。
   - 检查该设备是否上报了 `DEVPKEY_DeviceContainer_Category`（`Input.Keyboard` / `Input.Mouse`）、`ClassOfDevice`，或是否需要在 `BleGattProvider.cs` / `WindowsBluetoothBatteryProvider.cs` 中补充设备型号关键词。
3. **如果设备是 2.4G 接收器连接**：
   - 仅关注 `--scan-hid` 枚举出的厂商自定义通道（`UsagePage >= 0xFF00`）。
   - **优先走声明式规则**：确认只读查询报文与响应偏移后，直接添加到 `WirelessBatteryWidget/devices.json`（调试时也可以先在 `.exe` 同目录或 `%LocalAppData%\WirelessBatteryWidget\devices.json` 放外置文件测试）。仅当协议需要多包握手或动态校验和时，才新增 `IDeviceBatteryProvider`。
   - **注意原厂 2.4G 固件限制**：部分三模 QMK/VIA 键盘的 2.4G 接收器（如 RK R75 Pro 的 `342D:E487` / `0xFF60:0x0061`）仅透传标准 VIA 改键协议，对所有电量查询指令都回复 `0xFF`（未实现）。遇到此类设备说明原厂 2.4G 固件本身不输出电量，建议直接切换至**蓝牙（BLE）模式**读取，不要强行写入无效规则。
4. **不可逾越的底线**：
   - **严禁**打开标准键鼠输入通道（`UsagePage < 0xFF00`）或注册全局钩子。
   - **严禁**伪造电量或提交未经真机验证的猜测规则——每条新增适配都必须通过 `--probe` 实机读到真实电量。

### 第四步：验证并提交 PR

1. 运行 `.\WirelessBatteryWidget.exe --probe`，确认输出了你设备的真实电量。
2. 重新发布单文件 `.exe`（见下方构建命令）并双击启动，确认任务栏正常显示。
3. 在 GitHub 上 **Fork** 本仓库，将你修改的源码 / `devices.json` 推送到你的 Fork（根目录的 `WirelessBatteryWidget.exe` 已在 `.gitignore` 中，无需提交），然后点击 **New Pull Request** 提交 PR，在描述中附上：
   - 设备型号与连接方式（`2.4G` 或 `蓝牙`）
   - 实机 `--probe` 返回的 JSON 结果

只要通过实机验证，非常欢迎提交，让更多同款设备的用户开箱即用！

---

## 从源码构建

需要 Windows 10/11 与 [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)（兼容 .NET 8/9/10 SDK）：

```powershell
# Debug 构建
dotnet build .\WirelessBatteryWidget\WirelessBatteryWidget.csproj -c Debug

# 发布单文件 Release 可执行文件（约 255 KB）并更新根目录产物
dotnet publish .\WirelessBatteryWidget\WirelessBatteryWidget.csproj -c Release -r win-x64 --no-self-contained -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\WirelessBatteryWidget\bin\publish
Copy-Item .\WirelessBatteryWidget\bin\publish\WirelessBatteryWidget.exe .\WirelessBatteryWidget.exe -Force
```

---

## 开源协议

[MIT](LICENSE)
