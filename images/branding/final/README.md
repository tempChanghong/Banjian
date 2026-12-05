# 班笺图标定稿 · 板中一笺

彩色标准版源自草案母版从左数第三个画板。前方是带暖白折角的琥珀短笺，后方是炭黑板面。定稿标准版和小尺寸彩色版沿用对应草案的路径及填色。主色为琥珀 `#F2B56B`，板面和正文标记用炭黑 `#171918`，内框和折角用暖白 `#F5EFE4`。

| 文件 | 用途 |
| --- | --- |
| `banjian-logo.ai` | Illustrator 2026 原生母版。标准、简化、炭黑单色、暖白单色共四个可编辑画板。 |
| `banjian-logo.svg` | 标准彩色版。 |
| `banjian-logo-small.svg` | 小尺寸彩色版，保留折角并将两条文字标记简为一条。 |
| `banjian-logo-mono.svg`、`banjian-logo-mono-light.svg` | 深浅单色版。透明间隙分隔前后两层，文字记号为镂空。 |
| `png/` | 透明彩色 16、20、24、32、48、64、96、128、256、512、1024 px。64 px 及以下用简化版，另有 256 px 简化对照和深浅单色 PNG。 |
| `banjian.ico` | Windows 图标，含 16、20、24、32、48、64、128、256 八帧。 |
| `banjian-preview.png` | 使用交付 PNG 合成的深浅底对照。小图按原始像素排版，请在图片查看器中以 100% 查看。 |

母版已重新打开。四份 SVG 均为真实矢量，外侧透明。ICO 八帧解码后的 RGBA 与交付 PNG 完全一致。彩色版本和选中草案的 SVG 路径、填色一致。重新渲染的 PNG 与草案比对时，个别尺寸存在最多三个边缘像素的抗锯齿差异。详情见 `source/validation.json`。

班笺程序使用定稿 ICO 作为应用图标，窗口标题栏使用 48 px 的简化彩色 PNG。运行时副本位于 `src/Banjian.App/Assets`，并由项目文件嵌入。草案保留在上一层目录。

重建顺序为运行 `source/build_vectors.py`、在 Illustrator 运行 `source/export-illustrator.jsx`、使用 Pillow 运行 `source/package_exports.py`。比较脚本读取上一层草案资产。
