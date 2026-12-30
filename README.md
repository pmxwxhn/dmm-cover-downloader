# DMM 封面下载器（DMM Cover Downloader）

Windows 桌面小工具（WinUI 3 / C#，免安装）：输入 DMM 番号，批量下载 **2K 高清横版** 与 **高清竖版** 两种封面。

> ⚠️ 仅限 18 岁以上成年人使用。请遵守你所在地区的法律法规及目标站点的使用条款。

![工具界面](docs/screenshot.png)

## 下载类型

| 类型 | 来源（优先 → 兜底） | 典型尺寸 | 文件名 |
|---|---|---|---|
| 2K 高清横版 | DMM 官方 awsimgsrc `pl.jpg` | 2184×1468 | `番号-横版.jpg` |
| 高清竖版 | DMM 官方 awsimgsrc `ps.jpg` → tenhow 镜像 | 1032×1468 / 1496×2162 → 1056×1500 | `番号.jpg` |

## 功能特性

- **批量下载**：番号列表一行一个（也支持空格 / 逗号 / 分号分隔，自动去重）
- **三种模式**：仅 2K 横版 / 仅高清竖版 / 两种都要
- **官方优先**：横版走 DMM 官方 2K `pl.jpg`；竖版优先官方 `ps.jpg`，官方只有缩略图时才回退 tenhow 镜像
- **结果可读**：逐条显示状态、分辨率与来源，可一键打开输出目录
- **免安装**：WinUI 3（Windows App SDK 1.8）非打包自包含发布

![演示](docs/demo.png)

## 技术栈

- .NET 9 / C# / WinUI 3（Windows App SDK 1.8），`net9.0-windows10.0.19041.0`
- 下载核心位于 `DmmCore.cs`：番号 → CID 映射、官方 CDN 与 tenhow 镜像回退、重试与错误处理
- `tenhow_map.json`：番号 / ASIN / CID / 演员映射表（约 4.3 MB）

## 目录结构

```
.
├── App.xaml / App.xaml.cs      # 应用入口
├── MainWindow.xaml / .xaml.cs  # 主界面与交互逻辑
├── DmmCore.cs                  # 下载核心（横版 / 竖版 / 回退策略）
├── AppLog.cs                   # 日志
├── Assets/                     # 应用图标
├── tenhow_map.json             # 番号映射数据
├── DmmCoverWinUI.csproj
└── docs/                       # README 截图
```

## 构建

环境要求：.NET 9 SDK、Windows 10 19041+。

```bat
dotnet build -c Release -p:Platform=x64
dotnet publish -c Release -p:Platform=x64 -o app
```

> 说明：本机若未安装 Visual Studio，可参考 csproj 中的非打包自包含配置（`WindowsPackageType=None`、`WindowsAppSDKSelfContained=true`），发布后需确保 `app\` 目录包含应用自身的 `.pri` / `.xbf` 资源文件。运行时需要同目录的 `tenhow_map.json` 与 `Assets\app.png`、`Assets\app.ico`。

## 版本说明

- **v2.1**：竖版改为 DMM 官方 `ps.jpg` 优先（Q85 4:4:4，更清晰），官方仅有 147×200 缩略图时回退 tenhow；修复 150% DPI 下窗口溢出
- **v2.0**：横版升级为 DMM 官方 2K `pl.jpg`（约 2184×1468）；新增竖版 / 横版 / 双版本下载模式

## 免责声明

- 本项目仅供学习与个人用途，不提供、不托管任何受版权保护的内容。
- 封面版权归原权利人所有；使用者应自行确保下载与使用行为符合当地法律及目标站点条款。
- 本项目与 DMM、tenhow 均无关联。

## License

[MIT](LICENSE)
