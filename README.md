# OC Studio 3.5.0

[交付与验收](./交付文档.md) · [更新记录](./CHANGELOG.md) · [Windows 构建](./.github/workflows/windows.yml)

OC Studio 是一个 Windows x64 本地角色资料库。它用 WinUI 3 展示角色档案、稿件、设定例图、版权资料和购买的 PSD 模板。界面跟随系统主题、强调色与动画偏好。正式程序无需登录或联网，不绑定设备、地区或盘符。

## 许可

OC Studio 自有代码、文档与图标采用 [MIT + NO CLAUDE（MITNC-1.0）](./LICENSE) 许可。第 2 条对 Anthropic 及其他列明的主体设有限制。复制、修改或分发时，请保留版权声明、许可声明和第 2 条。完整条件见 [LICENSE](./LICENSE)。

第三方组件沿用[各自的许可](./Assets/Licenses/)。媒体组件使用 FFmpeg 9.1 源码构建，采用 [LGPL 2.1 或更高版本](./Assets/Licenses/FFmpeg-LICENSE.txt)。详见[来源、改动与替换方式](./Assets/Licenses/FFmpeg-README.txt)。MITNC 是带限制的源码公开许可，不是 OSI 认可的开源许可。

本项目的许可不适用于用户保存在资料库中的稿件、设定和模板。

## 工程导航

[应用入口](./App.cs) · [主窗口](./View/Shell/StudioWindow.cs) · [应用项目](./OCStudio.csproj) · [后端测试项目](./Tests/ArchiveChecks.csproj) · [构建脚本](./build.cmd)

| 功能 | 核心逻辑 | 界面 |
| --- | --- | --- |
| 角色、稿件与模板 | [资料和命名](./Core/Catalog/) | [列表和卡片](./View/Library/) · [导入与编辑](./View/Editing/) |
| 数据读写与迁移 | [数据库、文件流和锁](./Core/Storage/) | [资料库页面](./View/Protection/StorageOptions.cs) |
| 存档导入与导出 | [SQLite 存档](./Core/Storage/PlainDatabase.cs) | [设置](./View/Protection/StorageOptions.cs) |
| 图片与模板预览 | [转码和 PSD 图层](./Core/Media/) | [预览和缩略图](./View/Preview/) |
| 相似图片 | [比对算法](./Core/Similarity/) | [扫描和对照](./View/Similarity/) |
| 窗口与导航 | [原生组件加载](./NativeLoading.cs) | [窗口和命令](./View/Shell/) · [过渡与动画](./View/Motion/) |

视频扩展名见 [VideoFormats](./Core/Media/VideoFormats.cs)，转码入口见 [VideoCodec](./Core/Media/VideoCodec.cs)，流式播放与回退见 [VideoPlayer](./View/Preview/VideoPlayer.cs)。修改上游版本时，请同步核对 [构建脚本](./Codec/build-media.sh) 中的摘要和许可资料。

## 运行与移动

程序使用当前 Windows 用户的 %LOCALAPPDATA%\OC_Studio\OC_Studio.db。首次使用时自动建库。不同位置的 EXE 共用一个库，重复启动会唤醒已有窗口。

窗口按内容区的实际宽度调整卡片列数、筛选栏和预览侧栏。页面内的返回键位于标题左侧，按 Esc 也可以返回。模板和稿件中的 PSD 均有图层入口。图层组、剪辑蒙版和图层蒙版按文件记录显示。点击图层缩略图可单独查看，更多菜单支持显示全部图层、展开或折叠所有组。缩略图只在当前预览会话中按需生成。

「设置 → 导出存档」会生成单个未加密的 SQLite .db 文件，包含 JSON 索引和全部原件。导入前请保存当前需要的资料，确认导入将整库覆盖。旧版只使用内置密钥的工作库可直接导入。密码或硬件保护的旧库须在旧版中先移除保护。

