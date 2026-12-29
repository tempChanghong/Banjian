# 班笺 Banjian

班笺是面向教室一体机的原生作业板，使用 Avalonia 和 .NET 10。启动时可以试用合成作业，也可以连接 NPClassworksKV，在同一张板上查看真实作业和学校通知。

当前预览版本为 [27H1Pv2 · Airs（風）](docs/release-27h1pv2-airs.md)，发行参数为 `-Version 1.1.0-p.2 -WindowsVersion 1.1.0.4`。

## 运行

Windows x64，开发依赖 .NET 10 SDK。从本仓库目录运行：

```powershell
dotnet build Banjian.sln -c Release
dotnet run --project src/Banjian.App -c Release --no-launch-profile
```

班笺随应用内置 [MiSans 4.009](src/Banjian.App/Assets/Fonts/MiSans/SOURCE.md) 的 Medium、Demibold 和 Semibold。教室电脑无需安装字体，离线启动也能使用。品牌和时钟优先使用本机 Century Gothic，缺少时使用 Segoe UI。

首次构建会下载小米官方 MiSans.zip（约 217 MiB），校验后缓存到仓库下的 .tools/misans-4.009/MiSans.zip。离线构建可提前放入同一版本的压缩包，或通过环境变量 MiSansArchive 指定压缩包的绝对路径。构建时会校验压缩包及各字重的 SHA-256。发布时请保留随包的字体许可和来源说明。

默认本机资料保存在当前 Windows 用户的应用数据目录下的 `Banjian`。可以传入 `-- --profile .artifacts/manual-profile` 使用独立目录。程序每个资料目录只打开一个实例。F11 切换全屏，Esc 先退出当前详情或快录。窗口化支持最小化、最大化／还原和关闭。

首页默认用无衬线整板。空板、单科和多科共用一幅画布，多科之间共用分隔线。优先按已有字号和实际字形测量全文。过长的单科会标出「预览 · 阅读全文」，科目仍排不下时可手动翻页。录入在同一窗口的板中板打开。可用独立试用资料比较整板与此前的行列版式。

```powershell
dotnet run --project src/Banjian.App -c Release --no-launch-profile -- --profile .artifacts/preview-spread
dotnet run --project src/Banjian.App -c Release --no-launch-profile -- --board-layout ledger --profile .artifacts/preview-ledger
```

