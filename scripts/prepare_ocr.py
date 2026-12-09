#!/usr/bin/env python3
"""Prepare pinned, offline PP-OCRv5 mobile resources for release bundles."""
import hashlib
import json
import pathlib
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parents[1]
DEST = ROOT / "artifacts/ocr-assets"
MODELS = {
    "det.onnx": ("det/ch_PP-OCRv5_det_mobile.onnx", "4d97c44a20d30a81aad087d6a396b08f786c4635742afc391f6621f5c6ae78ae"),
    "rec.onnx": ("rec/ch_PP-OCRv5_rec_mobile.onnx", "5825fc7ebf84ae7a412be049820b4d86d77620f204a041697b0494669b1742c5"),
    "cls.onnx": ("cls/ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx", "54379ae5174d026780215fc748a7f31910dee36818e63d49e17dc598ecc82df7"),
}


def digest(file):
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def main():
    DEST.mkdir(parents=True, exist_ok=True)
    for name, (path, checksum) in MODELS.items():
        target = DEST / name
        if not target.exists() or digest(target) != checksum:
            partial = target.with_suffix(".partial")
            url = "https://www.modelscope.cn/models/RapidAI/RapidOCR/resolve/v3.10.0/onnx/PP-OCRv5/" + path
            print("Preparing", name, flush=True)
            urllib.request.urlretrieve(url, partial)
            if digest(partial) != checksum:
                raise ValueError("OCR model checksum mismatch: " + name)
            partial.replace(target)
    # The upstream projects and their model redistribution use Apache-2.0.
    for name, url in {
        "PaddleOCR-LICENSE": "https://raw.githubusercontent.com/PaddlePaddle/PaddleOCR/v3.3.1/LICENSE",
        "RapidOCR-LICENSE": "https://raw.githubusercontent.com/RapidAI/RapidOCR/v3.4.1/LICENSE",
    }.items():
        urllib.request.urlretrieve(url, DEST / name)
    (DEST / "models.sha256.json").write_text(json.dumps({name: checksum for name, (_, checksum) in MODELS.items()}, indent=2) + "\n")
    print(DEST)


if __name__ == "__main__":
    main()
