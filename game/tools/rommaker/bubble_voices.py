#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-or-later
"""Add two voices to a finished felixjr.zip: "Hey, you moved my stump!" and "Fix it Felix!".

They are cut from Psiomicron's "FIFJ PC Sound Pack" (sound7.wav and sound9.wav) and start when their speech bubble
appears, the way the game already plays "I'm gonna wreck it!". The VOICES setting and Demo Sounds apply to them too.
No compiler is needed: the tool puts the samples in free sample pages and patches the released game program (1.2 or
later). It checks every byte it replaces and stops if the program is a different build. Standard library only.
"""
import argparse
import array
import hashlib
import math
import sys
import wave
import zipfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import rommaker as rm

# file, md5, start and end of the clip in seconds; the pack has silence on both sides of each
CLIPS = [
    ("sound7.wav", "e6f87b6df3ed64e8e9cf9743054c4960", 13.68, 15.49),
    ("sound9.wav", "1f75151aa6b4ab3fc4111504905b5b9e", 17.23, 18.56),
]
RATE = 44100
FADE = 0.008
FIRST_NEW = 34          # the game has samples 0-33
WRECK, FIX = 32, 33     # the existing voices, which set the loudness

BANK4, BANK5 = 0x10000, 0x14000
TABLE = BANK5 + 0x0019              # sample_info[34][4]
TABLE_REFS = [BANK5 + 0x0117, BANK5 + 0x0211]
NEW_TABLE = BANK5 + 0x1D60
PIC_TM = bytes.fromhex("ffffff")    # pic_tm[] starts with three empty entries
BUBBLE = BANK4 + 0x01C6             # bubble_voice()
BUBBLE_CODE = bytes.fromhex("21b8ce96c832b8ced624c03ad9ceb7c03e20f5331e0521cd82cd680033c9")
HOOK = BUBBLE + 8                   # sub TM_BUBBLE_WRECK; ret nz; ...
PLAY = BUBBLE + 18                  # push af; ... sfx_play(a)
NEW_CODE = BANK4 + 0x1900


def cpu(offset):
    return 0x8000 | (offset & 0x3FFF)


def word(v):
    return bytes([v & 0xFF, v >> 8])


def need(ok, what):
    if not ok:
        sys.exit(f"bubble_voices: {what}; nothing written")


