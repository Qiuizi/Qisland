<div align="center">
  <img src="docs/assets/icon/qisland-256.png" width="80" alt="Qisland 图标">
  <h1>Qisland</h1>
  <p>在 Windows 屏幕上方，用一颗胶囊查看音乐、日程与提醒。</p>
  <p><a href="https://github.com/Qiuizi/Qisland/releases/download/v5.3.0/Qisland-5.3.0-Windows-x64.tar.gz"><strong>下载 5.3.0（Windows x64）</strong></a> · <a href="https://qiuizi.github.io/Qisland/">官网</a> · <a href="https://github.com/Qiuizi/Qisland/releases/tag/v5.3.0">更新说明</a> · <a href="README_EN.md">English</a></p>
</div>

## 开始使用

1. 使用 Windows 10 / 11 x64，并安装 [.NET 8 **桌面**运行时（x64）](https://dotnet.microsoft.com/download/dotnet/8.0)。已安装可跳过。
2. 从托盘退出正在运行的 Qisland。将压缩包**完整解压**到你选的目录，再双击 `Qisland.exe`，不要只把 EXE 移出来。
3. 把鼠标移到岛上展开；右键打开外观和设置。

Windows 若没有「全部解压」，在下载目录打开 PowerShell，运行 `tar -xf .\Qisland-5.3.0-Windows-x64.tar.gz`。旧版请按上面的步骤手动升级。

这是便携包，不用安装或管理员权限，不注册开机启动，也不会自动更新。新包在同目录的 `PortableData` 里保存自己的设置，不覆盖旧版配置。

## 5.3.0 改了什么

延续经典版的外观和动效，修正高 DPI 下边缘被裁掉的锯齿。多个贴靠窗口铺满岛所在屏的工作区时，岛会自动让开；有空隙或仅一个普通窗口最大化时，不按分屏处理。原全屏规则不变。

| 想做什么 | 从哪里开始 |
| --- | --- |
| 暂时收起一个窗口 | 在「设置 → 提示与显示 → 隐藏与穿透 → 接力与快捷键」开启窗口泊位。按 `Ctrl+Alt+Shift+P` 暂存当前窗口，点岛上的应用图标恢复。 |
| 看两行提词 | 把长段文字拖到岛上，点「提词」。只显示两行，不打开摄像头。 |
| 只调一个应用的声音 | 点媒体封面右下角的扬声器，或点音量键唤出的岛内音量条。调应用的音量，不动系统总音量。 |
| 把链接或短文交给手机 | 把内容拖到岛上，本机生成二维码，收起即清除。也可以自行开启「复制链接接力」。普通文件仍进入文件架，不上传或传输。 |

## 给作者留一句

右键岛或托盘图标，选「反馈建议」，就能在岛内写。不自动发送，也不附带日志、设备信息或截图。只有点「打开邮件草稿」才把文字交给默认邮件应用；是否发送由你决定。

自愿反馈不等于开启遥测。原有天气查询和第三方接入仍按各自功能联网，详见[使用说明](docs/Classic-5.3.0.md)。

## 源码

C# / .NET 8 / WPF。用 .NET 8 SDK 8.0.424 或更新的 8.0 补丁版本在 Windows 上构建：

```powershell
dotnet build src/Qisland.App/Qisland.App.csproj -c Release
.\scripts\Build-Portable.ps1
```

[完整使用与验证说明](docs/Classic-5.3.0.md) · [变更记录](CHANGELOG.md) · [下载校验](https://github.com/Qiuizi/Qisland/releases/download/v5.3.0/SHA256SUMS-5.3.0.txt) · [许可证](LICENSE)
