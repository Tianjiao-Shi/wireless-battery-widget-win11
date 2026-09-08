# 无线键鼠电量 Win11 面板

第一版是一个轻量 WPF 桌面悬浮面板：

- 键盘显示蓝牙标识；
- K-snake X9 显示 2.4G 标识；
- 面板可拖动、置顶、刷新和退出；
- 当前 X9 读取复用 `tools/read_current_battery.py`。

## 开发运行

需要 .NET 8 SDK 和 uv。项目根目录执行：

```powershell
dotnet run --project .\WirelessBatteryWidget\WirelessBatteryWidget.csproj
```

当前键盘的原生 Windows GATT 读取原型位于 `tools/KeyboardBatteryReader`，待接入面板读取层。