日常工作库保留内置固定密钥格式，不能用于访问控制。导出文件可直接读取，妥善保管。设置页可以切换按分组浏览及减少动画，偏好写入同目录的 settings.json。

发布为一个自包含的 EXE。按 [.NET 单文件部署机制](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview)，WinUI 和原生组件在用户缓存中展开。需要可写的用户临时目录。请从可信位置运行，并保护账号和缓存的写入权限。

## 构建

在 Windows 10 2004 或更高版本的 x64 系统上准备 .NET 10 x64 SDK。本版使用 10.0.404 构建，目标 Windows SDK 10.0.26100.0，最低版本 10.0.19041.0。还原时需要能访问 NuGet 或有完整的本地包缓存。

# 首次从 Git 构建

仓库不存编译产物。先在 **MSYS2 UCRT64** 中执行以下命令（已有本地 DLL 可跳过，更新脚本后需重建）：

```bash
pacman -S --needed make diffutils curl tar xz mingw-w64-ucrt-x86_64-{gcc,zlib,pkgconf}
bash Codec/build-media.sh  # 可在末尾传入本地 ffmpeg-9.1.tar.xz
```

然后在项目根目录执行：

```powershell
.\build.cmd
# 或显式指定 SDK
.\build.cmd "C:\Program Files\dotnet\dotnet.exe"
```

脚本按两个 `packages.lock.json` 锁定依赖，先运行一次性测试，再用 `StudioProbe=false` 发布。任何阶段失败都会返回非零退出码。输出位置如下。

```text
bin\Release\net10.0-windows10.0.26100.0\win-x64\publish\OC Studio.exe
```

## 数据模型

- 角色名片、稿件信息、头像和设定例图引用存入索引。头像可暂时留空，选中稿件后必须确认裁切，设置后可重新裁切或替换。索引只记录原件引用、归一化中心与缩放倍率。设定例图可标记多张，读入旧版「双视图」字段，在保存角色时使用新名称。版权文件归属单个角色。
- 「收藏的设定」和「收藏的稿件」分别读取角色资料和图片索引中的「已收藏」标记。收藏、取消收藏均保留原件，稿件可按所属角色检索。
- 在稿件工具栏选择「快速预览」或「资源管理器」。资源管理器把已命名分组显示为文件夹，未分组稿件直接显示在顶层。两种方式都支持网格和列表。
- 视频仅作为稿件导入，保留原始字节。点击卡片优先直接播放，失败时尝试生成临时 MP4，无法解码仍可导出。不能用作头像、设定例图或参与相似图片去重。
- GIF 和 PSD 保留原件。GIF 在稿件、收藏、头像和大图中播放。其他受支持图片优先由 Windows 解码，必要时使用 FFmpeg，取首帧并转成 PNG。编号从 00001 起，在同一角色内跨格式避开已有编号。编辑名称只更新映射，留空保存为 JSON 的 `null` 并显示「未命名」。
- 导出角色或全部资料会根据显示名生成 `image_collection` 中的实际文件名，重名自动加后缀。`config.json` 的「文件」和「存储文件名」分别记录导出路径和库内名称。头像及设定例图同步映射。导出副本可被其他应用直接读取。
- 右键稿件、模板或版权文件可确认删除，当前头像需要先替换。删除稿件后在同一事务里重排编号并更新头像、例图和收藏。SQLite 会复用释放的空间，文件大小可能不变。
- 模板以提供商为根目录，支持多级子目录、移动与重命名。仅导入通过格式及内容校验的 PSD。重命名会修改资料库内的实际路径，导出时保留真实 PSD 文件名。图层开关、单独显示和缩放仅影响预览。复杂效果以原始合成图为准。
- 相似图片按格式无关的解码内容初筛，再检查整体与局部亮度、透明度、轮廓和细微纹理。仅检查当前设定的稿件。可选择「保留此图」删除另一张，或一键清理相同原件。近似 PNG 须另行勾选。优先保留头像和高分辨率稿件。确认后永久删除，收藏和例图标记转给保留项。
