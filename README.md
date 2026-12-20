# PS4 Memory Editor (9.00 port)

Port of Skiffaw's PS4 Memory Editor, with tekken57's WWE 2K19 trainer panel, from jkpatch (4.55/5.05) to
**firmware 9.00** using GoldHEN and [ps4debug](https://github.com/GoldHEN/ps4debug).

Target game: WWE 2K19, CUSA12320, update 1.04.

**New here? Read the [step-by-step guide with screenshots](docs/how-to/README.md).**

![The simple screen, ready to inject](docs/how-to/img/07-both-green.png)

Part of [Console Modding Arena](https://github.com/Console-Modding-Arena). Questions, testing and mod showcases on
[Discord](https://discord.gg/UhgCaxv9ZY). Download: [latest release](https://github.com/Console-Modding-Arena/ps4-memory-editor-900/releases/latest).

## What it does

- **Simple screen** (opens first): connect, load the game data, give any slot a pofo and/or moveset, inject. Backup taken automatically.

- Peek, poke and dump game memory over ps4debug (port 744). All console work runs off the UI thread, one operation at a time.
- WWE 2K19 panel: load/poke WrestlerInfo, Movesets, TeamInfo (plus the 3 universe copies) and unlimited money.
- 9.00 keeps ASLR on, so the tool reads the game's real load address from its memory map and rebases tekken57's
  addresses (`runtime = base + (address - 0x400000)`).
- Slot Batch Builder: pick any of the 409 superstar slots, import a pofo/moveset slot (single-slot file or a slot from
  another dump), edit fields (height, gender, weight class, unlock, entrance, victory), and build one full
  WrestlerInfo file and one Movesets file to inject.
- Safety: exact sizes, target range must be mapped, large tables refused if the target memory is empty, per-target report.
  ps4debug itself never rejects bad addresses (unmapped reads return zeros, unmapped writes are dropped), so these checks matter.

## Usage

1. Download `ps4debug_v1.1.19.bin` from the [GoldHEN/ps4debug releases](https://github.com/GoldHEN/ps4debug/releases/tag/v1.1.19)
   (9.00 is supported since v1.1.16), rename it to `ps4debug.bin` and put it in the `9.00` folder next to the exe.
   It is not included here. Tested build: v1.1.19, SHA-256 `8af40c2412768bb2cd64c46b9913ee2f7ff2f076c98f6a2f5c7c0534aee15b2e`.
   Note: the main [GoldHEN/GoldHEN](https://github.com/GoldHEN/GoldHEN/releases) download does not contain ps4debug.
2. On the PS4 (9.00): load GoldHEN with BinLoader enabled. Start WWE 2K19 and go to the title screen (the match type menu).
3. Open the tool. The simple screen walks you through it:
   1. **Connect:** enter the PS4 IP and press **Send payload & connect**. It sends ps4debug only if it is not running yet.
   2. **Select the game:** `eboot.bin` is picked for you. Press **Load game data**: it reads every superstar's wrestler info
      (pofo) and moveset plus team info, and saves a backup in the `Backups` folder next to the exe.
   3. **Pick a slot**, then **Choose pofo...** and **Choose moveset...** (or drop files on the list). Each turns green.
      The file size tells which kind it is; full dumps ask which slot to take.
   4. Press **INJECT**. When it says Success, **save in the game**: My WWE, edit any superstar, change Heel to Boo (or Cheer),
      save all changes. Otherwise the game forgets the changes when you quit.
4. Something wrong? **Restore backup...** writes a backup folder back into the game.
5. **Advanced tools...** opens the full editor (peek/poke/dump, ELF loader, batch builder) on the same connection.

Windows only (.NET Framework 4.8, included in Windows 10/11).

## Video and original tutorial (tekken57)

- Video: [WWE 2k19 PS4 mods](https://www.youtube.com/watch?v=Pyz64HosuIc) by [tekken 57](https://www.youtube.com/@tekken5789), recorded on PS4
- Written tutorial: [WWE 2K19 PS4 Mod Ports and Modding Tutorial](https://www.psxhax.com/threads/wwe-2k19-ps4-mod-ports-and-modding-tutorial-by-tekken57.8221/)
  (dumping wrestler info and movesets, editing them with Steam save editors, universe saves, unlimited money)

The tutorial was written for 5.05. On 9.00 the workflow is the same, with three differences:

1. **Payload:** Send Payload sends `ps4debug.bin` to GoldHEN's BinLoader instead of jkpatch (no firmware dropdown choice beyond 9.00).
2. **Addresses:** the tutorial's addresses (for example `0x3DCCCA0`) assume 5.05 with ASLR off. On 9.00 the game loads somewhere else,
   so **don't type them in by hand**. Use the WWE buttons (Load WrestlerInfo, Load Movesets, Load TeamInfo, Unlimited Money): they fill
   in the rebased address for you.
3. **Dumping:** with a WWE button's address in the Memory Dumper fields, Dump Memory suggests the tutorial's file names
   (`wrestler_info_dump.save`, `movesets_dump.save`, `teams_dump.save`).

## Slot layout

Wrestler info (pofo) slot, 484 bytes. Field editor shows the friendly form:

| Offset | Field | Stored as |
|--------|-------|-----------|
| +0x00 | Character ID | u16 (Becky Lynch 611) |
| +0x06 | Height | u16, cm x 20 (4304 = 215.2 cm) |
| +0x08 | Name ID | u16, official = 3000 + character ID; mods often use custom IDs (22xxx) that may not show a name on PS4 |
| +0x20 | Unlock | u8, 0 locked / 1 unlocked |
| +0x24 | Gender | u8, 0 male / 1 female |
| +0x28 | Weight | u16, lbs |
| +0x2A | Weight class | u8, 1 Cruiserweight .. 4 Super Heavyweight |
| +0x120.. | Attribute ratings | bytes, 40-90 in steps of 5 (not editable yet) |

Moveset slot, 3464 bytes: entrance fields at +0x40..+0x64 (u32 each), victory animations at +0x380..+0x386 (u16 each).

## Build and test

```sh
dotnet test tests/Tests.csproj          # 206 tests, runs on any OS
dotnet build PS4MemoryEditor -c Release # Windows exe, builds on any OS
```

The tests drive the real client library against `tests/FakePs4Debug.cs`, a stand-in that mirrors ps4debug's server
behaviour (including its silent handling of bad addresses and its hang-up after errors).

End-to-end UI tests (`tests.ui`, Windows only, run in CI on `windows-latest`): FlaUI drives the real exe against a fake
PS4: a fake GoldHEN BinLoader that starts a fake ps4debug with a fake WWE 2K19 when the payload arrives. Scenarios cover
connect (with and without the payload), load + backup, choosing pofo/moveset and injecting (memory checked byte for byte,
universes included), wrong file types, restore backup, the advanced editor and the batch builder. Every step is
screenshotted; download the `ui-screenshots` artifact from a CI run to see the app without Windows.

```sh
dotnet build PS4MemoryEditor -c Release && dotnet test tests.ui   # on Windows
```

## Not yet verified on hardware

- That tekken57's addresses match update 1.04 (strong hint: the universe table spacing 0x1EA9C8 matches Pozzum's 1.04 sheet).
- The name ps4debug gives the eboot mapping on 9.00 (the tool matches `eboot.bin` or `executable`).
- The "Victory Music" moveset field (+0x388) is still unclear; marked "size unverified" in the UI. All other field sizes
  were confirmed against 135 real pofo and 132 moveset files (see "Slot layout").
- Weight class names (Cruiserweight to Super Heavyweight) are inferred from the weights in each class.
- Slot names come from Pozzum's PC sheet.

## Credits

The original commits from [skiffaw/PS4-Memory-Editor](https://github.com/skiffaw/PS4-Memory-Editor) and the libdebug part of
[jogolden/ps4debug](https://github.com/jogolden/ps4debug) are part of this repo's history, so their authors show up in `git log`,
`git blame` and the contributors list.

- Skiffaw (Matrix): original PS4 Memory Editor & ELF Loader
- tekken57: WWE 2K19 trainer, addresses, [video](https://www.youtube.com/watch?v=Pyz64HosuIc) and
  [tutorial](https://www.psxhax.com/threads/wwe-2k19-ps4-mod-ports-and-modding-tutorial-by-tekken57.8221/)
- golden ([jogolden](https://github.com/jogolden)): libdebug, the client library in `PS4MemoryEditor/libdebug` (with fixes)
- ps4debug payload: coded by golden, updated by [ctn123](https://github.com/ctn123) and [SiSTRo](https://github.com/SiSTR0)
  of the GoldHEN team, special thanks to [Kameleon](https://github.com/kmeps4)
  ([GoldHEN/ps4debug](https://github.com/GoldHEN/ps4debug), not bundled)
- [GoldHEN](https://github.com/GoldHEN/GoldHEN) by SiSTRo and the GoldHEN team: the HEN and BinLoader this tool relies on
- Pozzum, Tich, Caveman: WWE 2K19 memory tables (slot layout and names)
- dfm85: pofo and moveset collection used to confirm the field layout (not included here)
- jariq: HexBox control (`PS4MemoryEditor/lib`)
