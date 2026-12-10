# AirLingo third-party notices

AirLingo's application and business logic use C#/.NET 10 and Avalonia 12.1.1 (MIT), including Avalonia.Desktop, Avalonia.Themes.Fluent and Avalonia.Controls.DataGrid. Native rendering also uses SkiaSharp (MIT) and Skia (BSD).

## Translation models

The bundled OPUS-MT models are by the Helsinki-NLP / OPUS-MT authors (Jörg Tiedemann, Santhosh Thottingal and contributors). AirLingo converts the original Marian weights with CTranslate2 4.9.2 to INT8, without additional training. The original model README and **CC BY 4.0** license from each source archive are distributed inside `offline/models/<pair>/`. These archive licenses are retained even where a model-hosting website lists a different license.

- Chinese → English: [zho-eng, opus-2020-07-17](https://object.pouta.csc.fi/Tatoeba-MT-models/zho-eng/opus-2020-07-17.zip).
- English → Chinese: [eng-zho, opus-2020-07-17](https://object.pouta.csc.fi/Tatoeba-MT-models/eng-zho/opus-2020-07-17.zip).
- Japanese → English: [ja-en, opus-2019-12-18](https://object.pouta.csc.fi/OPUS-MT-models/ja-en/opus-2019-12-18.zip).
- English → Japanese: [eng-jpn, opus+bt-2021-04-10](https://object.pouta.csc.fi/Tatoeba-MT-models/eng-jpn/opus+bt-2021-04-10.zip).

Source project: [OPUS-MT](https://github.com/Helsinki-NLP/Opus-MT), [Tatoeba Challenge](https://github.com/Helsinki-NLP/Tatoeba-Challenge). [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

## Bundled inference runtime

- [CTranslate2](https://github.com/OpenNMT/CTranslate2), version 4.9.2: MIT.
- [SentencePiece](https://github.com/google/sentencepiece), version 0.2.1: Apache 2.0.
- [OpenCC Python](https://github.com/yichen0831/opencc-python), version 0.1.7: Apache 2.0. Includes OpenCC conversion dictionaries.
- [CPython](https://www.python.org/), version 3.12.16: Python Software Foundation license; portable builds from [python-build-standalone](https://github.com/astral-sh/python-build-standalone).
- NumPy 2.5.5: BSD-3-Clause and bundled numerical-library licenses; PyYAML 6.0.4: MIT.

License and copyright files shipped by these packages remain in the bundled runtime and its `site-packages/*.dist-info/` directories. Platform wheels also include their native numerical/OpenMP libraries and corresponding notices.

The Windows package includes Microsoft Visual C++ redistributable DLLs alongside the application and in the translation runtime directories, taken from the official Microsoft x64 redistributable. These DLLs remain subject to [Microsoft's redistribution terms](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files).

## Retained HY backend source (not bundled in 1.1.3)

[HY-MT1.5-1.8B](https://huggingface.co/tencent/HY-MT1.5-1.8B-GGUF) integration and its resource preparation script remain in the source repository. The current release does not distribute the Tencent model weights or the llama.cpp runtime. Previous dual-model releases included the complete Tencent HY Community License Agreement and notice in `offline/hunyuan/`.

The retained preparation script pins [llama.cpp](https://github.com/ggml-org/llama.cpp) to b13065 (MIT) and retains its license alongside prepared assets.

## Offline screenshot recognition

- [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR): PP-OCRv5 mobile text detection/recognition and PP-LCNet text-line orientation models, Apache-2.0. The ONNX exports are pinned to [RapidOCR's v3.10.0 model assets](https://www.modelscope.cn/models/RapidAI/RapidOCR/files), with SHA-256 verification in `scripts/prepare_ocr.py`. Model weights are unchanged; AirLingo implements its own C# preprocessing, geometry and decoding using the documented PaddleOCR/RapidOCR pipeline.
- [RapidOCR](https://github.com/RapidAI/RapidOCR): Apache-2.0. Copyright PaddlePaddle Authors and RapidOCR contributors. License copies are in `offline/ocr/`.
- [ONNX Runtime](https://github.com/microsoft/onnxruntime), version 1.32.0: MIT. The distribution includes its license and third-party notices in `offline/ocr/`.

OCR runs locally in a temporary worker process; no OCR service or runtime download is used.

## Offline speech recognition

- [SenseVoice-Small](https://github.com/QwenAudio/SenseVoice), by the SenseVoice/FunAudioLLM authors: the INT8 ONNX export by the sherpa-onnx contributors is pinned to [revision 2365baeacb507f821a0c8120fcee3d484dba7a07](https://huggingface.co/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/tree/2365baeacb507f821a0c8120fcee3d484dba7a07). AirLingo does not train or modify these weights. The FunASR model license is included as `offline/models/speech/SenseVoice-LICENSE`.
- [Silero VAD](https://github.com/snakers4/silero-vad): MIT. Model and license are included in `offline/models/speech/`; both recognition and VAD resources are SHA-256 checked by `prepare_speech.py` and `publish.py`.
- [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 2.0.3 (including sherpa-onnx-core): Apache-2.0. Uses ONNX Runtime (MIT) and Kaldi-native-fbank (Apache-2.0).
- [PyAV](https://github.com/PyAV-Org/PyAV) 19.0.2: BSD-3-Clause. Its platform wheels include shared FFmpeg 9.0.2 libraries (LGPL-3.0-or-later) and codec dependencies. Upstream build sources and dependency licenses: [pyav-ffmpeg](https://github.com/PyAV-Org/pyav-ffmpeg). These are dynamically linked libraries in the runtime; replacement with compatible libraries is permitted for debugging modifications under their license.
- [python-sounddevice](https://github.com/spatialaudio/python-sounddevice) 0.5.6: MIT, including PortAudio (MIT). CFFI 2.1.1: MIT; pycparser 2.23: BSD-3-Clause. Their copyright/license files remain in the runtime package directories.

Speech uses the shared Python runtime and a separate short-lived worker. Microphone capture opens an input stream only; audio/video imports decode only their first audio track. No cloud recognition service is used.
