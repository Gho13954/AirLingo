"""Offline SenseVoice worker. Owns model/decoder/microphone memory for one task."""
import argparse
import json
import queue
import sys
import threading
import time
from pathlib import Path

import av
import numpy as np
import sherpa_onnx
from opencc import OpenCC

RATE = 16000
MAX_SECONDS = 4 * 60 * 60
MAX_TEXT = 100000
stop = threading.Event()


class SpeechError(ValueError):
    """A bounded, user-facing error without decoder diagnostics."""


def emit(kind, **values):
    print(json.dumps(dict(kind=kind, **values), ensure_ascii=False), flush=True)


def listen():
    # Closing the parent pipe also stops recording if the application exits.
    sys.stdin.readline()
    stop.set()


class Recognizer:
    def __init__(self, assets, language):
        self.simplified = OpenCC("t2s") if language == "zh" else None
        provider = "cpu:" + str(Path(__file__).with_name("speech_cpu.config"))
        self.recognizer = sherpa_onnx.OfflineRecognizer.from_sense_voice(
            model=str(assets / "model.int8.onnx"), tokens=str(assets / "tokens.txt"),
            num_threads=2, provider=provider, language=language,
            use_itn=True, debug=False)
        config = sherpa_onnx.VadModelConfig()
        config.silero_vad.model = str(assets / "silero_vad.onnx")
        config.silero_vad.min_silence_duration = 0.6
        config.silero_vad.min_speech_duration = 0.25
        config.silero_vad.max_speech_duration = 20
        config.sample_rate = RATE
        config.num_threads = 1
        config.provider = provider
        self.vad = sherpa_onnx.VoiceActivityDetector(config, buffer_size_in_seconds=30)
        self.window = config.silero_vad.window_size
        self.pending = np.empty(0, dtype=np.float32)
        self.characters = 0
        self.samples = 0
        self.last_progress = 0

    def feed(self, samples):
        self.samples += len(samples)
        if self.samples > MAX_SECONDS * RATE:
            raise SpeechError("单次最多识别 4 小时，请分段导入或录音。")
        # At most one decoder frame plus one VAD window is held here.
        data = np.concatenate((self.pending, samples))
        consumed = 0
        while consumed + self.window <= len(data):
            self.vad.accept_waveform(data[consumed:consumed + self.window])
            consumed += self.window
            self.drain()
        self.pending = data[consumed:].copy()
        now = time.monotonic()
        if now - self.last_progress >= 0.5:
            emit("progress", seconds=self.samples / RATE)
            self.last_progress = now

    def drain(self):
        while not self.vad.empty():
            segment = self.vad.front
            stream = self.recognizer.create_stream()
            stream.accept_waveform(RATE, segment.samples)
            self.recognizer.decode_stream(stream)
            text = stream.result.text.strip()
            if self.simplified:
                text = self.simplified.convert(text)
            self.vad.pop()
            if text:
                self.characters += len(text) + 1
                if self.characters > MAX_TEXT:
                    raise SpeechError("识别内容已达到 100,000 字符，请导出后分段处理。")
                emit("segment", text=text)

    def finish(self):
        if len(self.pending):
            self.vad.accept_waveform(np.pad(self.pending, (0, self.window - len(self.pending))))
            self.pending = np.empty(0, dtype=np.float32)
        self.vad.flush()
        self.drain()


def transcribe_file(recognizer, path):
    # Local file object + a restricted demuxer list: no URLs or playlists.
    with open(path, "rb") as source:
        with av.open(source, options={"format_whitelist": "wav,mp3,flac,ogg,mov,matroska,webm,aac,asf,avi,aiff", "protocol_whitelist": "file,pipe"}) as media:
            if not media.streams.audio:
                raise SpeechError("文件中没有可识别的音轨。")
            audio = media.streams.audio[0]
            audio.thread_count = 1
            resampler = av.AudioResampler(format="flt", layout="mono", rate=RATE)
            emit("ready", text=Path(path).name)
            for frame in media.decode(audio):
                if stop.is_set():
                    break
                if frame.samples > 2_000_000:
                    raise SpeechError("音频帧过大，无法解析此文件。")
                for converted in resampler.resample(frame):
                    samples = converted.to_ndarray().reshape(-1)
                    for start in range(0, len(samples), RATE):
                        recognizer.feed(samples[start:start + RATE])
            if not stop.is_set():
                for converted in resampler.resample(None):
                    recognizer.feed(converted.to_ndarray().reshape(-1))
    recognizer.finish()


def transcribe_microphone(recognizer):
    import sounddevice as sd
    device = sd.query_devices(kind="input")
    # Input-only PortAudio stream; never open output, monitor, or loopback capture.
    name = device["name"]
    if any(word in name.lower() for word in ("loopback", "stereo mix", "what u hear", "blackhole", "soundflower", "monitor of", "立体声混音")):
        raise SpeechError("当前输入是系统回录设备，请在系统声音设置中选择麦克风。")
    rate = int(device["default_samplerate"])
    if rate < 8000 or rate > 192000:
        raise SpeechError("麦克风采样率不受支持。")
    pending = queue.Queue(maxsize=100)  # Five seconds, bounded even on slow CPUs.
    overflow = threading.Event()

    def capture(data, frames, timing, status):
        if stop.is_set():
            raise sd.CallbackStop
        if status.input_overflow:
            overflow.set()
        try:
            pending.put_nowait(data.copy())
        except queue.Full:
            overflow.set()

    resampler = av.AudioResampler(format="flt", layout="mono", rate=RATE)
    with sd.InputStream(samplerate=rate, channels=1, dtype="float32", blocksize=max(1, rate // 20), callback=capture):
        emit("ready", text=name)
        while not stop.is_set():
            if overflow.is_set():
                raise SpeechError("麦克风处理速度不足，已停止录音；已识别内容已保留。")
            try:
                data = pending.get(timeout=0.1)
            except queue.Empty:
                continue
            frame = av.AudioFrame.from_ndarray(data.reshape(1, -1), format="flt", layout="mono")
            frame.sample_rate = rate
            for converted in resampler.resample(frame):
                recognizer.feed(converted.to_ndarray().reshape(-1))
    # Stop the hardware before decoding the final queued speech.
    while not pending.empty():
        frame = av.AudioFrame.from_ndarray(pending.get_nowait().reshape(1, -1), format="flt", layout="mono")
        frame.sample_rate = rate
        for converted in resampler.resample(frame):
            recognizer.feed(converted.to_ndarray().reshape(-1))
    for converted in resampler.resample(None):
        recognizer.feed(converted.to_ndarray().reshape(-1))
    recognizer.finish()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--assets", type=Path, required=True)
    parser.add_argument("--language", choices=["zh", "en", "ja", "ko", "yue", "auto"], default="zh")
    parser.add_argument("--file")
    args = parser.parse_args()
    threading.Thread(target=listen, daemon=True).start()
    try:
        recognizer = Recognizer(args.assets, args.language)
        if stop.is_set():
            emit("done", stopped=True)
            return
        if args.file:
            transcribe_file(recognizer, args.file)
        else:
            transcribe_microphone(recognizer)
        emit("done", stopped=stop.is_set())
    except Exception as error:
        # No raw decoder diagnostics, audio content, or local paths in user messages.
        message = str(error) if isinstance(error, SpeechError) else ("音频文件无法解析，请检查格式和文件内容。" if args.file else "无法使用麦克风，请检查麦克风权限和系统输入设备。")
        emit("error", text=message)
        sys.exit(1)


if __name__ == "__main__":
    main()
