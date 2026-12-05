# 班笺图标草案

| 草案 | 构思 | 资产 |
| --- | --- | --- |
| A · 一板多科（首选） | 炭黑画框里横置一条斜切的琥珀通知带，下方以宽窄两栏表示共用同一块板的科目。 | `banjian-board.svg`、`banjian-board-small.svg`、`banjian-board.ico`、`png/board/` |
| B · 板中一笺 | 将琥珀短笺偏置在板面前方，用暖白折角表示打开单项作业。 | `banjian-note.svg`、`banjian-note-small.svg`、`banjian-note.ico`、`png/note/` |

两案共用炭黑 `#171918`、琥珀 `#F2B56B`、暖白 `#F5EFE4`。色值取自主窗口和整板视图。炭黑板框属于标志本体，标志外侧透明。在班笺深色板面上，识别主要依靠琥珀带和暖白栏。

`banjian-icon-drafts.ai` 是 Illustrator 原生 RGB 母版，含四个可编辑画板。两案各有标准与小尺寸版本。小尺寸的 A 省去内栏文字标记并加宽分隔。小尺寸的 B 将两条文字标记合为一条。

- 透明 PNG 为 16、20、24、32、48、64、128、256、512、1024 px。64 px 及以下使用各自的简化版，另有 256 px 简化对照图。
- 两个 Windows ICO 各含 16、20、24、32、48、64、128、256 八帧。已解码并与对应 PNG 逐像素比对。
- `banjian-icon-drafts-preview.png` 使用实际 PNG 合成。上部显示白底和真实板面底色，下部的小图按原始像素排版。

本次为设计评审用素材。程序接入和最终定稿另行处理。

重建流程为运行 `source/build_vectors.py`，在 Illustrator 运行 `source/export-illustrator.jsx`，再用 Pillow 运行 `source/package_exports.py`。
