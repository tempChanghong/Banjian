# 班笺 04.1 · 第一轮原生样片

在 Windows 上从仓库根目录运行，需 .NET 10 SDK。

```powershell
dotnet run --project src/Banjian.App -c Release -- --preview-04
```

`--preview-04` 只能单独使用。常规启动仍打开原版。样片使用离线客户端、固定的板日期与时钟，草稿和本机修改保存在独立的 `%LOCALAPPDATA%\Banjian-Preview-04` 下。切换教师和只读仅用于演示，不代表学校授权。录入不会发送到学校。

## 建议试用顺序

1. 看整板。左侧两条数学，右上物理实验 A、B 班，右下化学和语文。用贯通的细线分区，学科标题右侧留给截止时间。中文优先使用 MiSans Normal，品牌和数字优先使用 Century Gothic，缺字回退至系统字体。本次未随包分发字体。
2. 点第一条数学正文，看更正和选做，再返回。焦点应回到原条目。点第二条的铅笔，修改并保存，确认第一条保持原样。再试物理实验 B 班，核对录入对象。化学仅有需带事项，不提供作业修改按钮。
3. 切到只读，检查铅笔及录入入口，打开学校通知和需带清单，均可在主窗返回。切回教师，试用录入和草稿。切换整板与远观时正文有 190 毫秒的轻微淡入，关闭动画后直接切换。
4. 缩小窗口并试用键盘。远观或可用板面不足时改用单列滚动。小窗阅读保留顶部退出入口，避免占用两排操作区。核对键盘遮挡后仍能收起录入层。

本轮固定四个学科区和六条样例，用于核对视觉、命中位置与操作路径。长文本可滚动查看。通用分区、真实学校数据、任意条数的远观分页和教室后排可读性另行验收。

## 五项优先问题的修复前记录

`--review-baseline` 使用模拟请求、临时资料目录和受控输入。运行成功表示已采集观察值。修复后应按下表的目标验证，避免把旧行为固定为通过条件。

| 编号 | 第一轮观察 | 下一轮验收目标 |
| --- | --- | --- |
| 01 | 预设为甲校，手动填乙校后选择使用检测结果，请求仍指向乙校 | 当前学校、显示地址、实际请求目标一致 |
| 02 | 切换学校后账号和 PIN 仍保留，本次未自动发送请求 | 跨校不沿用原校凭据 |
| 03 | 录入区仅余 340 DIP，选中语文时确认重发，实际按原编号重发数学。确认提示未指明科目和去向 | 确认前能核对原作业和对象，重发仍使用原编号与原去向 |
| 04 | 模拟草稿写盘失败，宿主输入流关闭后班笺仍退出。宿主保存提示仅核对源码 | 按要求退出，宿主只在确认写盘成功时提示已保存，联测失败分支 |
| 05 | 同一作业更新到第 2 版，阅读位置保持在 320，缺少更新提示 | 保留阅读位置，告知更新并提供从头查看入口 |

## 复查

在已登录的 Windows 桌面运行。每次生成新的证据目录。先执行常规检查，再分别采集样片、优先问题及旧版排版对照。

```powershell
$evidence = Join-Path $env:TEMP ("banjian-04-" + [guid]::NewGuid())
pwsh -NoProfile -File ./tests/Invoke-BanjianChecks.ps1 -EvidenceDirectory "$evidence/suite"
dotnet build Banjian.sln -c Release
$env:BANJIAN_WINDOWS_CHECKS_CLOAK = '1'
dotnet run --project tests/Banjian.WindowsChecks -c Release --no-build -- "$evidence/native" --preview-04
dotnet run --project tests/Banjian.WindowsChecks -c Release --no-build -- "$evidence/baseline" --review-baseline
dotnet run --project tests/Banjian.WindowsChecks -c Release --no-build -- "$evidence/leaf" --leaf-flow
```

- 样片检查输出 `result.json` 和截图。150% 缩放下，820×540、1280×720、1366×768、1500×900 和 1700×936 的原始样例同屏显示六条。600×420 和 420×280 检查滚动与退出。340 DIP 键盘遮挡由程序模拟。
- 优先问题输出 `baseline.json` 和截图。未连接真实学校，未做宿主联调、实体触屏或教室远距离验收。
- 旧版 18 条清单对照为一页、一个节选。另一个独立用例 `multi-long-readable` 在 1280×720、150% 缩放下未通过。基线 `3642751` 和本轮均为一页五条完整、一条节选，原断言要求两页无节选。保留原断言，留待通用排版阶段处理。
