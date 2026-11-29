# 班笺 Banjian

班笺是面向教室一体机的原生作业板。本目录为 Avalonia 和 .NET 10 的离线原型。作业、通知、班级和走班名称均为合成样例。

## 运行

Windows x64，开发依赖 .NET 10 SDK。从本仓库目录运行：

```powershell
dotnet build Banjian.sln -c Release
dotnet run --project src/Banjian.App -c Release
```

默认本机资料保存在当前 Windows 用户的应用数据目录下的 `Banjian`。可以传入 `-- --profile .artifacts/manual-profile` 使用独立目录。程序每个资料目录只打开一个实例。F11 切换全屏，Esc 先退出当前详情或快录。窗口化支持最小化、最大化／还原和关闭。

试用一次四科快录。在物理行核对去向为走班 A 组，然后核对并提交。模拟服务保存数据后故意丢失物理一科的响应，班笺显示「待核实」。关闭并重开后，从「查看提交结果」按同一个编号核对。核对只查本地模拟服务的原记录。

## 参考的 NPClassworks 行为

- [深色主题](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/plugins/vuetify.js) 的炭绿底、卡面、前景和琥珀强调色。
- [大屏设置](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/utils/screenDisplaySettings.js) 按可读卡片宽度计算自动列数。班笺用 Avalonia DIPs，在一至三列之间切换。
- [大屏草稿](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/utils/screenHomeworkDraft.js) 按原屏和原对象隔离，读坏文件时保留原文件。班笺的四科新增原型按学校、学期、屏和板面日期隔离，并在每份草稿中保存目标空间。
- [大屏发布队列](https://github.com/tempChanghong/NPClassworks/blob/fd083de0362e7105e41d7b14f1049e21b1b127b8/src/utils/screenPublicationQueue.js) 的原请求编号、可恢复待核实状态。班笺在发送前先写原编号并按科核对回包。

## 验收

```powershell
dotnet run --project tests/Banjian.Checks -c Release
dotnet run --project tests/Banjian.WindowsChecks -c Release -- .artifacts/windows-checks
```

Windows 检查会打开短时的专属原型窗体，以隔离配置运行，用真实的 Avalonia 按钮自动化入口并渲染窗口图。测试包含宽窄窗、同窗详情、四科草稿、重开、原回执和三键。软键盘遮挡测试为模拟输入区，物理触摸和真实中文软键盘应在学校设备上补验。

性能对照使用当前 NPClassworks PWA 的默认高效模式。在同一台 Windows 10 22H2 一体机上让两个客户端显示同样的作业和通知，保持相同缩放与工作负荷。记开机后冷启动到正文可读、常驻半小时合计私有内存和 CPU、滚动长卡及四科录入时间。PWA 分别记录浏览器原本关闭和已打开时的开销。可以另外在课件和 NPEduTools 打开时观察掉帧与焦点。校内数据接入、设备授权与签名分发另行联验。
