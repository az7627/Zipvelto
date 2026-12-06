# Zipvelto

Zipvelto 是一款面向 Windows 11 的桌面压缩包管理器。界面采用 Fluent Design，跟随系统的深色、浅色和强调色设置。

从 [GitHub Releases](https://github.com/az7627/Zipvelto/releases) 下载 x64 或 ARM64 的 `setup.exe` 安装程序。安装程序包含 .NET 运行时和 7-Zip 引擎，自动为当前 Windows 用户创建开始菜单快捷方式及资源管理器右键菜单。

## 功能

- 浏览、筛选、校验压缩包，解压全部或所选项目。可以拖入压缩包打开，或拖入多个文件和文件夹新建压缩包。
- 创建 7z、ZIP、TAR、TAR.GZ、TAR.XZ、TAR.BZ2、GZIP、XZ、BZIP2 和 WIM。还可读取 RAR、CAB、ISO 等 7-Zip 引擎支持的格式。单卷 7z 和 ZIP 支持添加和删除项目。
- 可选压缩级别、算法、7z 字典和固实块大小、AES-256 加密、7z 文件名加密和分卷。解压分卷时打开首卷，例如 `资料.7z.001`。
- ZIP 加密密码使用 ASCII 可打印字符，7z 密码也支持中文。
- 压缩使用 7-Zip 的多线程编解码能力。解压时，ZIP 的独立文件和 7z 的独立数据块最多可分 8 路并行。自动模式对小压缩包直接使用引擎，减少启动开销。其他格式的并行度由编解码器决定。

## 智能解压

| 压缩包 | 选定位置中的结果 |
| --- | --- |
| `示例.zip` 里只有 `项目/` 一个顶层目录 | `项目/…` |
| `示例.zip` 里直接放了 `a.txt`、`b.txt` | `示例/a.txt`、`示例/b.txt` |
| 顶层有多个目录，或同时有文件与目录 | 在 `示例/` 中保留原来的层级 |

同名目标会自动加上 `(2)` 等后缀。输出面板也可选择直接解压或始终新建同名文件夹。
单文件 GZIP 按压缩包文件名去掉扩展名来命名解出的文件，从而在不同语言的 Windows 系统上得到一致的文件名。

## 资源管理器右键菜单

安装后，在 Windows 11 中右键一个压缩包，并在“显示更多选项”中展开“Zipvelto”。同一个子菜单包含打开、校验、智能解压、解压到当前位置、解压到同名文件夹、选择解压位置和压缩命令。

右键普通文件或文件夹时，“Zipvelto”只显示适用的压缩命令。快速压缩遇到同名目标时会加数字后缀。支持的压缩格式也会在 Windows 的“打开方式”中列出 Zipvelto。

右键发起压缩、解压或校验时会显示独立任务窗口。需要参数的命令会先显示设置对话框。进度显示处理量、文件数、耗时、估算速度和剩余时间。

在 Zipvelto 窗口顶部打开“设置”，勾选要显示的命令并保存。全部取消勾选可以隐藏子菜单。升级会保留勾选项，卸载会移除右键菜单和“打开方式”注册。

## 构建和发布

需要 Windows、PowerShell 7 和 .NET 10 SDK。

```powershell
./scripts/Build-Package.ps1 -Architecture x64 -SmokeTest
./artifacts/Zipvelto-win-x64-setup.exe
```

打包脚本会下载固定版本的 7-Zip 和 Inno Setup 编译器，并校验 SHA-256。安装程序与对应的校验文件位于 `artifacts/`。第三方许可证见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

向 GitHub 推送标签后，Actions 会分别在 x64 和 ARM64 的 Windows 运行器上构建安装程序，通过归档测试后发布。手动运行分支上的工作流可执行安装、菜单命令、升级和卸载测试。也可在用于测试的 Windows 用户环境里运行 `scripts/Test-Installer.ps1`。以 `-alpha.<数字>` 或 `-beta.<数字>` 结尾的标签会标记为预发布，其他标签发布为正式版。

```powershell
git tag -a v0.2.0-beta.1 -m "Zipvelto v0.2.0-beta.1"
git push origin v0.2.0-beta.1
```
