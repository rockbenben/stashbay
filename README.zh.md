# StashBay

<em>Windows 文件中转搁架：拖进来暂存，整批拖出去使用，不必并排打开窗口。</em>

[⬇ 下载最新版](https://github.com/rockbenben/stashbay/releases/latest)

[![License: MIT](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE) [![365 开源计划 #048](https://img.shields.io/badge/365%20%E5%BC%80%E6%BA%90%E8%AE%A1%E5%88%92-%23048-1f6feb)](https://github.com/rockbenben/365opensource)

<details>
<summary>其他语言</summary>

[English](README.md) · **简体中文** · [繁體中文](docs/i18n/README.zh-Hant.md) · [日本語](docs/i18n/README.ja.md) · [한국어](docs/i18n/README.ko.md) · [Español](docs/i18n/README.es.md) · [Français](docs/i18n/README.fr.md) · [Deutsch](docs/i18n/README.de.md) · [Português](docs/i18n/README.pt.md) · [Русский](docs/i18n/README.ru.md) · [Italiano](docs/i18n/README.it.md) · [العربية](docs/i18n/README.ar.md) · [हिन्दी](docs/i18n/README.hi.md) · [বাংলা](docs/i18n/README.bn.md) · [ไทย](docs/i18n/README.th.md) · [Türkçe](docs/i18n/README.tr.md) · [Tiếng Việt](docs/i18n/README.vi.md) · [Bahasa Indonesia](docs/i18n/README.id.md)

</details>

![StashBay 紧凑搁架：一个置顶小卡片架，拖进来放着，拖出去用掉](assets/shelf.png)

Windows 桌面端轻量文件中转站。全部本地运行，免注册、无遥测、不上传云端；若选择网络共享作为目标，文件会按你的操作传输。既是用完即走的极简中转架，也是支持改动备份与一键撤销的完整文件工作台。

---

## 快速开始

1. **获取程序**：从 [Releases](https://github.com/rockbenben/stashbay/releases/latest) 下载安装包 `StashBay-vx.y.z-setup.exe`（免管理员权限）或绿色便携包 `StashBay-vx.y.z-win-{x64,arm64}.zip`。
2. **唤出搁架**：按下快捷键 <kbd>Win+Alt+S</kbd>，迷你搁架即刻在当前鼠标光标所在屏幕展开。若资源管理器中已选中文件，同一快捷键会直接将其暂存。
3. **放入文件**：在资源管理器中选中文件，再次按下 <kbd>Win+Alt+S</kbd>（或拖入搁架、或晃动鼠标），选中的文件立刻入箱。
4. **一键拖出**：直接拖住搁架上的文件堆叠，拖入目标窗口或应用即可。文件全部移出后搁架自动淡出关闭。

---

## 支持范围

| 维度 | 支持规格 |
| :--- | :--- |
| **操作系统** | Windows 10 ([.NET 10](https://learn.microsoft.com/dotnet/core/install/windows#supported-versions)) / Windows 11（原生支持 x64 与 ARM64） |
| **运行依赖** | 官方安装版与便携版均内置运行时，解压/双击即用；精简版需 .NET 10 桌面运行时 |
| **暂存对象** | 任意格式文件、多级文件夹（完整保留相对目录层级） |
| **输入来源** | 资源管理器多选、剪贴板文件列表、鼠标晃动自动入箱 |
| **写回目标** | 本地硬盘、网络共享路径（UNC / 映射盘符）、Git 代码仓库 |
| **大文件支持** | 支持单个 >2GB 大文件，支持 Windows 长路径（>260 字符） |
| **权限机制** | 默认普通用户权限运行（装在 `%LOCALAPPDATA%\Programs` 免提权）；可选注册管理员自启 |
| **数据位置** | 默认保存在 `%LOCALAPPDATA%\StashBay\`，自动兼容旧版 `FileStash` 目录；设置：`%APPDATA%\StashBay\settings.json` |

---

## 核心特性

### 极简中转搁架（DropPoint 体验）
* **一键批量导出**：直接拖拽搁架上的文件堆叠，单个手势即可将整箱文件一次性拖至资源管理器、通讯软件或浏览器表单。
* **拖出即清空**：默认在文件成功拖出后将其从架上移除，架空后自动淡出；两项行为均可在设置中调整。
* **跟随光标唤醒**：全局热键呼出时自动定位至当前鼠标所在显示器，无需跨屏幕寻找窗口。
* **晃动鼠标入架**：拖选文件时轻晃光标即可原地呼出搁架并自动暂存。
* **边缘磁吸悬浮球**：桌面贴边小球，单击或轻拖即展开，松开自动吸附屏幕边缘。
* **多实例独立搁架**：双击托盘图标或在窗口内按 <kbd>Ctrl+Shift+N</kbd> 即可新建独立暂存箱；临时箱清空后自动清理，避免堆积。

### Git 分支改动托管与安全写回
* **仓库智能感知**：暂存文件归属 Git 仓库时，自动解析仓库根目录；切换分支时弹出提醒，支持一键写回原位。
* **占用诊断**：写回因目标文件被占用而失败时，自动通过 Windows 重启管理器查明占用程序（如 Word、Excel、IDE），并在错误提示中点名。
* **覆盖安全备份**：任何文件被覆盖前均自动快照备份至本地 Blob 内容寻址库，支持一键撤销还原。
* **内容哈希比对**：内容一致时自动跳过写入，保留原始修改时间，避免触发无谓的项目重构或热重载。

### 完整工作台
* **多视图切换**：提供树状层级、扁平列表、按来源目录分组及大图标平铺四种视图，状态记忆持久化。
* **灵活落地模式**：支持按原位置写回、指定目标目录或映射新根路径；目录结构可选完整保留、仅文件名或全部拍平。
* **冲突预防预览**：写入前提供明细预览，支持询问、覆盖、跳过、自动重命名四种冲突解决策略。
* **批次操作历史**：每次落地均记录详细执行日志与结果，部分失败时仅需针对失败项重试。

### 原生多语言与无缝适配
* 内置 18 门语言原生支持，各语言词条 100% 逐键对齐；完整支持阿拉伯语（ar-SA）RTL 界面镜像排版。
* 完美适配 Windows 深色与浅色模式，语言与主题均可跟随系统自动切换。

---

## 常用快捷键

| 快捷键 | 作用范围 | 功能说明 |
| :--- | :--- | :--- |
| <kbd>Win+Alt+S</kbd> | 全局 | 唤出迷你搁架；前台为资源管理器且有选中文件时直接入架 |
| <kbd>Win+Alt+W</kbd> | 全局 | 唤出完整工作台 |
| <kbd>Win+Alt+V</kbd> | 全局 | 将剪贴板中的文件直接加入暂存 |
| <kbd>Ctrl+V</kbd> | 窗口内 | 粘贴剪贴板文件至当前暂存箱 |
| <kbd>Ctrl+Shift+N</kbd> | 窗口内 | 新建一个独立的空暂存箱 |
| <kbd>F11</kbd> / <kbd>Ctrl+E</kbd> | 窗口内 | 在迷你搁架与完整工作台之间无缝切换 |
| <kbd>Esc</kbd> | 窗口内 | 工作台模式下缩回搁架；搁架模式下隐藏至托盘 |
| <kbd>Delete</kbd> | 列表 | 移出选中的暂存条目 |

> [!TIP]
> 全局热键均可在设置中自定义修改或单独禁用；若按键被系统其他程序占用，软件会明确提示冲突而非静默失效。

---

## 命令行参数（CLI）

`StashBay.exe` 提供丰富的命令行接口，便于与外部启动器、系统脚本或自动化工作流集成：

| 命令参数 | 功能说明 |
| :--- | :--- |
| `--add <路径...>` | 将指定的一个或多个文件/文件夹加入暂存箱 |
| `--group <分组名>` | 配合 `--add` 使用，指定目标暂存箱（不存在则自动创建） |
| `--apply-here <目录>` | 将当前暂存箱内容写回至指定目录 |
| `--apply-original` | 按原始相对路径原路写回（适合 Git 分支恢复） |
| `--show` | 唤出并显示主窗口界面 |
| `--minimized` | 最小化静默启动至托盘 |
| `--quit` | 安全退出正在运行的实例 |
| `--unregister-shell` | 清除右键菜单、发送到快捷方式及开机自启项 |

---

## 已知限制

如果启动时设置文件被其他程序独占，StashBay 会临时使用默认值并保护原文件。请解除占用并重启 StashBay 后再修改设置。

* **平台专属**：深度整合 Windows Shell、DWM 混合排版与 Windows 访问控制，仅支持 Windows 系统。
* **数据快照机制**：文件暂存时立即创建内容快照副本而非符号链接；后续修改源文件不会改变暂存箱内容，防误改误删。
* **单实例机制**：重复运行会将参数自动转发至已运行的托盘主进程，不会产生多余的孤儿进程。
* **管理员自启说明**：开机自启默认以普通用户权限运行；若需常驻处理管理员窗口拖拽，可在设置中勾选管理员自启并在注册时通过 UAC 授权。[自启配置与排查说明](docs/admin-startup.md)。

---

## 关于 365 开源计划

[365 开源计划](https://github.com/rockbenben/365opensource) 的第 **#048** 个项目——一个人 + AI，一年 300+ 个开源项目。

[提交你的需求 →](https://365.aishort.top/) · [Discord](https://discord.gg/PZTQfJ4GjX) · [Telegram](https://t.me/aishort_top)