def clip(folder, name, md5, start, end):
    path = folder / name
    need(path.exists(), f"{path} is missing")
    need(rm.md5(path) == md5, f"{name} is not the file from the FIFJ PC Sound Pack")
    with wave.open(str(path), "rb") as w:
        w.setpos(round(start * RATE))
        pcm = array.array("h", w.readframes(round((end - start) * RATE)))
    x = [(a + b) // 2 for a, b in zip(pcm[0::2], pcm[1::2])]
    n = round(FADE * RATE)
    for i in range(n):
        x[i] = x[i] * i // n
        x[-1 - i] = x[-1 - i] * i // n
    rate = rm.play_rate16(rm.STEP_HIGH)
    out = -(-len(x) * rate // (RATE * 16))
    return [v / (1 << rm.COEF_BITS) for v in rm.Resampler(RATE * 16, rate).run(x, out)]


def loudness(x):
    """RMS of the parts that are not silence."""
    size = 312
    blocks = [sum(v * v for v in x[i:i + size]) / size for i in range(0, len(x) - size, size)]
    top = max(blocks)
    loud = [b for b in blocks if b > top / 100]
    return math.sqrt(sum(loud) / len(loud))


def to_bytes(x, level):
    gain = min(level / loudness(x), 127 / max(map(abs, x)))
    return bytes(round(v * gain) & 0xFF for v in x)


def bubble_maps(rom):
    """The tilemap numbers of the three bubbles, from pic_tm[35] in the cutscene bank."""
    bank = bytes(rom[BANK4:BANK4 + 0x4000])
    found = []
    for i in range(len(bank) - 35):
        t = bank[i:i + 35]
        if t[:3] == PIC_TM and t[32] == 0x24 and t[33] == 0xFF and t[7:21] == b"\xff" * 14 and t[25:31] == b"\xff" * 6:
            found.append((t[21], t[34]))
    need(len(found) == 1 and 0xFF not in found[0], "cannot find the bubble table")
    return found[0]


def patch_program(rom, entries):
    old = bytes(rom[TABLE:TABLE + 4 * FIRST_NEW])
    need(rom[BUBBLE:BUBBLE + len(BUBBLE_CODE)] == BUBBLE_CODE, "the game program is a different build or already patched")
    for ref in TABLE_REFS:
        need(rom[ref:ref + 2] == word(cpu(TABLE)), "the sample table is not where it should be")
    stump, fix = bubble_maps(rom)

    table = old + b"".join(entries)
    n = FIRST_NEW
    code = bytes([
        0x0E, WRECK,                        # ld c,WRECK
        0xFE, 0x24, 0x28, 10,               # cp TM_BUBBLE_WRECK; jr z,play
        0x0E, n,                            # ld c,34
        0xFE, stump, 0x28, 4,               # cp TM_BUBBLE_STUMP; jr z,play
        0x0C,                               # inc c
        0xFE, fix, 0xC0,                    # cp TM_BUBBLE_FIX; ret nz
        0x3A, 0xD9, 0xCE, 0xB7, 0xC0,       # play: ld a,(opt[OPT_VOICES]); or a; ret nz
        0x79, 0xC3]) + word(cpu(PLAY))      # ld a,c; jp to the sfx_play call
    for at, data in ((NEW_TABLE, table), (NEW_CODE, code)):
        need(set(rom[at:at + len(data)]) == {0xFF}, "the free program space is in use")
        rom[at:at + len(data)] = data
    for ref in TABLE_REFS:
        rom[ref:ref + 2] = word(cpu(NEW_TABLE))
    rom[HOOK:HOOK + 3] = b"\xC3" + word(cpu(NEW_CODE))
    rm.chip_checks(rom)


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("rom", type=Path, help="felixjr.zip from the ROM maker")
    p.add_argument("pack", type=Path, help="the FIFJ PC Sound Pack folder")
    p.add_argument("-o", "--output", type=Path, required=True)
    p.add_argument("--clips", type=Path, help="also write the converted clips to this folder as WAV files")
    args = p.parse_args()

    with zipfile.ZipFile(args.rom) as z:
        files = {i.filename: z.read(i) for i in z.infolist()}
    names = {region: chips for region, _, chips in rm.CHIPS}
    need(all(c in files for chips in names.values() for c in chips), f"{args.rom} is not a felixjr.zip ROM set")
    rom = bytearray(b"".join(files[c] for c in names["main"]))
    samples = bytearray(b"".join(files[c] for c in names["samples"]))

    info = rom[TABLE:TABLE + 4 * FIRST_NEW]
    levels = []
    for v in (WRECK, FIX):
        page, end = info[4 * v], 0x100 - info[4 * v + 1]
        x = [b - 256 if b > 127 else b for b in samples[page * rm.PAGE:end * rm.PAGE]]
        if any(x):
            levels.append(loudness(x))
    level = sum(levels) / len(levels) if levels else 32.0

    page = max(0x100 - info[4 * n + 1] for n in range(FIRST_NEW) if info[4 * n + 3] != 0)
    entries = []
    for i, (name, md5, start, end) in enumerate(CLIPS):
        data = to_bytes(clip(args.pack, name, md5, start, end), level)
        pages = rm.pages_of(len(data))
        need(page + pages <= rm.BANK_PAGES, "no room left in the sample ROM")
        at = rm.SAMPLE_BANK + page * rm.PAGE
        need(set(samples[at:at + pages * rm.PAGE]) <= {0x00, 0xFF}, "the free sample space is in use")
        samples[at:at + pages * rm.PAGE] = data + bytes(pages * rm.PAGE - len(data))
        entries.append(bytes([page, 0x100 - page - pages, rm.STEP_HIGH, 1]))
        print(f"{name} {start}-{end} s: {len(data) / 15625:.2f} s in sample pages {page:02X}-{page + pages - 1:02X}, bank 1, "
              f"peak {max(b if b < 128 else 256 - b for b in data)}")
        if args.clips:
            args.clips.mkdir(parents=True, exist_ok=True)
            with wave.open(str(args.clips / ("stump.wav" if i == 0 else "fix_it_felix.wav")), "wb") as w:
                w.setnchannels(1); w.setsampwidth(1); w.setframerate(15625)
                w.writeframes(bytes(b ^ 0x80 for b in data))
        page += pages

    patch_program(rom, entries)
    for region, size, chips in rm.CHIPS:
        blob = {"main": rom, "samples": samples}.get(region)
        if blob is not None:
            for i, c in enumerate(chips):
                files[c] = bytes(blob[i * size:(i + 1) * size])
    rm.write_zip(args.output, files)
    print(f"wrote {args.output}, set md5 {hashlib.md5(b''.join(files[c] for _, _, cs in rm.CHIPS for c in cs)).hexdigest()}")


if __name__ == "__main__":
    main()
