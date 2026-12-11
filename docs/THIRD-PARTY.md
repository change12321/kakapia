# 第三方组件

本项目自身的代码与文档以 [MIT](../LICENSE) 发布。下面这些文件由他人提供，各自适用原许可，
不在本项目的 MIT 范围内。第 2 节列出的文件不随源码仓库分发。

## 1. 随包组件

| 组件 | 用途 | 许可 / 归属 |
| --- | --- | --- |
| Tabler Icons（`Assets/tabler-icons.ttf`） | 界面图标字体 | MIT |
| RapidOcrNet | PaddleOCR 的 .NET 封装 | Apache-2.0 |
| Microsoft.ML.OnnxRuntime、onnxruntime.dll | ONNX 推理 | MIT |
| SkiaSharp / libSkiaSharp.dll | 位图与绘制 | MIT |
| PP-OCRv5 模型（`Models/*.onnx`、`Models/ppocrv5_dict.txt`） | 本机文字识别 | PaddleOCR 项目（Apache-2.0） |
| ScreenRecorderLib | MP4 录制 | MIT |
| ZXing.Net | 二维码 / 条形码识别 | Apache-2.0 |
| Google.Protobuf、Newtonsoft.Json | 微信 OCR 封装的依赖 | BSD-3-Clause / MIT |
| .NET 11 Desktop Runtime | 便携版自包含运行依赖 | MIT |

图标字体的字形表在 `src/Shell/IconGlyph.cs`，换字体只需要换 `Assets/tabler-icons.ttf` 与
`IconGlyph.Family` 里的 family 名，并把映射表右列改成新字体的码位。

## 2. 不属于本项目、且不随源码仓库分发的文件

| 文件 | 归属 | 说明 |
| --- | --- | --- |
| `wco_data/`（`WeChatOCR.exe`、`mmmojo*.dll`、`Model/*.xnet` 等，约 60 MB） | 腾讯及其权利人 | 通过 [ZGGSONG/WeChatOcr](https://github.com/ZGGSONG/WeChatOcr) 的方式调用，该封装作者声明「仅供学习，勿商用」。`.gitignore` 里留了开关。 |

### 不带这些文件也能跑

`WeChatOcrEngine.Installed` 只检查 `wco_data\WeChatOCR.exe` 与 `mmmojo_64.dll` 是否存在；
不在时 `DesktopSettings.Read()` 自动把识别引擎回退到内置 PaddleOCR，设置页显示「缺 wco_data 引擎文件」，
`--verify` 会记一行「微信 OCR：跳过」而不是报错。用户想用时把 `wco_data` 目录放回程序目录即可。

## 3. 对外分发前的清单

1. 决定是否随发行包带 `wco_data`（默认建议不带，改为「自行放置」）。
2. 发行包保留本文件和 `LICENSE`。
3. 用 `scripts/Sign.ps1` 签名 `kakapia.exe`（证书放 CI secret，见 `docs/RELEASE.md`）。
4. 发行包的 SHA-256 清单随包提供（`scripts/Package.ps1` 与 CI 都会生成）。
