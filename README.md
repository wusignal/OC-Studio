# OC Studio 3.1.2

OC Studio 是一个 Windows x64 本地角色资料库。它用 WinUI 3 展示角色档案、稿件、双视图、版权资料和购买的 PSD 模板。界面跟随系统主题、强调色与动画偏好。正式程序无需登录或联网，不绑定设备、地区或盘符。

## 运行与移动

将发布的 EXE 放到可写文件夹，双击启动。程序以实际 EXE 所在目录为准，只读取同级的 `OC Studio.db`。缺少该文件时会新建空库，其他 DB 和旧资料目录不参与自动导入。程序遇到已有文件无法识别、卷异常或残留的数据库日志时会提示处理。请保留现场文件。

移动资料时，先等所有写入、签名和保护任务完成，关闭该库的所有窗口，再一起复制 EXE 和 DB。在新位置打开「资料库与保护 → 检查完整性」。仅复制 EXE 可以创建新库。只分发应用时请勿附带个人 DB、导出文件、凭据或测试数据。

发布为一个自包含的 EXE。按 [.NET 单文件部署机制](https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview)，WinUI 和原生组件在用户缓存中展开。程序限定原生组件查找位置，转码程序亦会核对内嵌内容摘要。需要可写的用户临时目录。请从可信位置运行，并保护账号和缓存的写入权限。

## 构建

在 Windows 10 2004 或更高版本的 x64 系统上准备 .NET 10 x64 SDK。本版使用 10.0.404 构建，目标 Windows SDK 10.0.26100.0，最低版本 10.0.19041.0。还原时需要能访问 NuGet 或有完整的本地包缓存。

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

- 角色名片、稿件信息、头像和双视图引用存入索引。头像直接选自稿件。双视图与普通稿件共用原件。版权文件归属单个角色。
- 受支持的非 PSD 图片经内嵌 FFmpeg 取首帧并转成 PNG。PSD 保留原件。编号从 00001 起，用最小可用正整数，在同一角色内跨格式避开已有编号。界面显示导入时的文件名主体。编辑名称只更新映射，留空保存为 JSON 的 `null` 并显示「未命名」。
- 导出角色或全部资料会根据显示名生成 `image_collection` 中的实际文件名，重名自动加后缀。`config.json` 的「文件」和「存储文件名」分别记录导出路径和库内名称。头像及双视图同步映射。导出副本可被其他应用直接读取。
- 模板以提供商为根目录，支持多级子目录、移动与重命名。仅导入通过格式及内容校验的 PSD。重命名会修改资料库内的实际路径，导出时保留真实 PSD 文件名。图层开关、单独显示和缩放仅影响预览。复杂效果以原始合成图为准。
- 相似图片按格式无关的解码内容初筛，再检查整体与局部亮度、透明度、轮廓和细微纹理。候选供人工核对。即使高度相似也不会自动合并或删除。

## 保护与恢复

原件保存在 SQLite BLOB 中，索引及文件块使用 AES-GCM 认证加密。内置密钥随程序提供，持有 EXE 和 DB 的人可以直接打开只用内置保护的库。需要访问控制时，在「资料库与保护 → 增加保护」中选择密码或 YubiKey PIV 9D。密码最少 8 个字符。常规浏览在每次打开或重新解锁时验证一次。签名、撤回保护任务等独立操作仍可能要求凭据。

新恢复密钥由 8 组六位数字组成，每组符合 [Microsoft 数字恢复密码格式](https://learn.microsoft.com/en-us/windows/win32/secprov/protectkeywithnumericalpassword-win32-encryptablevolume)。兼容先前创建的 11 位恢复码。应用只在设置时提供恢复数字，数据库保存受保护的恢复材料。独立保管恢复密钥，勿与 DB 一起分发。应用的分层保护方案与 BitLocker 卷格式不兼容。

切换保护需要额外约一份完整库的空间。程序并行处理文件块，按事务写入同级隐藏工作目录，重新校验再切换。任务未完成时请保留所有工作文件。密码续作需要凭据，9D 加密中断后可使用已登记的公钥续写。此前未解锁的内容仍需凭据才能正常读取。取消任务要求重新验证。更改保护方式前请确认手中有安全的离线副本。

签名使用 YubiKey PIV 9C。签名前关闭使用同一资料库的其他窗口。签名期间独占数据库。出现「签名完成」后，点击「完成」退出。下一次打开时可手动验签。签名覆盖除预留签名字段外的整份数据库，公钥随索引加密保存。编辑或切换保护前会弹窗确认。取消时保留当前草稿，继续写入会保留旧签名并使它失效。移除签名须在解锁后确认。重新签名可使用另一把合适的 9C 钥匙。

摘要和签名可用于核验内容。仅凭同一数据库内的公钥无法独立证明签名人身份或排除整库被替换。请另行保存可信副本及必要的公钥标识。临时工作文件隐藏属性不提供访问控制。进程在解锁后必须能读取原件。程序会尽快释放密钥、清空可控的图片与运算缓冲，但不能保证操作系统、显存、托管文本、外部剪贴板工具、转储或存储介质没有残留。

## 验证与开发

```powershell
$checks = ".\Tests\bin\Release\net10.0\ArchiveChecks.dll"
dotnet $checks
dotnet $checks --audit-db "D:\示例库"
dotnet $checks --audit-layers "D:\示例库"
```

无参数检查只使用临时样本和软件模拟凭据。剪贴板检查使用私有内存替身。带参数的审核命令接收文件夹路径，适用于只用内置保护的库。启用了密码或硬件保护时请使用应用内完整性检查。检查输出可能包含本地文件名，请避免上传。旧目录工具包括 `--audit`、`--migrate`、`--compare`。迁移工具仅用于已复制的资料和新的空目标目录。应用内没有增量备份或覆盖恢复入口。

开发专用的 `-p:StudioProbe=true` 构建启用自动化测试入口。请只向它提供一次性样本。正式版不接受测试目录或测试视图参数。

| 源码 | 职责 |
| --- | --- |
| App.cs、NativeLoading.cs | 应用入口和运行时组件定位 |
| Core/Archive.cs、Providers.cs、TemplateFolders.cs | 角色、稿件与模板目录 |
| Core/LibraryDatabase.cs、DatabaseTransfer.cs、AssetStream.cs | 存储、读取和导出 |
| Core/LibraryProtection.cs、ProtectionJob.cs、RecoveryKit.cs | 凭据、恢复及事务切换 |
| Core/PivProtection.cs、PivSigning.cs、DatabaseSignature.cs | 硬件交互、签名与验签 |
| Core/Psd.cs、PsdLayers.cs、LayerPixels.cs、LayerBlend.cs | PSD 校验、解码和图层预览 |
| View/、Tests/ | WinUI 界面、自动化与回归用例 |

第三方组件版本见项目文件及依赖锁，许可和说明位于 `Assets`。内嵌 FFmpeg 存放于 `Codec/ffmpeg.exe.zst`，替换构建时同步校对 `Core/Imports.cs` 的摘要和许可资料。
