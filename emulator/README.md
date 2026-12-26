# FelixEmu

A portable Windows emulator for the Tobikomi board, the arcade board of the Fix-It Felix Jr. MiSTer core. One small exe with nothing to install. It needs Windows 10 or 11.

## Playing

Keep `felixjr.zip` (made with the ROM maker) next to `FelixEmu.exe` and run the exe. You can also open another ROM set from the File menu, or drop it on the window. No ROM is included in this repository.

| Action | Player 1 | Player 2 | Xbox pad |
|---|---|---|---|
| Move | Arrow keys | R F D G | D-pad or left stick |
| Jump | Z | A | A |
| Fix | X | S | B or X |
| Coin | 5 | 6 | Back |
| Start | 1 | 2 | Start |

P pauses, F3 resets, F11 or Alt+Enter is full screen, 9 is the service coin, and F2 is the TEST switch (service mode, from the attract mode). The players take turns, so by default player 2 can also use player 1's controls.

The DIP switches are in the menu. Lives, bonus life and difficulty apply from the next game.

Files are kept next to the exe: `felixjr.nv` (high scores, bookkeeping and service settings) and `FelixEmu.ini` (settings and keys; edit it while the emulator is closed). Move the whole folder to take everything with you.

## Building

Run `build.cmd`. It uses the C# compiler that is part of Windows, runs the CPU tests, and writes `dist\FelixEmu.exe`.

`FelixEmu.exe --headless rom.zip frames outdir [frame,...] [frame:port=hex,...]` runs without a window and writes pictures of the listed frames and `sound.wav`. Ports 0 to 2 are IN0 to IN2, 3, 4 and 6 are the DIP banks, 7 is pause.

## What is emulated

- Z80 at 8 MHz with banked ROM, and the vblank interrupt.
- Both tile layers with page flip and scroll, and the sprites with their priority bit, commit register and limit of 48 cells per line. The picture is drawn line by line.
- X1-010 PCM voices at 31250 Hz. Its wavetable mode is not emulated, because the game does not use it.
- Inputs, DIP switches and battery-backed RAM.

It follows the Verilog in `core/cores/felix/hdl`. ROM wait states are not modelled.

GPL-3.0-or-later, like the rest of the repository.
