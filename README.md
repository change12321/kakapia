# kakapia

kakapia 是一款 Windows x64 桌面工具，提供截图、标注、长截图、录屏、文字识别和翻译。

解压完整便携包，运行 `kakapia.exe`。按 `Ctrl+Alt+A` 进入截图，悬停高亮窗口、单击选中，也可拖动框选或按空格选择整屏。选好后按 `Enter` 复制或 `Ctrl+S` 保存。关闭主窗口和所有浮窗后，界面进程退出，原生托盘继续等待快捷键。可从通知区域重新打开主窗口。完整版附带微信 OCR 和 PaddleOCR，轻量版只随包提供 PaddleOCR。两版均内置运行所需的 .NET。

- [使用与升级](docs/USER-GUIDE.md)
- [构建与打包](docs/BUILD.md)
- [发布与签名](docs/RELEASE.md)
- [第三方组件](docs/THIRD-PARTY.md)
- [版本记录](CHANGELOG.md)

本项目以 [MIT](LICENSE) 发布。

## 开发说明与鸣谢

kakapia 由项目作者提出需求、决定功能和体验，主要使用 AI 辅助完成代码编写、界面迭代和测试。

- [STranslate](https://github.com/STranslate/STranslate) 为翻译工作台、划词和替换翻译提供交互参考。
- [PixPin](https://pixpin.cn/) 为贴图、录屏注释和操作提示提供交互参考。
- [WeChatOcr](https://github.com/ZGGSONG/WeChatOcr) 提供微信 OCR 接入方式。微信 OCR 引擎与模型归腾讯及相关权利人所有。
- [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)、[RapidOcrNet](https://github.com/BobLd/RapidOcrNet)、ScreenRecorderLib、ZXing.Net 和 Tabler Icons 分别用于离线 OCR、录屏、二维码识别和界面图标。组件许可见[第三方组件说明](docs/THIRD-PARTY.md)。

## 源码目录

| 路径 | 内容 |
| --- | --- |
| `kakapia.csproj`、`App.xaml`、`Dashboard.xaml` | 构建入口、程序启动和主界面 |
| `src/Capture` | 截图、工具条、标注、长截图和录屏 |
| `src/Recognition` | 文字、表格、二维码和图片翻译 |
| `src/Translation` | 翻译工作台、服务接入、语言和划词 |
| `src/Settings` | 设置、凭证保护、工具栏配置和复制历史 |
| `src/Shell` | 图标字形表（`IconGlyph`：代号 → 实际字形） |
| `src/Diagnostics` | 功能自检和排查入口 |
| `Assets`、`Dependencies`、`Models`、`wco_data` | 界面资源、依赖和离线识别文件 |
| `scripts`、`docs` | 打包/签名脚本和说明 |
| `.github/workflows` | CI：编译、自检、打包、签名、发版 |


