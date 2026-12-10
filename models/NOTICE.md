# 本地 OCR 模型

数字定位与识别使用 PaddlePaddle 作者发布的 PP-OCRv4 移动版模型及 RapidAI 转换的 ONNX 文件。模型以 Apache License 2.0 分发，构建时会将两个模型和许可全文嵌入程序。[PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR) · [RapidOCR 模型清单](https://github.com/RapidAI/RapidOCR/blob/main/python/rapidocr/default_models.yaml) · [许可全文](LICENSE.txt)

| 文件 | SHA-256 | 上游版本 |
| --- | --- | --- |
| det.onnx | d2a7720d45a54257208b1e13e36a8479894cb74155a5efe29462512d42f49da9 | [PP-OCRv4 移动版检测模型](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv4/det/ch_PP-OCRv4_det_mobile.onnx) |
| rec.onnx | 48fc40f24f6d2a207a2b1091d3437eb3cc3eb6b676dc3ef9c37384005483683b | [PP-OCRv4 移动版识别模型](https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv4/rec/ch_PP-OCRv4_rec_mobile.onnx) |
