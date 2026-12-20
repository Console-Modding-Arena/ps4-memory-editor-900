using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using libdebug;
using PS4_Elf_Loader.Core;

namespace PS4_Elf_Loader {
    // The simple screen: connect, load the game's tables, give slots a pofo and/or moveset, inject.
    // Everything that touches the PS4 goes through ConsoleSession (tested against the fake console).
    public sealed class EasyForm : Form {
        private static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;
        private static readonly Color PendingBack = Color.FromArgb(198, 239, 206), PendingFore = Color.FromArgb(0, 97, 0);

        private readonly ConsoleSession session = new ConsoleSession();
        private SlotBatch batch;                 // pending slot changes on top of the loaded tables
        private string backupFolder;             // backup of the original tables, taken when the game data was loaded
        private readonly HashSet<(SlotTableSpec, int)> injected = new HashSet<(SlotTableSpec, int)>();
        private bool working;

        // step 1
        private readonly TextBox ipBox = new TextBox { Width = 140 };
        private Button btnConnect;
        private readonly Label lblConnect = Status();
        // step 2
        private readonly ComboBox games = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
        private Button btnRefresh, btnLoad;
        private readonly Label lblGame = Status();
        // step 3
        private readonly TextBox search = new TextBox { Dock = DockStyle.Top };
        private readonly ListView slots = new ListView {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, GridLines = true
        };
        private Button btnPofo, btnMoveset, btnClear;
        // step 4
        private readonly CheckBox chkUniverse = new CheckBox { Text = "Also update universe saves", Checked = true, AutoSize = true, Padding = new Padding(0, 10, 12, 0) };
        private Button btnInject;
        private readonly Label lblSummary = Status();
        private readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = SystemColors.GrayText, Padding = new Padding(8, 3, 0, 0) };
        private readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000 };
        private GroupBox step2, step3, step4;

        public EasyForm() {
            Text = "WWE 2K19 Mod Injector (PS4 9.00)";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            Size = new Size(900, 780);
            MinimumSize = new Size(760, 620);
            StartPosition = FormStartPosition.CenterScreen;
            Height = Math.Min(780, Screen.PrimaryScreen.WorkingArea.Height); // small screens (and 1024x768 CI desktops)
            ipBox.Text = Properties.Settings.Default.PS4IP;
            EnvOverrides.Apply(session, EnvOverrides.Process);
            BuildLayout();
            NameControls();
            EnableFileDrop(slots);
            UpdateStates();
            FormClosing += OnClosing;
            FormClosed += (s, e) => { tips.Dispose(); try { session.Disconnect(); } catch (Exception) { } };
        }

        // Stable automation IDs for the end-to-end UI tests (UI Automation AutomationId = Control.Name).
        private void NameControls() {
            ipBox.Name = "ipBox"; btnConnect.Name = "btnConnect"; lblConnect.Name = "lblConnect";
            games.Name = "games"; btnRefresh.Name = "btnRefresh"; btnLoad.Name = "btnLoad"; lblGame.Name = "lblGame";
            search.Name = "search"; slots.Name = "slots"; btnPofo.Name = "btnPofo"; btnMoveset.Name = "btnMoveset"; btnClear.Name = "btnClear";
            chkUniverse.Name = "chkUniverse"; btnInject.Name = "btnInject"; lblSummary.Name = "lblSummary"; lblStatus.Name = "lblStatus";
        }

        private static Label Status() => new Label { AutoSize = true, Padding = new Padding(8, 8, 0, 0) };

        private Button Btn(string text, string tip, EventHandler click) {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 4) };
            b.Click += click;
            if (tip != null) tips.SetToolTip(b, tip);
            return b;
        }

        private static FlowLayoutPanel Row(params Control[] controls) {
            var p = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(2) };
            p.Controls.AddRange(controls);
            return p;
        }

        private static GroupBox Step(string title, DockStyle dock, int height) {
            var g = new GroupBox { Text = title, Dock = dock, Padding = new Padding(8), Font = new Font(SystemFonts.DefaultFont.FontFamily, 10f, FontStyle.Bold) };
            if (height > 0) g.Height = height;
            return g;
        }

        private static Panel Body(params Control[] rowsTopToBottom) {
            var p = new Panel { Dock = DockStyle.Fill, Font = SystemFonts.DefaultFont };
            foreach (var c in rowsTopToBottom.Reverse()) p.Controls.Add(c); // docked Top: last added sits on top
            return p;
        }

        // ================= layout =================

        private void BuildLayout() {
            btnConnect = Btn("Send payload && connect", "Connects to ps4debug, sending it to GoldHEN's BinLoader first if it is not running yet", async (s, e) => await ConnectClick());
            var step1 = Step("1  Connect to your PS4", DockStyle.Top, 72);
            step1.Controls.Add(Body(Row(new Label { Text = "PS4 IP:", AutoSize = true, Padding = new Padding(0, 7, 0, 0) }, ipBox, btnConnect, lblConnect)));
            AcceptButton = btnConnect;

            btnRefresh = Btn("Refresh", "List the running apps again (start the game first)", async (s, e) => await RefreshGames());
            btnLoad = Btn("Load game data", "Reads every superstar's wrestler info and moveset, plus team info, and saves a backup", async (s, e) => await LoadGameData());
            games.SelectedIndexChanged += (s, e) => UpdateStates();
            step2 = Step("2  Select the game", DockStyle.Top, 72);
            step2.Controls.Add(Body(Row(games, btnRefresh, btnLoad, lblGame)));

            slots.Columns.Add("Slot", 50);
            slots.Columns.Add("Superstar", 270);
            slots.Columns.Add("Wrestler info (pofo)", 220);
            slots.Columns.Add("Moveset", 220);
            slots.SelectedIndexChanged += (s, e) => UpdateStates();
            // Draw the pofo/moveset cells ourselves so their green stays visible on the selected (highlighted) row.
            slots.OwnerDraw = true;
            slots.DrawColumnHeader += (s, e) => e.DrawDefault = true;
            slots.DrawItem += (s, e) => { }; // all drawing happens per cell below
            slots.DrawSubItem += DrawSlotCell;
            slots.DoubleClick += async (s, e) => await ChooseFile(P);
            search.TextChanged += (s, e) => FillSlots();
            btnPofo = Btn("Choose pofo...", "Pick the wrestler info (pofo) file for the selected slot", async (s, e) => await ChooseFile(P));
            btnMoveset = Btn("Choose moveset...", "Pick the moveset file for the selected slot", async (s, e) => await ChooseFile(M));
            btnClear = Btn("Clear slot", "Remove the files chosen for the selected slot", (s, e) => ClearSlot());
            step3 = Step("3  Pick a slot, then choose its pofo and moveset  (you can also drop files on the list)", DockStyle.Fill, 0);
            var listArea = new Panel { Dock = DockStyle.Fill, Font = SystemFonts.DefaultFont };
            listArea.Controls.Add(slots);
            listArea.Controls.Add(search);
            listArea.Controls.Add(new Label { Text = "Search by name or slot number:", Dock = DockStyle.Top, Height = 18 });
            var buttons = Row(btnPofo, btnMoveset, btnClear);
            buttons.Dock = DockStyle.Bottom;
            buttons.Font = SystemFonts.DefaultFont;
            step3.Controls.Add(listArea);
            step3.Controls.Add(buttons);

            btnInject = Btn("INJECT", "Write the chosen files into the game (a backup was saved when the data was loaded)", async (s, e) => await InjectClick());
            btnInject.Font = new Font(SystemFonts.DefaultFont.FontFamily, 12f, FontStyle.Bold);
            btnInject.BackColor = Color.FromArgb(46, 160, 67);
            btnInject.ForeColor = Color.White;
            btnInject.FlatStyle = FlatStyle.Flat;
            btnInject.MinimumSize = new Size(160, 44);
            tips.SetToolTip(chkUniverse, "Also writes universe 1-3 copies of the same slots (skipped for universes you have not created)");
            var advanced = Link("Advanced tools...", (s, e) => OpenAdvanced());
            var restore = Link("Restore backup...", async (s, e) => await RestoreClick());
            var video = Link("How to use (video)", (s, e) => UiHelpers.OpenUrl(UiHelpers.VideoUrl));
            var backups = Link("Open backups folder", (s, e) => OpenBackupsFolder());
            advanced.Name = "lnkAdvanced"; restore.Name = "lnkRestore"; video.Name = "lnkVideo"; backups.Name = "lnkBackups";
            step4 = Step("4  Inject", DockStyle.Bottom, 118);
            step4.Controls.Add(Body(Row(chkUniverse, btnInject, lblSummary), Row(advanced, restore, backups, video)));

            Controls.Add(step3);
            Controls.Add(step4);
            Controls.Add(step2);
            Controls.Add(step1);
            Controls.Add(lblStatus);
        }

        private static LinkLabel Link(string text, LinkLabelLinkClickedEventHandler click) {
            var l = new LinkLabel { Text = text, AutoSize = true, Padding = new Padding(0, 6, 14, 0) };
            l.LinkClicked += click;
            return l;
        }

        private void EnableFileDrop(Control c) {
            c.AllowDrop = true;
            c.DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) && batch != null ? DragDropEffects.Copy : DragDropEffects.None;
            c.DragDrop += async (s, e) => {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                // drop onto a row: use that row's slot
                var pt = slots.PointToClient(new Point(e.X, e.Y));
                var hit = slots.GetItemAt(pt.X, pt.Y);
                if (hit != null) { hit.Selected = true; hit.Focused = true; }
                if (!SelectedSlot.HasValue) { MessageBox.Show(this, "Drop the file onto a superstar's row (or select a slot first)."); return; }
                foreach (var f in files ?? new string[0]) await ChooseFile(null, f);
            };
        }

        // ================= state =================

        private int? SelectedSlot => slots.SelectedItems.Count == 1 ? (int?)slots.SelectedItems[0].Tag : null;

        private void SetStatus(string text) { if (!IsDisposed) lblStatus.Text = text; }

        private void UpdateStates() {
            if (IsDisposed) return;
            bool connected = session.IsConnected;
            bool loaded = connected && batch != null;
            btnConnect.Enabled = !working;
            ipBox.Enabled = !working;
            step2.Enabled = connected && !working;
            btnLoad.Enabled = connected && !working && games.SelectedItem != null;
            step3.Enabled = loaded && !working;
            btnPofo.Enabled = btnMoveset.Enabled = btnClear.Enabled = loaded && !working && SelectedSlot.HasValue;
            step4.Enabled = !working;
            btnInject.Enabled = loaded && !working && batch.Entries.Count > 0;
            btnInject.BackColor = btnInject.Enabled ? Color.FromArgb(46, 160, 67) : SystemColors.ControlDark; // flat buttons keep their colour when disabled
            chkUniverse.Enabled = loaded && !working;
            lblSummary.Text = batch == null ? "" : batch.Entries.Count == 0 ? "Choose files for a slot to enable Inject." : batch.Summary() + ", ready to inject.";
            if (!connected) {
                lblConnect.Text = "Not connected";
                lblConnect.ForeColor = SystemColors.GrayText;
            }
            Cursor = working ? Cursors.WaitCursor : Cursors.Default;
        }

        // Runs PS4 work off the UI thread, one thing at a time; `done` runs back on the UI thread.
        private async Task<bool> Run<T>(string status, Func<T> work, Action<T> done) {
            if (working) return false;
            working = true;
            UpdateStates();
            SetStatus(status);
            try {
                T result = await Task.Run(work);
                if (IsDisposed) return false;
                done(result);
                return true;
            }
            catch (Exception ex) {
                if (IsDisposed) return false;
                SetStatus("");
                ShowError(ex);
                return false;
            }
            finally {
                working = false;
                if (!IsDisposed) UpdateStates();
            }
        }

        private void ShowError(Exception ex) {
            if (ex is FileNotFoundException) {
                if (MessageBox.Show(this, ex.Message + "\n\nOpen the download page now?", "ps4debug.bin missing",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    UiHelpers.OpenUrl(UiHelpers.PayloadUrl);
                return;
            }
            string extra = session.IsConnected ? "" : "\n\nThe connection to the PS4 was lost. Press \"Send payload & connect\" again.";
            MessageBox.Show(this, ex.Message + extra, "Something went wrong", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private IProgress<long> ByteProgress(string verb) =>
            new Progress<long>(n => SetStatus($"{verb}... {n / 1024:N0} KB"));

        // ================= step 1: connect =================

        private static byte[] LoadPayload() {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "9.00", "ps4debug.bin");
            if (!File.Exists(path))
                throw new FileNotFoundException($"ps4debug.bin was not found. Download ps4debug_v1.1.19.bin from GoldHEN, rename it to ps4debug.bin and put it here:\n{path}");
            return File.ReadAllBytes(path);
        }

        private async Task ConnectClick() {
            if (batch != null && batch.Entries.Count > 0 &&
                MessageBox.Show(this, "Reconnecting clears the files you chose. Continue?", "Reconnect", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            string ip = ipBox.Text.Trim();
            Properties.Settings.Default.PS4IP = ip;
            try { Properties.Settings.Default.Save(); } catch (Exception) { }
            ResetGame();
            var progress = new Progress<string>(SetStatus);
            bool ok = await Run("Connecting...", () => session.Connect(ip, LoadPayload, progress), outcome => {
                lblConnect.Text = outcome == ConnectOutcome.AlreadyRunning ? "✓ Connected (ps4debug was already running)" : "✓ Connected";
                lblConnect.ForeColor = PendingFore;
                SetStatus("Connected. Start WWE 2K19 and go to the title screen.");
            });
            if (ok) await RefreshGames();
        }

        // ================= step 2: game =================

        private void ResetGame() {
            batch = null;
            backupFolder = null;
            injected.Clear();
            games.Items.Clear();
            lblGame.Text = "";
            slots.Items.Clear();
            UpdateStates();
        }

        private sealed class GameItem {
            public Process Process;
            public override string ToString() => $"{Process.name}  (pid {Process.pid})";
        }

        private async Task RefreshGames() {
            await Run("Looking for the game...", () => session.GameCandidates(), list => {
                games.Items.Clear();
                foreach (var p in list) games.Items.Add(new GameItem { Process = p });
                if (games.Items.Count > 0) games.SelectedIndex = 0; // eboot.bin comes first
                bool found = list.Any(p => p.name == "eboot.bin");
                lblGame.Text = found ? "eboot.bin found. Go to the title screen, then press Load game data." :
                    "Game not found. Start WWE 2K19, go to the title screen, then press Refresh.";
                lblGame.ForeColor = found ? SystemColors.ControlText : Color.DarkRed;
                SetStatus("");
            });
        }

        private async Task LoadGameData() {
            if (!(games.SelectedItem is GameItem item)) return;
            if (batch != null && batch.Entries.Count > 0 &&
                MessageBox.Show(this, "Loading the game data again clears the files you chose. Continue?", "Reload", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            string root = BackupsRoot();
            batch = null; // nothing usable until the new data is in
            backupFolder = null;
            injected.Clear();
            slots.Items.Clear();
            var progress = ByteProgress("Reading game data");
            await Run("Reading game data...", () => {
                session.SelectGame(item.Process);
                var snap = session.TakeSnapshot(progress);
                string folder = null, backupError = null;
                try { folder = snap.Save(root, DateTime.Now); }
                catch (Exception ex) { backupError = ex.Message; }
                return (snap, folder, backupError);
            }, r => {
                ApplySnapshot(r.snap);
                injected.Clear();
                backupFolder = r.folder;
                lblGame.Text = $"✓ Loaded {P.SlotCount} superstars, team info and {r.snap.Entries.Count(e => e.Target != e.Region.Address)} universe tables";
                lblGame.ForeColor = PendingFore;
                SetStatus(r.folder != null ? "Backup saved: " + r.folder : "");
                if (r.backupError != null)
                    MessageBox.Show(this, "The game data loaded, but the backup could not be saved:\n" + r.backupError +
                        "\n\nYou can still inject, but you will be asked to confirm, and Restore backup will not have this copy.", "Backup not saved",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
        }

        private void ApplySnapshot(GameSnapshot snap) {
            batch = new SlotBatch(new SlotTable(P, snap.Main(Wwe2k19.WrestlerInfo)), new SlotTable(M, snap.Main(Wwe2k19.Movesets)));
            FillSlots();
        }

        private static string BackupsRoot() =>
            EnvOverrides.BackupsRoot(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Backups"), EnvOverrides.Process);

        // ================= step 3: slots =================

        private void FillSlots() {
            int? keep = SelectedSlot;
            string q = search.Text.Trim();
            slots.BeginUpdate();
            slots.Items.Clear();
            if (batch != null) {
                for (int s = 0; s < P.SlotCount; s++) {
                    string name = Wwe2k19SlotNames.Get(s);
                    if (q.Length > 0 && name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && s.ToString() != q) continue;
                    var item = new ListViewItem(new[] { s.ToString(), name, "", "" }) { Tag = s, UseItemStyleForSubItems = false };
                    PaintCell(item.SubItems[2], P, s);
                    PaintCell(item.SubItems[3], M, s);
                    slots.Items.Add(item);
                }
            }
            slots.EndUpdate();
            if (keep.HasValue) {
                var again = slots.Items.Cast<ListViewItem>().FirstOrDefault(i => (int)i.Tag == keep.Value);
                if (again != null) { again.Selected = true; again.EnsureVisible(); }
            }
            UpdateStates();
        }

        private void DrawSlotCell(object sender, DrawListViewSubItemEventArgs e) {
            bool chosen = e.ColumnIndex >= 2 && e.SubItem.BackColor == PendingBack;
            if (!chosen) { e.DrawDefault = true; return; }
            using (var back = new SolidBrush(PendingBack)) e.Graphics.FillRectangle(back, e.Bounds);
            if (e.Item.Selected) // keep the selection visible without hiding the green
                using (var edge = new Pen(SystemColors.Highlight, 2)) e.Graphics.DrawRectangle(edge, e.Bounds.X + 1, e.Bounds.Y + 1, e.Bounds.Width - 2, e.Bounds.Height - 2);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, slots.Font, Rectangle.Inflate(e.Bounds, -4, 0), PendingFore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        private void PaintCell(ListViewItem.ListViewSubItem cell, SlotTableSpec spec, int slot) {
            var entry = batch.Entries.FirstOrDefault(e => e.Spec == spec && e.Slot == slot);
            if (entry != null) {
                cell.Text = "✓ " + entry.Source;
                cell.BackColor = PendingBack;
                cell.ForeColor = PendingFore;
            }
            else if (injected.Contains((spec, slot))) {
                cell.Text = "✓ injected";
                cell.ForeColor = Color.SeaGreen;
            }
        }

        // wanted = which button was pressed (null for a dropped file: take whatever the file is).
        private async Task ChooseFile(SlotTableSpec wanted, string path = null) {
            if (batch == null || working || !SelectedSlot.HasValue) return;
            int slot = SelectedSlot.Value;
            if (path == null) {
                using (var d = new OpenFileDialog { Title = $"Choose {UiHelpers.TableName(wanted).ToLower()} for slot {slot} ({Wwe2k19SlotNames.Get(slot)})", Filter = "All files (*.*)|*.*" }) {
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    path = d.FileName;
                }
            }
            string name = Path.GetFileName(path);
            try {
                if (Directory.Exists(path)) { MessageBox.Show(this, $"{name} is a folder. Drop the files themselves."); return; }
                byte[] file = File.ReadAllBytes(path);
                if (!SlotTable.TryDetect(file.Length, out var spec, out bool fullDump)) {
                    MessageBox.Show(this, $"{name} is not a pofo or moveset file ({file.Length} bytes).\n\nAccepted: {SlotTable.AcceptedSizesText()}.", "Wrong file");
                    return;
                }
                if (wanted != null && spec != wanted &&
                    MessageBox.Show(this, $"{name} is a {UiHelpers.TableName(spec).ToLower()} file, not a {UiHelpers.TableName(wanted).ToLower()} file.\n\n" +
                        $"Use it as the {UiHelpers.TableName(spec).ToLower()} for slot {slot}?", "Different file type", MessageBoxButtons.YesNo) != DialogResult.Yes)
                    return;
                int? from = null;
                if (fullDump) {
                    from = UiHelpers.PromptSlot(this, $"{name} is a full {UiHelpers.TableName(spec).ToLower()} dump.\nWhich superstar's slot should be taken from it?", slot);
                    if (!from.HasValue) return;
                }
                var result = batch.Assign(spec, slot, SlotTable.ExtractSlot(spec, file, from), name + (from.HasValue ? $" (slot {from})" : ""));
                FillSlots();
                if (result == AssignResult.NoChange)
                    MessageBox.Show(this, $"{name} is identical to what slot {slot} already has in the game, so there is nothing to inject.", "No change");
                else
                    SetStatus($"Slot {slot} {UiHelpers.TableName(spec).ToLower()}: {name}");
            }
            catch (Exception ex) { MessageBox.Show(this, $"{name}: {ex.Message}", "Could not use this file"); }
            await Task.CompletedTask;
        }

        private void ClearSlot() {
            if (batch == null || !SelectedSlot.HasValue) return;
            int slot = SelectedSlot.Value;
            bool any = batch.Remove(P, slot) | batch.Remove(M, slot);
            FillSlots();
            SetStatus(any ? $"Slot {slot} cleared." : $"Slot {slot} had no files chosen.");
        }

        // ================= step 4: inject =================

        private async Task InjectClick() {
            if (batch == null || batch.Entries.Count == 0) return;
            if (backupFolder == null &&
                MessageBox.Show(this, "There is no backup of the original game data from this session. Inject anyway?", "No backup",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                return;
            var specs = new[] { P, M }.Where(s => batch.HasChanges(s)).ToList();
            var tables = specs.Select(s => (Spec: s, Data: batch.Build(s))).ToList();
            var slotsDone = batch.Entries.Select(e => (e.Spec, e.Slot)).ToList();
            string summary = batch.Summary().Replace(" changed", "");
            bool universe = chkUniverse.Checked;
            var progress = ByteProgress("Injecting");

            await Run("Injecting...", () => {
                var report = new List<string>();
                bool failed = false;
                foreach (var t in tables) { // wrestler info first, then moveset; stop at the first problem
                    var lines = session.Inject(t.Spec.Region, t.Data, universe, progress);
                    report.AddRange(lines.Select(l => $"{UiHelpers.TableName(t.Spec)}: {l}"));
                    // the main table must land; universe copies may be skipped when that universe does not exist
                    if (lines.Count == 0 || !lines[0].StartsWith("OK") || lines.Any(l => l.StartsWith("FAILED"))) { failed = true; break; }
                }
                GameSnapshot fresh = null; // read back so the list shows what is now in the game
                string readBackError = null;
                if (!failed) {
                    try { fresh = session.TakeSnapshot(); }
                    catch (Exception ex) { readBackError = ex.Message; }
                }
                return (report, failed, fresh, readBackError);
            }, r => {
                if (r.failed) {
                    SetStatus("Inject did not finish.");
                    MessageBox.Show(this, "Not everything was injected:\n\n" + string.Join("\n", r.report) +
                        "\n\nYou can undo with \"Restore backup...\".", "Inject problem", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                foreach (var d in slotsDone) injected.Add(d);
                if (r.fresh != null) ApplySnapshot(r.fresh);
                else { foreach (var d in slotsDone) batch.Remove(d.Item1, d.Item2); FillSlots(); }
                SetStatus("Injected. Now save in the game.");
                MessageBox.Show(this,
                    $"✓ Success! {summary} injected.\n\n" +
                    "IMPORTANT: save in the game now, or the changes are lost when you quit:\n" +
                    "  1. Go to My WWE and edit any superstar\n" +
                    "  2. Change Heel to Boo (or Cheer)\n" +
                    "  3. Save all changes" +
                    (r.readBackError == null ? "" : "\n\n(The game data could not be read back afterwards: " + r.readBackError +
                        ". Press Load game data before choosing more files.)"),
                    "Injected", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
        }

        // ================= extras =================

        private async Task RestoreClick() {
            if (!session.IsConnected || session.Game == null) { MessageBox.Show(this, "Connect and load the game data first (steps 1 and 2)."); return; }
            string root = BackupsRoot();
            string folder;
            using (var d = new FolderBrowserDialog { Description = "Pick a backup folder (one is saved each time you press Load game data)",
                                                     SelectedPath = backupFolder ?? (Directory.Exists(root) ? root : AppDomain.CurrentDomain.BaseDirectory) }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                folder = d.SelectedPath;
            }
            GameSnapshot snap;
            try { snap = GameSnapshot.Load(folder); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Cannot read backup"); return; }
            if (snap.Entries.Count == 0) {
                MessageBox.Show(this, "No backup files found in that folder." + (snap.Problems.Count > 0 ? "\n\n" + string.Join("\n", snap.Problems) : ""), "Restore");
                return;
            }
            string list = string.Join("\n", snap.Entries.Select(e => "  " + e.FileName));
            string problems = snap.Problems.Count > 0 ? "\n\nSkipped:\n" + string.Join("\n", snap.Problems) : "";
            string pending = batch != null && batch.Entries.Count > 0 ? "\n\nThe files you chose (not injected yet) will be cleared." : "";
            if (MessageBox.Show(this, $"Write these back into the game?\n\n{list}{problems}{pending}", "Restore backup",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            var progress = ByteProgress("Restoring");
            await Run("Restoring...", () => {
                var report = session.Restore(snap, progress);
                bool failed = report.Any(l => l.StartsWith("FAILED"));
                return (report, failed, fresh: failed ? null : session.TakeSnapshot());
            }, r => {
                if (r.fresh != null) { injected.Clear(); ApplySnapshot(r.fresh); }
                SetStatus(r.failed ? "Restore did not finish." : "Restored. Save in the game to keep it.");
                MessageBox.Show(this, string.Join("\n", r.report) + (r.failed ? "" :
                    "\n\nRestored. Save in the game (My WWE, edit any superstar, Heel to Boo or Cheer, save all changes)."),
                    "Restore result", MessageBoxButtons.OK, r.failed ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            });
        }

        private void OpenBackupsFolder() {
            string root = BackupsRoot();
            try {
                Directory.CreateDirectory(root);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(root) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message + "\n" + root, "Cannot open folder"); }
        }

        // The full editor, sharing this connection. Modal, so the two screens never use the PS4 at once.
        private void OpenAdvanced() {
            if (working) return;
            var gameBefore = session.Game;
            using (var f = new Form1(session)) f.ShowDialog(this);
            if (!session.IsConnected || session.Game != gameBefore) {
                ResetGame();
                if (session.IsConnected) {
                    lblConnect.Text = "✓ Connected";
                    lblConnect.ForeColor = PendingFore;
                }
                SetStatus(session.IsConnected ? "Press Refresh, then Load game data." : "");
            }
            else if (batch != null)
                SetStatus("If you changed anything in Advanced tools, press Load game data again.");
            UpdateStates();
        }

        private void OnClosing(object sender, FormClosingEventArgs e) {
            if (e.CloseReason != CloseReason.UserClosing) return;
            if (working && MessageBox.Show(this, "The PS4 is still working. Close anyway?", "Busy", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) {
                e.Cancel = true;
                return;
            }
            if (batch != null && batch.Entries.Count > 0 &&
                MessageBox.Show(this, batch.Summary() + " but not injected. Close anyway?", "Not injected", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                e.Cancel = true;
        }
    }
}
