"""Private offline inference worker. One request, one loaded OPUS model, bounded output.

Only stdin/stdout are used; this process never opens a listening port or downloads files.
The .NET owner cancels by terminating this worker, so native inference stops immediately.
"""
import gc
import json
import pathlib
import re
import sys

import ctranslate2
import sentencepiece
from opencc import OpenCC

MODELS = pathlib.Path(sys.argv[1])
SIMPLIFY = OpenCC("t2s")
TRADITIONAL = OpenCC("s2t")
MODEL = None
PAIR = None
SOURCE = None
TARGET = None


def send(kind, request_id=None, **values):
    print(json.dumps({"type": kind, "id": request_id, **values}, ensure_ascii=False), flush=True)


def load(pair):
    global MODEL, PAIR, SOURCE, TARGET
    if pair == PAIR:
        return
    if MODEL is not None:
        MODEL.unload_model()
    MODEL = SOURCE = TARGET = None
    PAIR = None
    gc.collect()
    folder = MODELS / pair
    SOURCE = sentencepiece.SentencePieceProcessor(model_file=str(folder / "source.spm"))
    TARGET = sentencepiece.SentencePieceProcessor(model_file=str(folder / "target.spm"))
    MODEL = ctranslate2.Translator(str(folder), device="cpu", compute_type="int8",
                                 inter_threads=1, intra_threads=2, max_queued_batches=1)
    PAIR = pair


def detect(text):
    # Only the three supported language families; ambiguous Han-only Japanese can be
    # selected explicitly. Never load a second neural language-identification model.
    if re.search(r"[\u3040-\u30ff\uff66-\uff9d]", text):
        return "ja"
    if re.search(r"[\u3400-\u9fff]", text):
        return "zh"
    return "en"


def pieces(text):
    # Translate sentences as soon as possible, retaining exact inter-sentence whitespace.
    # Native chunks stay small even for punctuation-free pasted text.
    for match in re.finditer(r".+?(?:[。！？!?]+[ \t]*|\.[ \t]+|\n+|$)", text, re.S):
        part = match.group()
        while len(part) > 240:
            cut = part.rfind(" ", 80, 240)
            if cut < 0:
                cut = 240
            else:
                cut += 1
            yield part[:cut]
            part = part[cut:]
        if part:
            yield part


def decode(tokens, pair, traditional):
    value = TARGET.decode(tokens).rstrip("\ufffd")
    if pair.endswith(("-zh", "-ja")):
        value = re.sub(r" +([，。！？；：、）】》])", r"\1", value)
        value = re.sub(r"(?<=[\u3040-\u30ff\u3400-\u9fff]) +(?=[\u3040-\u30ff\u3400-\u9fff])", "", value)
    return TRADITIONAL.convert(value) if traditional else value


def generate(text, pair, emit=None, traditional=False):
    load(pair)
    tokens = SOURCE.encode(text, out_type=str)
    # The English-Chinese multilingual OPUS model uses a target-language prefix.
    if pair == "en-zh":
        tokens.insert(0, ">>cmn_Hans<<")
    output = []
    sent = ""
    ended = False
    for step in MODEL.generate_tokens(tokens, max_input_length=0, max_decoding_length=768):
        if step.is_last:
            ended = step.token == "</s>"
        elif step.token not in ("</s>", "<s>", "<pad>"):
            output.append(step.token)
        if emit is not None:
            decoded = decode(output, pair, traditional)
            # Keep a short tail until punctuation/word and OpenCC phrase conversion settle.
            stable = decoded[:max(0, len(decoded) - (12 if traditional else 1))]
            if stable.startswith(sent) and len(stable) > len(sent):
                emit(stable[len(sent):])
                sent = stable
    if not ended:
        raise RuntimeError("当前句子超过翻译长度限制，请缩短后重试。")
    decoded = decode(output, pair, traditional)
    if emit is not None:
        if not decoded.startswith(sent):
            raise RuntimeError("翻译结果未能完整输出，请重试。")
        if decoded[len(sent):]:
            emit(decoded[len(sent):])
    return decoded


def translate(request):
    request_id = request["id"]
    text = request["text"]
    if not isinstance(text, str) or len(text) > 2000:
        raise ValueError("翻译片段过长。")
    source = request["source"]
    target = request["target"]
    if source not in ("auto", "en", "ja", "zh-Hans", "zh-Hant") or target not in ("en", "ja", "zh-Hans", "zh-Hant"):
        raise ValueError("不支持的语言。")
    source = detect(request.get("detectionText", text)) if source == "auto" else source.split("-")[0]
    target_family = target.split("-")[0]
    last_char = ""
    def emit(value):
        nonlocal last_char
        if value:
            send("text", request_id, text=value)
            last_char = value[-1]
    if source == target_family:
        emit((TRADITIONAL if target == "zh-Hant" else SIMPLIFY).convert(text) if target_family == "zh" else text)
        return
    for part in pieces(text):
        content = part.strip()
        leading = part[:len(part) - len(part.lstrip())]
        trailing = part[len(part.rstrip()):]
        if not content or not any(char.isalpha() for char in content):
            emit(part)
            continue
        if leading:
            emit(leading)
        elif last_char and not last_char.isspace() and target_family == "en":
            emit(" ")
        if source == "zh":
            content = SIMPLIFY.convert(content)
        if source != "en" and target_family != "en":
            content = generate(content, source + "-en")
            pair = "en-" + target_family
        else:
            pair = source + "-" + target_family
        generate(content, pair, emit, target == "zh-Hant")
        if trailing:
            emit(trailing)


send("ready")
for line in sys.stdin:
    request_id = None
    try:
        if len(line) > 50000:
            raise ValueError("请求过长。")
        request = json.loads(line)
        request_id = request["id"]
        translate(request)
        send("done", request_id)
    except Exception as error:
        send("error", request_id, message=str(error)[:500])
