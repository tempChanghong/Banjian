# 班笺 Windows 安装与打包

班笺的 Windows x64 发布目录包含 .NET 运行时、应用组件和仓库许可证。管理员将应用安装到 `%ProgramFiles%\Banjian`，日常由普通 Windows 用户从开始菜单启动。安装可选创建桌面快捷方式。该目录也符合 NPEduTools 寻找受控自习窗口的路径约定，应用 EXE 与 DLL 须放在同一目录。

## 生成验收安装包

在 Windows 上使用 PowerShell 7.2 或更新版、.NET 10 SDK 和 Inno Setup 7.1.0 或更新版。打包脚本从指定的干净 Git 工作树确认源码提交。每次使用新的输出目录。

```powershell
./scripts/New-BanjianSetup.ps1 -Version '1.0.0-rc.1' -WindowsVersion '1.0.0.1' `
    -OutputDirectory '.artifacts/windows-pilot/rc1' -IsccPath $iscc -UnsignedCandidate
```

`Version` 用于安装界面与产物文件名，`WindowsVersion` 同时写入 Windows 文件版本和应用程序集版本。两者前三段一致，通过第四段区分同一预览系列内的升级顺序。`-SourceDirectory` 可指定另一个干净的班笺工作树，用同一安装规则复现基线。需要同时生成便携 ZIP 时，追加 `-IncludePortable`。签名构建使用 `-SignToolPath`、`-SigningThumbprint` 和 `-TimestampUri` 代替 `-UnsignedCandidate`，从 Windows 证书存储选择证书，并核对 Authenticode 签名与时间戳。安装器、自解包副本和卸载器都由 Inno 签名，便携 ZIP 中班笺 EXE 使用同一证书。

输出目录包含 Setup、可选 ZIP、`banjian-release.json` 和 `SHA256SUMS.txt`。清单记录实际 Git 提交、文件版本、签名状态、安装脚本散列，以及关键运行文件和产物的 SHA-256。签名时间和安装器构建元数据由工具链生成，交付时使用本次实际产物的散列。无签名候选用于隔离验收。

## 升级、回退与卸载

在同一台 Windows x64 设备上覆盖安装较新版本。安装器沿用原产品登记与位置。同版本可覆盖安装用于修复。日常升级前先关闭所有 Windows 会话中的班笺，包括从 NPEduTools 自习打开的只读窗口。需要明确回退时，由管理员在确认资料可由目标版本读取后，用 `/ALLOWDOWNGRADE` 启动旧版安装器。

在 Windows 设置中卸载 Banjian。安装、覆盖、回退与卸载均保留各用户的 `%LOCALAPPDATA%\Banjian`，学校会话仍由原 Windows 用户的 DPAPI 解密。验收时用同一普通账号核对冷启动、覆盖、回退、卸载后重装，以及连接和草稿是否可继续使用。

## NPDownloader 静默安装约定

使用软件中心现有的中文静默参数组 `/VERYSILENT /SP- /LANG=chinesesimplified /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /NORESTARTAPPLICATIONS`。首装使用默认位置，升级可传与登记位置一致的 `/DIR`。安装涉及整台电脑，需管理员权限。静默参数会隐藏安装向导，Windows 仍可能要求提权。

产品登记为 HKLM 64 位视图下的 `Software\Microsoft\Windows\CurrentVersion\Uninstall\NovarkPower.Banjian.Machine_is1`。安装后通过登记路径、`Banjian.App.exe` 的四段文件版本和发行清单中的哈希核对结果。主程序、应用程序集、核心程序集或关键 .NET 运行时文件被占用时，安装器会在写入或卸载前拒绝操作。调用方可加 `/LOG` 保留拒绝原因。

在安装位置空闲的隔离 Win10 22H2 虚拟机中，以管理员身份运行下列验收。两份候选包各自保留同目录的 `banjian-release.json`。用新的证据目录保存结果。

```powershell
./tests/Test-BanjianSilentSetup.ps1 -OlderSetup '<旧版安装包>' -NewerSetup '<新版安装包>' `
    -EvidenceDirectory '<新证据目录>'
```

NPDownloader 的 Banjian 卡片支持安装、升级和核对本机。需要在构建下载器时指定 Banjian 的 HTTPS 签名安装清单。打包产出的 `banjian-release.json` 用于核对构件和生成签名安装清单。
