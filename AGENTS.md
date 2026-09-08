# AGENTS.md — 无线键鼠电量 Win11 插件

## 项目目标

这是一个轻量的 Windows 桌面悬浮面板，用于显示：

- `HXG KB1` 键盘的蓝牙电量；
- `K-snake X9` 鼠标的 2.4G 电量。

界面保持紧凑、简约、半透明，不做复杂的设备管理功能。

## 项目结构

- `WirelessBatteryWidget/`：WPF `.NET 8` 桌面应用。
- `WirelessBatteryWidget/MainWindow.xaml`：面板布局和视觉样式。
- `WirelessBatteryWidget/MainWindow.xaml.cs`：窗口行为、刷新、动画、右键菜单、配置持久化。
- `tools/read_current_battery.py`：一次性读取键盘和鼠标真实电量的诊断脚本。
- `tools/KeyboardBatteryReader/`：Windows 原生 GATT 读取原型，键盘读取逻辑已经集成到 Python 读取器。

## 设备读取约定

- 键盘使用 Windows Runtime BLE GATT：Battery Service `0x180F`、Battery Level `0x2A19`。
- 鼠标使用 X9 官方协议对应的 2.4G 厂商 HID 报告。
- X9 电量位于 HID 返回报告的第 8 字节，充电状态位于第 9 字节。
- 读取失败时显示 `—`，不得伪造电量。
- 不读取、保存或上传浏览器 Cookie、账号令牌、密码、API Key 等敏感信息。

## 构建与运行

在项目根目录运行：

```powershell
& 'C:\Program Files\dotnet\dotnet.exe' build .\WirelessBatteryWidget\WirelessBatteryWidget.csproj --configuration Debug
& '.\WirelessBatteryWidget\bin\Debug\net8.0-windows\WirelessBatteryWidget.exe'
```

单独测试硬件读取：

```powershell
uv run --python 3.12 `
  --with bleak `
  --with hidapi `
  --with winrt-Windows.Devices.Bluetooth `
  --with winrt-Windows.Devices.Bluetooth.GenericAttributeProfile `
  --with winrt-Windows.Storage.Streams `
  --with winrt-Windows.Foundation `
  --with winrt-Windows.Foundation.Collections `
  python tools/read_current_battery.py
```

## 当前交互约定

- 点击任意设备卡片：同时刷新两个设备，并播放进度环动画。
- 自动刷新周期：10 分钟；自动刷新不显示提示、不播放手动刷新动画。
- 右键面板：`锚定`、`开机启动`、`退出`。
- 锚定后不可拖动，但仍可点击卡片刷新。
- 位置和右键配置保存到：
  `AppData\Local\WirelessBatteryWidget\settings.json`。
- 面板不显示在任务栏，也不设置始终置顶。

## 修改原则

- 保持应用轻量，不引入 Electron 或网络服务。
- 修改 UI 后必须重新构建并确认程序可启动。
- 修改读取协议后必须先运行读取脚本，确认键盘和鼠标结果再接入 UI。
- 不要为了调试持续轮询硬件；诊断脚本默认只执行一次读取。
- 不要删除用户配置、设备数据或其他项目文件。
