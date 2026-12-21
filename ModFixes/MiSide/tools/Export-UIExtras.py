"""Pack crisp RGBA32 UI textures (Check out my channel.png, Checkmark.png,
Citlali knows where you are caption, Itzpapa.png) + exact Granny HeartBeatLoop
20Hz RMS envelope into build/miside-ui-extras.bin (MIUIEX02)."""
import io
import struct
import sys
import wave
from pathlib import Path
import numpy as np
from PIL import Image
import UnityPy

sys.path.insert(0, str(Path(__file__).resolve().parent))
from importlib.machinery import SourceFileLoader

_font_mod = SourceFileLoader("export_miside_fonts", str(Path(__file__).resolve().parent / "Export-MiSideFonts.py")).load_module()

OUT = Path(r"F:\Granny\ModFixes\MiSide\build\miside-ui-extras.bin")
CHANNEL_TEXT_SRC = Path(r"C:\Users\hauxn\OneDrive\Pictures\Check out my channel.png")
CHECKMARK_SRC = Path(r"F:\Granny asset\Textures\Checkmark.png")
SKILL_TEXT_SRC = Path(r"C:\Users\hauxn\OneDrive\Pictures\20261121_160922_817.png")
ITZPAPA_SRC = Path(r"C:\Users\hauxn\OneDrive\Pictures\texture\Itzpapa.png")
GRANNY_SA3 = Path(r"F:\Granny\Granny_Data\sharedassets3.assets")


def render_miside_caption_unity(text: str):
    ttf = _font_mod.extract_miside_font()
    im = _font_mod.render_uniform_caption(ttf, text, fill=(255, 255, 255, 255), font_sz=82, canvas_h=130)
    flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return im.width, im.height, flipped.tobytes("raw", "RGBA")


def load_rgba_unity(path: Path, trim_alpha: bool = False):
    im = Image.open(path).convert("RGBA")
    if trim_alpha:
        arr = np.asarray(im)
        ys, xs = np.where(arr[:, :, 3] > 10)
        if len(xs) > 0:
            pad = 6
            x0 = max(0, int(xs.min()) - pad)
            y0 = max(0, int(ys.min()) - pad)
            x1 = min(im.width, int(xs.max()) + 1 + pad)
            y1 = min(im.height, int(ys.max()) + 1 + pad)
            im = im.crop((x0, y0, x1, y1))
    # Unity Texture2D.LoadRawTextureData expects bottom-to-top rows!
    flipped = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM)
    return im.width, im.height, flipped.tobytes("raw", "RGBA")


def extract_heartbeat_envelope():
    env3 = UnityPy.load(str(GRANNY_SA3))
    for o in env3.objects:
        if o.type.name == "AudioClip" and o.peek_name() == "HeartBeatLoop":
            clip = o.read()
            wav_bytes = next(iter(clip.samples.values()))
            with wave.open(io.BytesIO(wav_bytes), "rb") as w:
                sr = w.getframerate()
                ch = w.getnchannels()
                n = w.getnframes()
                pcm = np.frombuffer(w.readframes(n), dtype=np.int16).astype(np.float32) / 32768.0
                if ch > 1:
                    pcm = pcm.reshape(-1, ch).mean(axis=1)
                dur = n / float(sr)
                fps = 20.0
                bins = int(np.ceil(dur * fps))
                vals = np.zeros(bins, dtype=np.float32)
                for b in range(bins):
                    s0 = int(b * sr / fps)
                    s1 = min(n, int((b + 1) * sr / fps))
                    seg = pcm[s0:s1]
                    if len(seg):
                        vals[b] = float(np.sqrt(np.mean(seg * seg)))
                mx = float(vals.max()) or 1.0
                vals /= mx
                return dur, fps, vals
    raise RuntimeError("HeartBeatLoop AudioClip not found in sharedassets3.assets")


def write_tex(f, w, h, raw):
    f.write(struct.pack("<iii", w, h, len(raw)))
    f.write(raw)


def main():
    # Render "Check out my channel" at exact uniform bottom-caption height (82px on 130px canvas)!
    cw, ch, cbytes = render_miside_caption_unity("Check out my channel")
    mw, mh, mbytes = load_rgba_unity(CHECKMARK_SRC, trim_alpha=False)
    sw, sh, sbytes = load_rgba_unity(SKILL_TEXT_SRC, trim_alpha=True)
    iw, ih, ibytes = load_rgba_unity(ITZPAPA_SRC, trim_alpha=True)
    hb_dur, hb_fps, hb_env = extract_heartbeat_envelope()

    OUT.parent.mkdir(parents=True, exist_ok=True)
    with OUT.open("wb") as f:
        f.write(b"MIUIEX02")
        write_tex(f, cw, ch, cbytes)
        write_tex(f, mw, mh, mbytes)
        write_tex(f, sw, sh, sbytes)
        write_tex(f, iw, ih, ibytes)
        f.write(struct.pack("<ffi", hb_dur, hb_fps, len(hb_env)))
        f.write(hb_env.astype("<f4").tobytes())
    print(
        f"Wrote {OUT.name}: channel={cw}x{ch} checkmark={mw}x{mh} "
        f"skillText={sw}x{sh} itzpapa={iw}x{ih} hbEnv={len(hb_env)}@{hb_fps:.0f}Hz ({hb_dur:.2f}s)"
    )


if __name__ == "__main__":
    main()
