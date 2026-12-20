# 随包许可与归属文件

本目录与根目录 `LICENSE`、`THIRD_PARTY.md` 一起随 Qisland 各发行包提供：

| 文件 | 对应组件 | 来源 |
|---|---|---|
| `../LICENSE` | Qisland 本体及上游 WinIslands | 仓库根目录 |
| `../THIRD_PARTY.md` | 第三方组件、数据源与设计参考声明 | 仓库根目录 |
| `QRCoder-LICENSE.txt` | QRCoder 1.8.1 | NuGet 包内 `LICENSE.txt` |
| `FluentIcons-LICENSE.txt` | Fluent System Icons | `src/Qisland.App/Assets/FluentIcons/LICENSE` |
| `dotnet-LICENSE.txt` | Microsoft .NET 8 Runtime（`Microsoft.NETCore.App`、`Microsoft.WindowsDesktop.App`） | .NET 8.0.34 运行时包 `LICENSE.TXT` |
| `dotnet-THIRD-PARTY-NOTICES.txt` | .NET 8 Runtime 内含的第三方声明 | .NET 8.0.34 运行时包 `THIRD-PARTY-NOTICES.TXT` |
| `Windows-SDK-License.rtf` | Windows SDK 投影（`Microsoft.Windows.SDK.NET.Ref`、`WinRT.Runtime`） | <https://aka.ms/WinSDKLicenseURL> 官方许可文本（2026-12-20 获取） |
| `CHINA-CITIES.md` | `china-cities.json` 地名数据归属（GeoNames CC BY 4.0 等） | `src/Qisland.Core/data/CHINA-CITIES.md` |
| `../integrations/workbuddy-checkin/LICENSE` | WorkBuddy 桌面签到集成脚本 | 集成原目录许可（随集成目录保留） |

说明：`win-x64` 与独立便携版依赖本机安装的 .NET 8 桌面运行时；`full-x64` 与 `Setup.exe` 自带 .NET 8 运行时。为便于统一核查，三种包均随附上述完整许可与声明文本。安装向导在安装时展示根目录 `LICENSE`；其余文件实际落盘到安装目录（安装器 `[Files]` 递归复制完整发布目录）。
