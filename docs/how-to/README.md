# How to use the WWE 2K19 Mod Injector (PS4 9.00)

A step-by-step guide with screenshots. It takes about two minutes once your PS4 is ready.

> The screenshots come from the app's automated tests, which run it against a simulated PS4. That is why the IP shows
> `127.0.0.1`: type **your PS4's IP** instead. Everything else looks exactly like this on your PC.

Prefer video? Watch [tekken57's WWE 2K19 PS4 mods video](https://www.youtube.com/watch?v=Pyz64HosuIc).

---

## What you need

- A **PS4 on firmware 9.00** with **GoldHEN** loaded and its **BinLoader** server enabled (port 9090)
- **WWE 2K19** (CUSA12320) on **update 1.04**
- A **Windows** PC on the same network as the PS4
- The tool: download the zip from the newest release on the [releases page](https://github.com/Console-Modding-Arena/ps4-memory-editor-900/releases) and unzip it
- **ps4debug.bin**: download `ps4debug_v1.1.19.bin` from [GoldHEN/ps4debug](https://github.com/GoldHEN/ps4debug/releases/tag/v1.1.19),
  rename it to `ps4debug.bin` and put it in the `9.00` folder next to the exe
- Your mod files: a **pofo** (wrestler info, 484 bytes) and/or a **moveset** (3464 bytes) per superstar

**Find your PS4's IP:** on the PS4 go to *Settings → Network → View Connection Status* and note the IP address
(for example `192.168.1.50`).

**Before you start:** load GoldHEN, start WWE 2K19 and go to the **title screen** (the match type menu: one on one,
tag team...). Stay there while you use the tool.

---

## Step 1: Connect

Open `PS4 Memory Editor 900.exe`. Only step 1 is active; the rest unlocks as you go.

![The app when it opens](img/01-start.png)

Type your PS4's IP and press **Send payload & connect**. The tool sends ps4debug to GoldHEN (only if it is not already
running) and waits for it to start. You see **✓ Connected**, and the game list fills in by itself.

![Connected, eboot.bin found](img/02-connected.png)

## Step 2: Load the game data

`eboot.bin` (the game) is already selected. Press **Load game data**. The tool reads every superstar's wrestler info and
moveset, plus team info and your universe saves, and **saves a backup** of all of it (see the bottom line).

![Game data loaded, backup saved](img/03-game-loaded.png)

## Step 3: Pick a slot and choose your files

Find the superstar to replace: type a **name or slot number** in the search box and click the row.

![Slot 100 (The Rock) selected](img/04-slot-selected.png)

Press **Choose pofo...** and pick your wrestler info file.

![Choosing the pofo file](img/05-choose-pofo.png)

The **Wrestler info (pofo)** cell turns **green** with the file name.

![Pofo cell is green](img/06-pofo-green.png)

Press **Choose moveset...** and pick the moveset file. Now both cells are green, and the bottom line says what is ready.

![Both cells green, ready to inject](img/07-both-green.png)

Tips:
- You can **drag files onto a row** instead of using the buttons.
- Want several superstars at once? Repeat this step for each slot before injecting.
- **Clear slot** removes the files you chose for the selected slot.

## Step 4: Inject

Leave **Also update universe saves** ticked if you want your universes to get the mod too. Press **INJECT**.

![Success message with the save reminder](img/08-success.png)

### Save in the game (important)

The changes are only in the game's memory. **To keep them, save in the game now:**

1. Go to **My WWE** and edit **any** superstar
2. Change **Heel to Boo** (or Cheer)
3. **Save all changes**

If you quit without saving, the game forgets the mod.

After injecting, the slot shows **✓ injected**.

![Slot shows injected](img/09-injected.png)

---

## Undo: restore the backup

Every time you press **Load game data**, a backup is saved. To put the game back the way it was, press
**Restore backup...**, pick the backup folder (this session's is preselected) and confirm.

![Pick the backup folder](img/14-restore-pick-folder.png)

![Confirm what will be restored](img/15-restore-confirm.png)

![Everything restored](img/16-restore-result.png)

Then save in the game the same way (Heel to Boo, save all changes). **Open backups folder** shows all your backups;
the files open in the Steam 2K19 save editors too.

---

## When something goes wrong

| You see | What to do |
|---|---|
| **"... is not a PS4 IP address"** | Type the full IP, four numbers like `192.168.1.50`. |
| **"Could not reach GoldHEN's BinLoader"** | Load GoldHEN on the PS4, check BinLoader is enabled, and that the PS4 and PC are on the same network. |
| **"ps4debug.bin was not found"** | Put `ps4debug.bin` in the `9.00` folder next to the exe (the message offers the download page). |
| **"Game not found"** | Start WWE 2K19, go to the title screen, press **Refresh**. |
| **"... is empty or not in memory"** after Load game data | Go to the title screen (match type menu) and press **Load game data** again. Still failing? The game may not be on update 1.04. |
| **"... is a moveset file, not a wrestler info file"** | You picked the wrong button; answer **Yes** to use it as the moveset. |
| **"Wrong file"** | The file is not a pofo (484 bytes) or moveset (3464 bytes). Check you have the right file. |
| **"The connection to the PS4 was lost"** | Press **Send payload & connect** again, then **Load game data**. |
| Mod shows in game but is gone after restarting | You did not save in the game. Inject again and do the Heel to Boo save. |

![Invalid IP message](img/10-invalid-ip.png)

![Game not found](img/11-game-not-found.png)

![Wrong file type: offer to use it as the moveset](img/12-different-file-type.png)

![Not a pofo or moveset file](img/13-wrong-file.png)

---

## Advanced tools

**Advanced tools...** opens the full editor on the same connection, with the game already selected: peek, poke and dump
any memory, the ELF loader, and tekken57's original WWE buttons.

![Advanced tools, already connected](img/17-advanced-tools.png)

![A peek of game memory](img/18-advanced-peek.png)

### Slot Batch Builder

In Advanced tools, **Slot Batch Builder...** is for detailed edits: change a superstar's **height (cm), gender, weight,
weight class**, entrance and victory animations directly, copy one slot to another, export a slot to a file, or build
full wrestler info / moveset files to share.

1. **Dump both from PS4** loads the current tables.

   ![Batch builder with both tables loaded](img/19-batch-dumped.png)

2. Search and pick a superstar.

   ![Slot 100 picked](img/20-batch-slot.png)

3. **Import file...** (or drop files) puts a pofo/moveset into the slot. Changed fields are **bold**, with the original
   value in the **Was** column. You can also type new values right in the grid (for example `183 cm`, `Female`, `Heavyweight`).

   ![A pofo imported into The Rock's slot](img/21-batch-imported.png)

4. **Inject into PS4 now** writes it (universes too if ticked) and shows what landed where.

   ![Inject result](img/22-batch-inject-result.png)

5. It offers to dump the tables again so further changes compare with what is now in the game.

   ![Refresh tables after injecting](img/23-batch-refresh.png)

Then save in the game (Heel to Boo, save all changes).

---

## FAQ

**Where do pofo and moveset files come from?** From the Steam version's save editors, from other modders, or from this
tool: **Export slot...** in the batch builder saves any superstar's slot as a file.

**Full dump files?** You can also pick a full `wrestler_info_dump.save` (0x30544 bytes) or `movesets_dump.save`
(0x159E48 bytes); the tool asks which superstar's slot to take from it.

**Universe saves?** With the box ticked, the same slots in universes 1-3 are updated too. Universes you have not
created are skipped.

**Is it safe?** The tool checks every write (exact sizes, the memory must exist and hold game data), saves a backup
before you change anything, and only touches the slots you chose. Still: keep your own save backups too.

---

*These screenshots are regenerated by every CI run: open a run under
[Actions](https://github.com/Console-Modding-Arena/ps4-memory-editor-900/actions) and download the `ui-screenshots` artifact.*