从 NPEduTools 打开班笺时，点「返回自习」离开受控窗口。只读窗口只显示宿主交给它的作业和通知。若借用的是已打开的桌面班笺，结束自习后桌面窗口仍保留。四种启动方式和复查步骤见[自习联动与回归记录](docs/native-preview-04.md#第九轮--自习联动与回归)。

首次启动可连接学校，或选「本机演示」试用。进入板面后点「录入作业」即可打开与学校共用的快速录入表单。样例板上，数学自动选中行政班，物理需选择走班 A 组或 B 组。样例只保存本机草稿。旧演示的草稿会在首次打开新版样例工作区时导入，原文件仍可留作备查。连接学校后，同一表单使用学校的去向和草稿。

## Windows 发布候选

[Windows 安装与打包](docs/windows-packaging.md)记录了自包含安装包、同源便携包、SHA-256、覆盖升级和回退的步骤。候选用同一 Windows 用户验学校绑定、草稿和待核对编号，配套 KV 由 `tests/kv-receipt-baseline.txt` 固定。

## Visual Studio 2026 调试

用普通用户打开 [Banjian.sln](Banjian.sln)，选择 **Debug / Any CPU**，在启动下拉菜单选场景后按 **F5**。需要 .NET 桌面开发工作负载和 .NET 10 SDK。若只看到项目名，请检查是否启用了多项目启动配置。

| 共享配置 | 适合调试的流程 | 数据范围 |
| --- | --- | --- |
| 本机调试（默认） | 离线录入、数学行政班、物理走班与同窗修改，禁用学校发布 | 构建输出下的 `vs-profile/entry-preview` |
| 04.1 离线样片 | 切换教师和只读视角，查看分栏、字号与动效 | `%LOCALAPPDATA%\Banjian-Preview-04` |
| 学校首登 | 从连接学校页开始，保存连接后按正常启动流程恢复 | 仓库下的 `.artifacts/visual-studio-debug/school`，跨构建保留 |
| 学校联调 | 沿用原有联调资料，直接进板面，可连接测试学校和发布作业 | 构建输出下的 `vs-profile/spread` |
| Ledger 调试 | 本机行列布局对照 | 构建输出下的 `vs-profile/ledger` |
| 自习只读检查、自习编辑检查 | 运行模拟宿主的窗口检查，可在阅读、录入和撤权时下断点 | 仓库下的 `.artifacts/visual-studio-debug/checks`，按场景保存截图 |

学校首登与学校联调会实际访问所连接的服务，请使用测试学校。两项自习检查由 `Banjian.WindowsChecks` 启动，窗口默认隐藏，结束后查看控制台及输出目录。真实自习入口需要宿主通过标准输入传入会话，直接给 App 追加自习参数无法模拟该流程。

命令行的 `dotnet run` 默认也会选第一个启动配置。运行上面的正式资料或自选资料命令时保留 `--no-launch-profile`。

## 学校作业板

支持通知回执的学校会在实时数据中标记 `banjianNoticeDelivery: true`。班笺只上报收到和展示。主窗口每秒检查一次，通知栏标题、板内通知或通知中心正文在前台可见时才计展示，不要求手动确认。离线缓存和演示数据不产生回执。上报失败不影响作业，下次成功刷新后重试仍有效的版本，退出后不补传历史展示。部署前请先完成 KV 的 `20261230000000_banjian_notice_delivery` 迁移。

在原班为班笺分配一个独立的大屏账号，然后在演示板面底栏点「连接学校」。填写 HTTPS 后端根地址、学校代码、大屏账号和 PIN。网页大屏已停用。旧账号仍被占用时，请管理员核对原设备和本机草稿后处理，班笺不会自动解绑。连接成功后，可通过底栏「课堂工具 → 学校接入」查看连接设置。

班笺通过 KV 大屏接口原生登录，不接管网页值守心跳和远程命令。KV 决定行政班和适用走班范围，并按板面日期返回作业。底栏可切日期，通知仍显示当前有效的内容。默认「一页全文」优先尝试将当天作业同屏，过长的作业和通知有同窗原文入口。紧急通知优先。

班笺每次启动进入「一页全文」，右上角切换「远观」。底栏「显示设置」提供远观字号「标准」与「加大」，并可独立切换全屏。字号偏好随本机资料保存。在远观模式下，有空间时重要或紧急通知的首个完整句子可与作业同板，适合看清关键行动；原文仍可从通知入口打开。

点作业卡右上角的回溯钟，可在同窗查看这项作业的当前版和班级或走班可见的历史版本。版本操作只读。录入预览和本机演示中的铅笔与整卡点按进入同一修改表单。

Windows 以当前用户的 DPAPI 分别保护会话和学校作业副本，PIN 不落盘。断网重启时，班笺可先显示所选日期上次同步的作业和同步时间，后台自动重连，也可点「重试同步」。副本按学校时间保留今天及前六个自然日，只包含成功读取过的日期。升级前没有保存的作业需联网读取一次。学校返回空板时会替换旧副本，换班、换学期、凭据变更或解绑后不再使用原副本。

学校通知和跨日需带清单最多沿用五分钟，已过期的通知会提前撤下。学校作业副本可用于本机编辑和展示，不能直接提交到学校、确认发布结果或代替联网核对。绑定失效时清空学校板面，并提供「重新连接」。

如果网关返回无法核实来源的权限错误，班笺会隐藏学校作业、暂停向学校写入，并保留加密副本。重启后仍需先核实会话和板面班组范围。核实期间可以在本机录入和展示。恢复后，仅重新使用范围完全匹配的缓存日期，旧缓存缺少范围记录的日期需重新同步。

### 长时间断网与恢复

已在当前 Windows 用户下成功登录的大屏，冷启动时直接读取保存的学校绑定和科目、走班目录。没有目录时可用临时科目先录入，联网后选定真实科目和班级，再点「带入」。已明确撤销的绑定、已停用的发布权限和首次登录不适用。

同一登录会话下，跨日后从底栏「草稿」或「待处理」找回临时作业，打开后回到原日期。恢复学校目录后，在正文上方核对本机内容和目标班级。同科有多个走班时需自行选班。目标已有内容时可点「查看两份内容」并排核对，不能直接覆盖。科目缓存损坏时仅可在本机录入，学校明确停用时不开放临时录入。

「在本机展示」把这一天的作业保存到本机并标为「仅本机」，重启仍在。本机草稿和展示独立保存，不随学校副本过期。修改草稿后点「更新本机展示」才会改变大屏。撤下本机展示保留草稿，不会删除学校作业。

联网后打开原科目和班级，点「核对发布」。左右核对本机与学校作业后可以「保留本机并收起」「撤下本机」或「追加发布」。追加前再次读取当天作业，有变化时需重新确认。两次读取与写入之间没有服务端事务锁。若提示待核实，按原编号查回执，切勿重录。详见[预览版说明](docs/release-27h1apv2-airs.md)。

### 录入学校作业

KV 支持按原编号读取回执时，已绑定大屏可以在底栏打开「录入作业」。选科目和一个目标，输入正文，并按需补填选做、需带和携带日期。当前日期和去向会显示在表单上，可以直接点「保存作业」。提交后显示已保存、待核实、未发送或未保存，教师确认由原有大屏流程处理。

草稿按服务器、学校、学期、绑定、日期、科目和目标保存。断线可继续编辑已有范围的草稿。提交前重新核对学校范围并保存每条原编号。超时后重开仍可点「核对原操作」；这是只读查询。需要再次发送时，由操作者发起，同一条沿用原编号和原内容。旧版 KV 继续提供只读板面。

### 修改学校作业

断网时，点有明确班组的作业卡即可从本机副本开始修改。草稿不会自动上屏。确认在本机展示后，原卡标为「仅本机修改」。联网后点「刷新原作业」，核对差异后再点「保存修改」，班笺不会自动提交。若学校已有新版，板面显示学校新版，本机修改仍保留在草稿中。旧版缓存缺少班组标识，升级后需成功同步一次，才能在断网重启后从这些作业卡发起修改。

已展示的本机修改会同步更新底栏和需带清单。其他日期的清单只替换能确认原作业、班组与版本的提醒。联网切换日期时，即便先显示缓存，打开修改草稿也会核对原作业。

KV 支持修改回执且当前大屏只有一个明确可修改的去向时，点整张作业卡或右上角的铅笔可打开原作业。表单显示原班组，点「保存修改」提交。保存结果待核实时，原作业和去向进入回执核对，其他作业可以继续修改。在底栏点「核对修改」，有一笔时直接打开，有多笔时按日期、科目和班组选一笔，再按原编号查回执。查不到原回执时可手动按原编号再发。学校作业已有新版时，班笺逐项比较正文、选做、需带与携带日期。默认保留只在一边改过的内容，两边都改成不同内容的项目由老师选择。点「应用到草稿」后，仍需单独点「保存修改」。

收起未发送的修改后，可从底栏「修改草稿」回到原日期和班组。待核对与未发送并存时，底栏显示「待处理修改」，列表逐笔标明状态。断网重开可继续编辑原草稿，联网后点「刷新原作业」，确认原作业仍可修改后再手动保存。原作业撤下或原班组不再允许修改时，草稿可只读查看和复制。草稿仅在原学校、学期和大屏绑定范围内可见。

学校更改作业日期、科目或移出原班组时，班笺保留可复制的原稿，请收起后从板面重新选择。只有同一范围内的版本变化才会进入逐项比较。

查询修改、删除和恢复回执时，班笺核实大屏会话及原操作范围，无需等待科目目录。遇到编号冲突，请查原回执并人工核对学校作业。同编号的回执无法证明本机这份内容已保存，班笺不会自动重发。若学校将请求识别为已停用的网页大屏，请联系管理员检查代理设置。只有学校明确返回回收记录过期或本机已到清除时间，才会提示已过恢复期限。

清理未发送的修改时，可在板中板底部点「放弃本机草稿」。确认栏显示原日期、科目和班组，默认聚焦「保留草稿」，Esc 返回编辑。点「确认放弃」只清理该去向的本机草稿，待核对的发送记录继续从底栏查询回执。

### 删除和恢复学校作业

学校启用作业回收站后，点开要删除的那条作业，在编辑面板底部点「删除作业」。无需先改正文。核对日期、科目、班组和原文后，点「移入回收站」。只移走指定班组的学校版本，未提交的本机修改会保留。教师发布或确认过的作业、多个行政班共用的走班组请由教师处理。

删除后可立即点「撤销删除」，也可从底栏「更多 → 作业回收站」恢复到原日期和班组。按北京时间在删除次日 00:00 清除，即使删除的是明天的作业，也要在今晚午夜前恢复。学校已有新作业时，请并排核对后选择「保留现有，单独恢复」或取消。核对期间若内容变化，须重新确认。相同作业不重复恢复。

删除和恢复需要联网。若回包中断，从「更多 → 回收站 · 结果待核对」查原回执。重启联网后班笺也会尝试查询，不会自动重发删除或恢复。暂未查到回执时请先核对学校当前作业，原请求仍可能在途中。

学校服务支持合并查询时，班笺只为允许管理的班组显示删除入口，并统一读取这些班组的回收记录。旧版服务仍按班组查询。部分班组无法核对时会显示提示。

作业板和合并回收站每页最多 100 条，单次最多读取 20 页。支持分页版本的服务在翻页期间发生内容变更时，班笺会丢弃已读部分，从第一页重新读取一次。若数据持续变化，本轮刷新失败，不展示拼接结果。

## 参考的 NPClassworks 行为

- [深色主题](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/plugins/vuetify.js) 的炭绿底、卡面、前景和琥珀强调色。
- [大屏设置](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/utils/screenDisplaySettings.js) 按可读卡片宽度计算自动列数。班笺用 Avalonia DIPs 和实际字形度量选择排布，内容多时保留全文入口。
- [大屏草稿](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/utils/screenHomeworkDraft.js) 按原屏和原对象隔离，读坏文件时保留原文件。班笺按学校、学期、屏和板面日期隔离草稿，并在每份草稿中保存目标空间。
- [大屏发布队列](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/utils/screenPublicationQueue.js) 的原请求编号、可恢复待核实状态。班笺在发送前先写原编号并按科核对回包。

## 验收

```powershell
dotnet run --project tests/Banjian.Checks -c Release
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/windows-checks-spread spread
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/windows-checks-ledger ledger
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/windows-checks-local --entry-local
```

### 自动回归与 KV 联验

`Banjian checks` 在发往 `main` 的 PR 和 `main` 推送上运行。Windows 作业构建 Release，并检查核心逻辑、草稿与去向、原回执、通知阅读和键盘避让。需要交互式 Windows 会话，缺少桌面或任一检查失败时，作业失败。相同命令可以用 PowerShell 7.2 或更新版本在本机运行。

```powershell
./tests/Invoke-BanjianChecks.ps1 -EvidenceDirectory .artifacts/windows-ci
```

`Banjian KV receipt integration` 进入默认分支后，可在 Actions 中手动运行。原编号回执、作业历史和修改作业分别在独立的 Windows 作业中运行，各自保留报告。每个作业从 `tests/kv-receipt-baseline.txt` 读取 KV 完整提交号，使用该版本的迁移和锁定依赖。提交尚未发布到 KV 远端时，检出会明确失败。要在发布前本地验证，准备同一提交的干净 KV 工作树，用 Node.js 22 和 pnpm 10.33.0 安装锁定依赖，并提供 PostgreSQL 17 的 `bin` 路径。运行时会创建独立的环回 PostgreSQL 和 HTTPS 服务。

```powershell
$kv = 'D:/CodeProjects/NPEP/NPClassworksKV'
$commit = (Get-Content tests/kv-receipt-baseline.txt -Raw).Trim()
pnpm --dir $kv install --frozen-lockfile --config.node-linker=hoisted
./tests/Invoke-KvReceiptChecks.ps1 -KvPath $kv -KvCommit $commit `
  -PostgresBin 'C:/Program Files/PostgreSQL/17/bin' -EvidenceDirectory .artifacts/kv-ci
```

每次使用新的证据目录。原编号联验先读全 21 个以上教学空间，再分别启动两个客户端进程。第一进程发布作业并丢失回包，第二进程离线重开后只查一次原编号，确认无再次提交、数据库仅保留原记录。实体触屏、原生中文键盘和讲述人仍需现场验收，动效帧率也保留实机测量。

在同一命令追加 `-HomeworkHistory` 并使用新的证据目录，可单独验证真实学校作业版本读取、走班范围和切换作业后的原窗口回焦。

追加 `-HomeworkEdit` 可验证真实学校作业修改。联验覆盖两笔跨日期修改已入库但回包丢失、重开后逐笔按原编号查回、找回未发送的草稿、原作业撤下后只读保留，以及版本冲突后合并新旧内容。验证同一基线下尚未提交的配套 KV 修改时，可显式追加 `-AllowWorkingTree`。

在 `-HomeworkEdit` 后同时传入 `-LegacyKvPath` 与 `-LegacyKvCommit`，可验新版回包丢失后降级再恢复的流程。准备两份依赖已装好、提交固定的 KV 检出目录。用新版迁移独立的 PostgreSQL 测试库，再让新旧实际路由轮流接管同一个 HTTPS 地址。班笺在同一窗口中保留原编号及草稿，默认旧 KV 不支持修改回执，恢复后按原编号查询一次。若旧 KV 已支持回执（如 1e0fd04），另传 `-LegacyKvSupportsEditReceipts`，验证降级期间可按原编号核对，恢复新版后仍能读取。两条路径均要求隔离库中只有一次修改记录。

作业回收站联验单独使用 `-HomeworkTrash`，指定包含回收站迁移和接口的干净 KV 工作树及其完整提交号。脚本仅在隔离环境中打开回收站，测试大屏发布、删除、按编号查回执、同科新增后的核对恢复，并验证两条作业都在板面上。旧版回执基线不包含这些接口。

### 百叶流离线回放

在交互式 Windows 上对比当前班笺与百叶流试验版。回放使用独立的本地样本，分别生成两种窗口尺寸的原生截图与 `replay.json`。

```powershell
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/leaf-flow/replay --leaf-flow
```

报告记录首屏全文数、预览数、总页数、从首屏到全文的操作步数估算，以及排版计算用时。

可以用 `--leaf-modes` 替换回放命令末尾的 `--leaf-flow`，对比「一页模式」与「适应模式」。一页模式先尝试完整排版，最低用 18 DIP 正文。容量不足时优先保留科目和截止信息，提供全文入口。连这些信息也放不下时，页码明确标出「一页放不下」。18 DIP 是离线试验值，教室可读性需要实机验收。

Windows 检查会打开短时的专属原型窗体，以隔离配置运行，用真实的 Avalonia 按钮自动化入口并渲染窗口图。检查包含 1280×720 DIP 六科样例全文同屏、超长作业同窗详情、草稿重开、旧本地记录导入和窗口三键。模拟丢回包和按原编号核对由核心检查与隔离 KV 联验覆盖。软键盘遮挡测试为模拟输入区，物理触摸和真实中文软键盘应在学校设备上补验。

作业与通知联验使用独立的回环 PostgreSQL 库 `npclassworks_test_banjian_*`，先用 KV 应用其数据库迁移。为专用输出目录准备仅用于本次验证的 `key.pem` 和 `cert.pem`，证书需要包含 `IP:127.0.0.1`。将新库的连接串和本轮独立 JWT 密钥传给下列 fixture。Windows 测试只信任 fixture 文件所指定的回环证书。

```powershell
node tests/serve-kv-notices.mjs ../NPClassworksKV .artifacts/notice-validation
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/notice-validation/windows --notices .artifacts/notice-validation/fixture.json
```

要验真实录入，用支持原编号查询的 KV 启动同一回环 fixture，末尾加 `--entry`，然后执行 Windows 检查的 `--entry` 入口。交互式 Windows 10 来宾设 `BANJIAN_NATIVE_KEYBOARD=1` 时，还会用已安装的微软拼音打开系统触摸键盘并验中文上屏与遮挡。

```powershell
node tests/serve-kv-notices.mjs ../NPClassworksKV .artifacts/entry-fixture --entry
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/entry-validation --entry .artifacts/entry-fixture/fixture.json
```

性能对照使用当前 NPClassworks PWA 的默认高效模式。在同一台 Windows 10 22H2 一体机上让两个客户端显示同样的作业和通知，保持相同缩放与工作负荷。记开机后冷启动到正文可读、常驻半小时合计私有内存和 CPU、滚动长卡及四科录入时间。PWA 分别记录浏览器原本关闭和已打开时的开销。可以另外在课件和 NPEduTools 打开时观察掉帧与焦点。校内数据接入、设备授权与签名分发另行联验。
