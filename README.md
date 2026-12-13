# kakapia

kakapia 是一款 Windows x64 桌面工具，提供截图、标注、长截图、录屏、文字识别和翻译。

解压完整便携包，运行 `kakapia.exe`。按 `Ctrl+Alt+A` 进入截图，悬停高亮窗口、单击选中，也可拖动框选或按空格选择整屏。选好后按 `Enter` 复制或 `Ctrl+S` 保存。关闭主窗口和所有浮窗后，界面进程退出，原生托盘继续等待快捷键。可从通知区域重新打开主窗口。从 [GitHub Releases](https://github.com/change12321/kakapia/releases) 下载带有 `win-x64.zip` 后缀的完整便携包。包内包含微信 OCR、PaddleOCR 和 .NET 桌面运行环境。

## 开发说明与鸣谢

kakapia 由项目作者提出需求、决定功能和体验，主要使用 AI 辅助完成代码编写、界面迭代和测试。

- [STranslate](https://github.com/STranslate/STranslate) 为翻译工作台、划词和替换翻译提供交互参考。
- [PixPin](https://pixpin.cn/) 为贴图、录屏注释和操作提示提供交互参考。
- [WeChatOcr](https://github.com/ZGGSONG/WeChatOcr) 提供微信 OCR 接入方式。微信 OCR 引擎与模型归腾讯及相关权利人所有。
- [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR)、[RapidOcrNet](https://github.com/BobLd/RapidOcrNet)、ScreenRecorderLib、ZXing.Net 和 Tabler Icons 分别用于离线 OCR、录屏、二维码识别和界面图标。
