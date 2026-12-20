using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using PS4_Elf_Loader.Core;

namespace PS4_Elf_Loader {
    // Slot batch builder, laid out as three numbered steps:
    //   1 get the current tables, 2 pick a superstar and change it, 3 inject or save.
    // All rules live in Core (SlotTable / SlotBatch / SlotField) and are unit tested there.
    public sealed class BatchForm : Form {
        private const int StaleMinutes = 30;
        private const string VideoUrl = "https://www.youtube.com/watch?v=Pyz64HosuIc";

        private readonly Func<GameRegion, Task<byte[]>> dumpFromConsole;
        private readonly Func<GameRegion, byte[], bool, Task<List<string>>> injectIntoConsole;

        private SlotBatch batch;
        private readonly Dictionary<SlotTableSpec, SlotTable> bases = new Dictionary<SlotTableSpec, SlotTable>();
        private readonly Dictionary<SlotTableSpec, (string Source, DateTime Time)> baseInfo = new Dictionary<SlotTableSpec, (string, DateTime)>();
        private bool loadingGrid, working;

        private static readonly SlotTableSpec P = Wwe2k19.PofoSlots, M = Wwe2k19.MovesetSlots;
        private static readonly SlotTableSpec[] Specs = { P, M };

        // step 1
        private readonly Label lblPofoBase = StatusLabel(), lblMovesetBase = StatusLabel();
        // step 2
        private readonly TextBox search = new TextBox { Dock = DockStyle.Top };
        private readonly CheckBox onlyChanged = new CheckBox { Text = "Only changed slots", Dock = DockStyle.Top, Height = 22 };
        private readonly ListBox slotList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, Font = new Font(FontFamily.GenericMonospace, 9f) };
        private readonly Label emptyList = new Label { Text = "No slots match.", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Visible = false };
        private readonly Label lblSlot = new Label { Dock = DockStyle.Top, Height = 26, Font = new Font(SystemFonts.DefaultFont.FontFamily, 10f, FontStyle.Bold) };
        private readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill };
        private readonly Dictionary<SlotTableSpec, DataGridView> grids = new Dictionary<SlotTableSpec, DataGridView>();
        private readonly Dictionary<SlotTableSpec, TabPage> pages = new Dictionary<SlotTableSpec, TabPage>();
        // step 3
        private readonly Label lblSummary = new Label { AutoSize = true, Padding = new Padding(0, 7, 12, 0), Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold) };
        private readonly CheckBox chkUniverse = new CheckBox { Text = "Also write to universe saves", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        private readonly ListView pendingList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };
        private readonly Label lblStatus = new Label { Dock = DockStyle.Bottom, Height = 20, ForeColor = SystemColors.GrayText };

        private readonly ToolTip tips = new ToolTip { AutoPopDelay = 15000 };
        private readonly Timer ageTimer = new Timer { Interval = 30000 };

        public BatchForm(Func<GameRegion, Task<byte[]>> dumpFromConsole, Func<GameRegion, byte[], bool, Task<List<string>>> injectIntoConsole) {
            this.dumpFromConsole = dumpFromConsole;
            this.injectIntoConsole = injectIntoConsole;
            Text = "WWE 2k19 Slot Batch Builder";
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            Size = new Size(1040, 760);
            MinimumSize = new Size(820, 600);
            StartPosition = FormStartPosition.CenterParent;
            BuildLayout();
            EnableFileDrop(this);
            RefreshAll();

            ageTimer.Tick += (s, e) => RefreshBaseLabels();
            ageTimer.Start();
            FormClosed += (s, e) => { ageTimer.Dispose(); tips.Dispose(); };
            FormClosing += (s, e) => {
                if (e.CloseReason != CloseReason.UserClosing) return;
                if (working) {
                    e.Cancel = MessageBox.Show(this, "The PS4 is still working on your request. Close anyway? (It will finish in the background.)",
                        "Busy", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes;
                    if (e.Cancel) return;
                }
                if (batch != null && batch.Entries.Count > 0 &&
                    MessageBox.Show(this, $"{batch.Summary()}, not injected or saved yet. Close and lose them?",
                        "Unsaved changes", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    e.Cancel = true;
            };
        }

        private SlotTableSpec CurrentSpec => tabs.SelectedTab == pages[M] ? M : P;
        private int? SelectedSlot => (slotList.SelectedItem as SlotItem)?.Slot;

        private sealed class SlotItem {
            public int Slot; public string Text;
            public override string ToString() => Text;
        }

        private static string TableName(SlotTableSpec spec) => spec == P ? "Wrestler info" : "Moveset";

        // ================= layout =================

        private static Label StatusLabel() => new Label { AutoSize = true, Padding = new Padding(0, 7, 12, 0) };

        private Button Btn(string text, string tip, EventHandler click) {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 3, 6, 3) };
            b.Click += click;
            if (tip != null) tips.SetToolTip(b, tip);
            return b;
        }

        private static FlowLayoutPanel Row(DockStyle dock, params Control[] controls) {
            var p = new FlowLayoutPanel { Dock = dock, AutoSize = true, WrapContents = true, Padding = new Padding(2) };
            p.Controls.AddRange(controls);
            return p;
        }

        private static GroupBox Step(string title, DockStyle dock) =>
            new GroupBox { Text = title, Dock = dock, Padding = new Padding(8), Font = new Font(SystemFonts.DefaultFont, FontStyle.Bold) };

        // GroupBox font is bold for the title; keep its contents regular.
        private static void Regular(Control c) => c.Font = new Font(SystemFonts.DefaultFont, FontStyle.Regular);

        private void BuildLayout() {
            // ---- step 1: tables ----
            var step1 = Step("1  Get the current tables from your PS4 (or open dump files)", DockStyle.Top);
            step1.Height = 140; // fixed: AutoSize groupboxes with docked rows measure unreliably; scales with DPI
            var step1Rows = new Panel { Dock = DockStyle.Top, AutoSize = true };
            step1Rows.Controls.Add(Row(DockStyle.Top,
                new Label { Text = "Moveset:", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Width = 90 },
                Btn("Open file...", "Open a movesets dump (0x159E48 bytes)", (s, e) => OpenBaseFile(M)),
                lblMovesetBase));
            step1Rows.Controls.Add(Row(DockStyle.Top,
                new Label { Text = "Wrestler info:", AutoSize = true, Padding = new Padding(0, 7, 0, 0), Width = 90 },
                Btn("Open file...", "Open a wrestler info dump (0x30544 bytes)", (s, e) => OpenBaseFile(P)),
                lblPofoBase));
            var dumpBoth = Btn("Dump both from PS4", "Read both tables from the game right now (game at the title screen). Recommended.", async (s, e) => await DumpBoth());
            var help = new LinkLabel { Text = "How to use: tekken57's video", AutoSize = true, Padding = new Padding(12, 7, 0, 0) };
            help.LinkClicked += (s, e) => OpenUrl(VideoUrl);
            step1Rows.Controls.Add(Row(DockStyle.Top, dumpBoth, help));
            Regular(step1Rows);
            step1.Controls.Add(step1Rows);

            // ---- step 2: pick + change ----
            var step2 = Step("2  Pick a superstar and change it", DockStyle.Fill);

            var left = new Panel { Dock = DockStyle.Left, Width = 290, Padding = new Padding(0, 0, 8, 0) };
            var listHost = new Panel { Dock = DockStyle.Fill };
            listHost.Controls.Add(slotList);
            listHost.Controls.Add(emptyList);
            left.Controls.Add(listHost);
            left.Controls.Add(new Label { Dock = DockStyle.Bottom, Height = 30, ForeColor = SystemColors.GrayText,
                Text = "PS4 has 409 slots (0-408).\n* = changed" });
            left.Controls.Add(onlyChanged);
            left.Controls.Add(search);
            left.Controls.Add(new Label { Dock = DockStyle.Top, Height = 18, Text = "Search by name or slot number:" });
            search.TextChanged += (s, e) => FillSlotList();
            onlyChanged.CheckedChanged += (s, e) => FillSlotList();
            slotList.SelectedIndexChanged += (s, e) => RefreshSlot();

            foreach (var spec in Specs) {
                var g = new DataGridView {
                    Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect,
                    BackgroundColor = SystemColors.Window
                };
                g.Columns.Add(new DataGridViewTextBoxColumn { Name = "Field", HeaderText = "Field", ReadOnly = true, FillWeight = 38 });
                g.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value (type 190 or 0xBE)", FillWeight = 22 });
                g.Columns.Add(new DataGridViewTextBoxColumn { Name = "Base", HeaderText = "Was", ReadOnly = true, FillWeight = 14 });
                g.Columns.Add(new DataGridViewTextBoxColumn { Name = "Note", HeaderText = "Note", ReadOnly = true, FillWeight = 26 });
                g.CellValidating += (s, e) => Grid_CellValidating(spec, e);
                g.CellEndEdit += (s, e) => Grid_CellEndEdit(spec, e);
                grids[spec] = g;
                var page = new TabPage(TableName(spec)) { Padding = new Padding(4) };
                page.Controls.Add(g);
                pages[spec] = page;
                tabs.TabPages.Add(page);
            }
            tabs.SelectedIndexChanged += (s, e) => RefreshSlot();

            var right = new Panel { Dock = DockStyle.Fill };
            right.Controls.Add(tabs);
            right.Controls.Add(Row(DockStyle.Top,
                Btn("Import file... (or drop files here)", "Put a pofo or moveset file into this slot. The file size tells which table it is:\n" + SlotTable.AcceptedSizesText(), (s, e) => ImportViaDialog()),
                Btn("Copy from slot...", "Copy another superstar's wrestler info and/or moveset into this slot", (s, e) => CopyFromSlot()),
                Btn("Export slot...", "Save this slot (current tab) as a small file you can reuse or share", (s, e) => ExportSlot()),
                Btn("Revert slot", "Undo every change to this slot (current tab)", (s, e) => RevertSlot())));
            right.Controls.Add(lblSlot);

            var step2Body = new Panel { Dock = DockStyle.Fill };
            step2Body.Controls.Add(right);
            step2Body.Controls.Add(left);
            Regular(step2Body);
            step2.Controls.Add(step2Body);

            // ---- step 3: apply ----
            var step3 = Step("3  Apply your changes", DockStyle.Bottom);
            step3.Height = 210;
            pendingList.Columns.Add("Table", 100);
            pendingList.Columns.Add("Slot", 50);
            pendingList.Columns.Add("Superstar", 230);
            pendingList.Columns.Add("From", 330);
            pendingList.DoubleClick += (s, e) => JumpToPending();
            tips.SetToolTip(pendingList, "Double-click a change to jump to it");
            var step3Body = new Panel { Dock = DockStyle.Fill };
            step3Body.Controls.Add(pendingList);
            step3Body.Controls.Add(Row(DockStyle.Top,
                lblSummary,
                chkUniverse,
                Btn("Inject into PS4 now", "Write the changed tables into the running game (same safety checks as Poke)", async (s, e) => await InjectAll()),
                Btn("Save files...", "Save full wrestler info / movesets files (same format as the dumps, opens in the Steam save editors)", (s, e) => SaveFiles()),
                Btn("Remove selected", "Drop the selected changes", (s, e) => RemoveSelectedPending())));
            Regular(step3Body);
            step3.Controls.Add(step3Body);
            tips.SetToolTip(chkUniverse, "Same as the main window's checkbox: also writes universe 1-3 copies (skipped where a universe does not exist)");

            Controls.Add(step2);
            Controls.Add(step3);
            Controls.Add(step1);
            Controls.Add(lblStatus);
        }

        // WinForms only delivers a drop to the control under the cursor, so every control accepts files.
        private void EnableFileDrop(Control c) {
            c.AllowDrop = true;
            c.DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            c.DragDrop += (s, e) => ImportFiles((string[])e.Data.GetData(DataFormats.FileDrop));
            foreach (Control child in c.Controls) EnableFileDrop(child);
        }

        private static void OpenUrl(string url) {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Could not open the browser: " + ex.Message + "\n" + url); }
        }

        // ================= refresh =================

        private void RefreshAll() {
            RefreshBaseLabels();
            RefreshPending();
            FillSlotList();
            RefreshSlot();
        }

        private bool IsStale(SlotTableSpec spec) =>
            baseInfo.TryGetValue(spec, out var info) && (DateTime.Now - info.Time).TotalMinutes > StaleMinutes;

        private void RefreshBaseLabels() {
            SetBaseLabel(lblPofoBase, P);
            SetBaseLabel(lblMovesetBase, M);
        }

        private void SetBaseLabel(Label label, SlotTableSpec spec) {
            if (!baseInfo.TryGetValue(spec, out var info)) {
                label.Text = "not loaded yet";
                label.ForeColor = SystemColors.GrayText;
                return;
            }
            int mins = (int)Math.Max(0, (DateTime.Now - info.Time).TotalMinutes);
            label.Text = $"✓ {info.Source}, {(mins == 0 ? "just now" : mins + " min old")}" + (IsStale(spec) ? "  (old: dump again before injecting)" : "");
            label.ForeColor = IsStale(spec) ? Color.DarkRed : Color.DarkGreen;
        }

        private HashSet<int> ChangedSlots(SlotTableSpec spec) =>
            new HashSet<int>(batch?.Entries.Where(e => e.Spec == spec).Select(e => e.Slot) ?? Enumerable.Empty<int>());

        private void FillSlotList() {
            int? keep = SelectedSlot;
            string q = search.Text.Trim();
            var changed = new HashSet<int>(ChangedSlots(P).Concat(ChangedSlots(M)));
            slotList.BeginUpdate();
            slotList.Items.Clear();
            for (int s = 0; s < P.SlotCount; s++) {
                string name = Wwe2k19SlotNames.Get(s);
                if (q.Length > 0 && name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && s.ToString() != q) continue;
                if (onlyChanged.Checked && !changed.Contains(s)) continue;
                slotList.Items.Add(new SlotItem { Slot = s, Text = $"{s:000} {(changed.Contains(s) ? "*" : " ")} {name}" });
            }
            slotList.EndUpdate();
            emptyList.Visible = slotList.Items.Count == 0;
            emptyList.Text = onlyChanged.Checked && changed.Count == 0 ? "No changed slots yet." : "No slots match.";
            slotList.Visible = !emptyList.Visible;
            if (keep.HasValue) {
                var match = slotList.Items.Cast<SlotItem>().FirstOrDefault(i => i.Slot == keep.Value);
                if (match != null) slotList.SelectedItem = match;
            }
        }

        private void RefreshSlot() {
            loadingGrid = true;
            try {
                foreach (var spec in Specs) {
                    var g = grids[spec];
                    g.Rows.Clear();
                    bool changedHere = SelectedSlot.HasValue && ChangedSlots(spec).Contains(SelectedSlot.Value);
                    pages[spec].Text = TableName(spec) + (changedHere ? " *" : "");
                    if (!SelectedSlot.HasValue || batch == null || !batch.HasBase(spec)) continue;
                    int slot = SelectedSlot.Value;
                    byte[] current = batch.CurrentSlot(spec, slot), original = batch.BaseSlot(spec, slot);
                    foreach (var f in Wwe2k19Fields.For(spec)) {
                        uint v = f.Read(current), was = f.Read(original);
                        int i = g.Rows.Add(f.Name, v.ToString(), was.ToString(), f.SizeFromSpacing ? "" : "size unverified");
                        g.Rows[i].Tag = f;
                        if (v != was) g.Rows[i].DefaultCellStyle.Font = new Font(g.Font, FontStyle.Bold);
                    }
                }

                if (!SelectedSlot.HasValue) { lblSlot.Text = "Pick a superstar on the left."; return; }
                int sel = SelectedSlot.Value;
                var spec2 = CurrentSpec;
                string head = $"Slot {sel} · {Wwe2k19SlotNames.Get(sel)}";
                if (batch == null || !batch.HasBase(spec2)) { lblSlot.Text = head + $"  (load the {TableName(spec2).ToLower()} table in step 1)"; return; }
                var entry = batch.Entries.FirstOrDefault(e => e.Spec == spec2 && e.Slot == sel);
                lblSlot.Text = head + (entry == null ? "  · unchanged" : "  · CHANGED from " + entry.Source);
            }
            finally { loadingGrid = false; }
        }

        private void RefreshPending() {
            pendingList.BeginUpdate();
            pendingList.Items.Clear();
            foreach (var e in batch?.Entries ?? Enumerable.Empty<SlotBatch.Entry>())
                pendingList.Items.Add(new ListViewItem(new[] { TableName(e.Spec), e.Slot.ToString(), Wwe2k19SlotNames.Get(e.Slot), e.Source }) { Tag = e });
            pendingList.EndUpdate();
            lblSummary.Text = batch?.Summary() ?? "No changes yet";
        }

        private void AfterChange() { RefreshPending(); FillSlotList(); RefreshSlot(); }

        private void Status(string text) { if (!IsDisposed) lblStatus.Text = text; }

        // ================= step 1: tables =================

        private void OpenBaseFile(SlotTableSpec spec) {
            using (var d = new OpenFileDialog { Title = $"Open {TableName(spec).ToLower()} dump", Filter = "All files (*.*)|*.*", FileName = spec.Region.FileName + "*" }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { SetBase(spec, File.ReadAllBytes(d.FileName), Path.GetFileName(d.FileName), File.GetLastWriteTime(d.FileName)); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Cannot use this file"); }
            }
        }

        // Dumps the tables (both unless told otherwise). Returns true if every requested table was read.
        private async Task<bool> DumpBoth(IEnumerable<SlotTableSpec> which = null) {
            if (working) return false;
            working = true;
            UseWaitCursor = true;
            try {
                foreach (var spec in which ?? Specs) {
                    Status($"Dumping {TableName(spec).ToLower()} from the PS4...");
                    byte[] bytes = await dumpFromConsole(spec.Region); // main window shows the message on failure
                    if (IsDisposed) return false;
                    if (bytes == null) { Status("Dump stopped."); return false; }
                    SetBase(spec, bytes, "PS4 dump", DateTime.Now);
                }
                Status("Tables loaded from the PS4.");
                return true;
            }
            catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, "Dump failed"); return false; }
            finally {
                working = false;
                if (!IsDisposed) UseWaitCursor = false;
            }
        }

        // Replacing a table keeps pending changes: each is re-applied (ones that now match the table drop out).
        private int SetBase(SlotTableSpec spec, byte[] bytes, string source, DateTime time) {
            var table = new SlotTable(spec, bytes); // size check throws with expected/actual sizes
            var old = batch?.Entries.ToList() ?? new List<SlotBatch.Entry>();
            bases[spec] = table;
            baseInfo[spec] = (source, time);
            batch = new SlotBatch(bases.TryGetValue(P, out var p) ? p : null, bases.TryGetValue(M, out var m) ? m : null);
            int dropped = old.Count(e => batch.Assign(e.Spec, e.Slot, e.Bytes, e.Source) == AssignResult.NoChange);
            RefreshAll();
            return dropped;
        }

        // ================= step 2: change =================

        private bool RequireSlot(out int slot) {
            slot = SelectedSlot ?? -1;
            if (slot >= 0) return true;
            MessageBox.Show(this, "Pick a superstar on the left first.");
            return false;
        }

        private bool RequireBase(SlotTableSpec spec) {
            if (batch != null && batch.HasBase(spec)) return true;
            MessageBox.Show(this, $"Load the {TableName(spec).ToLower()} table first (step 1).");
            return false;
        }

        private void ImportViaDialog() {
            if (!RequireSlot(out _)) return;
            using (var d = new OpenFileDialog { Title = "Import into slot " + SelectedSlot, Filter = "All files (*.*)|*.*", Multiselect = true }) {
                if (d.ShowDialog(this) == DialogResult.OK) ImportFiles(d.FileNames);
            }
        }

        // Each file goes to the table its size belongs to; several files are handled in turn with one summary.
        private void ImportFiles(string[] paths) {
            if (paths == null || paths.Length == 0 || !RequireSlot(out int slot)) return;
            var report = new List<string>();
            SlotTableSpec lastSpec = null;
            foreach (var path in paths) {
                string name = Path.GetFileName(path);
                try {
                    if (Directory.Exists(path)) { report.Add($"{name}: skipped (folder)"); continue; }
                    byte[] file = File.ReadAllBytes(path);
                    if (!SlotTable.TryDetect(file.Length, out var spec, out bool fullDump)) {
                        report.Add($"{name}: not a slot or dump file ({file.Length} bytes). Accepted: {SlotTable.AcceptedSizesText()}.");
                        continue;
                    }
                    if (batch == null || !batch.HasBase(spec)) { report.Add($"{name}: load the {TableName(spec).ToLower()} table first (step 1)."); continue; }
                    int? from = null;
                    if (fullDump) {
                        from = PromptSlot($"{name} is a full {TableName(spec).ToLower()} dump.\nTake which slot from it?", slot);
                        if (!from.HasValue) { report.Add($"{name}: cancelled"); continue; }
                    }
                    var result = batch.Assign(spec, slot, SlotTable.ExtractSlot(spec, file, from), name + (from.HasValue ? $" slot {from}" : ""));
                    lastSpec = spec;
                    report.Add($"{name}: {TableName(spec).ToLower()} " + (result == AssignResult.NoChange ? "is identical, nothing changed" :
                        result == AssignResult.Replaced ? "replaced an earlier change" : "added"));
                }
                catch (Exception ex) { report.Add($"{name}: {ex.Message}"); }
            }
            if (lastSpec != null) tabs.SelectedTab = pages[lastSpec];
            AfterChange();
            MessageBox.Show(this, string.Join("\n", report), $"Import into slot {slot} ({Wwe2k19SlotNames.Get(slot)})");
        }

        private void CopyFromSlot() {
            if (!RequireSlot(out int to)) return;
            if (batch == null) { RequireBase(P); return; }
            using (var f = new Form { Text = "Copy from slot", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                                      ClientSize = new Size(460, 170), MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi })
            using (var num = new NumericUpDown { Minimum = 0, Maximum = P.SlotCount - 1, Value = to, Location = new Point(12, 40), Width = 80 }) {
                var name = new Label { Location = new Point(100, 43), AutoSize = true, Text = Wwe2k19SlotNames.Get(to) };
                num.ValueChanged += (s, e) => name.Text = Wwe2k19SlotNames.Get((int)num.Value);
                var cP = new CheckBox { Text = "Wrestler info", Location = new Point(12, 76), AutoSize = true, Enabled = batch.HasBase(P), Checked = batch.HasBase(P) };
                var cM = new CheckBox { Text = "Moveset", Location = new Point(140, 76), AutoSize = true, Enabled = batch.HasBase(M), Checked = batch.HasBase(M) };
                var ok = new Button { Text = "Copy", DialogResult = DialogResult.OK, Location = new Point(270, 125) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(360, 125) };
                f.Controls.AddRange(new Control[] { new Label { Text = $"Copy into slot {to} ({Wwe2k19SlotNames.Get(to)}) from:", Location = new Point(12, 12), AutoSize = true },
                    num, name, cP, cM, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                int from = (int)num.Value;
                if (from == to) { MessageBox.Show(this, "That is the same slot; nothing to copy."); return; }
                var lines = new List<string>();
                foreach (var (spec, box) in new[] { (P, cP), (M, cM) }) {
                    if (!box.Checked) continue;
                    var r = batch.Copy(spec, from, to);
                    lines.Add($"{TableName(spec)}: " + (r == AssignResult.NoChange ? "already identical" : "copied"));
                }
                if (lines.Count == 0) { MessageBox.Show(this, "Tick wrestler info and/or moveset to copy."); return; }
                AfterChange();
                MessageBox.Show(this, string.Join("\n", lines), $"Copied slot {from} into slot {to}");
            }
        }

        private void ExportSlot() {
            var spec = CurrentSpec;
            if (!RequireSlot(out int slot) || !RequireBase(spec)) return;
            string kind = spec == P ? "pofo" : "moveset";
            using (var d = new SaveFileDialog { FileName = $"{kind}_slot{slot:000}.slot", Filter = "Slot files (*.slot)|*.slot|All files (*.*)|*.*", OverwritePrompt = true }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { FileUtil.WriteAtomic(d.FileName, batch.CurrentSlot(spec, slot)); Status("Exported " + Path.GetFileName(d.FileName)); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export failed"); }
            }
        }

        private void RevertSlot() {
            var spec = CurrentSpec;
            if (!RequireSlot(out int slot) || !RequireBase(spec)) return;
            if (!batch.Remove(spec, slot)) { MessageBox.Show(this, $"This slot's {TableName(spec).ToLower()} has no changes."); return; }
            AfterChange();
        }

        private void Grid_CellValidating(SlotTableSpec spec, DataGridViewCellValidatingEventArgs e) {
            var g = grids[spec];
            if (loadingGrid || g.Columns[e.ColumnIndex].Name != "Value") return;
            var f = (SlotField)g.Rows[e.RowIndex].Tag;
            if (f.TryParse(e.FormattedValue?.ToString(), out _, out string error)) { g.Rows[e.RowIndex].ErrorText = ""; return; }
            g.Rows[e.RowIndex].ErrorText = error;
            e.Cancel = true;
        }

        private void Grid_CellEndEdit(SlotTableSpec spec, DataGridViewCellEventArgs e) {
            var g = grids[spec];
            if (loadingGrid || g.Columns[e.ColumnIndex].Name != "Value" || !SelectedSlot.HasValue || batch == null || !batch.HasBase(spec)) return;
            var f = (SlotField)g.Rows[e.RowIndex].Tag;
            int slot = SelectedSlot.Value;
            if (!f.TryParse(g.Rows[e.RowIndex].Cells[e.ColumnIndex].Value?.ToString(), out uint v, out _)) return;
            byte[] current = batch.CurrentSlot(spec, slot);
            if (f.Read(current) == v) return;
            var previous = batch.Entries.FirstOrDefault(x => x.Spec == spec && x.Slot == slot);
            string src = previous == null ? "field edit" : (previous.Source.EndsWith("+ edits") || previous.Source == "field edit" ? previous.Source : previous.Source + " + edits");
            BeginInvoke((Action)(() => { batch.Assign(spec, slot, f.Write(current, v), src); AfterChange(); })); // after the grid finishes its edit
        }

        private void RemoveSelectedPending() {
            if (batch == null || pendingList.SelectedItems.Count == 0) { MessageBox.Show(this, "Select one or more changes in the list first."); return; }
            foreach (ListViewItem item in pendingList.SelectedItems) {
                var e = (SlotBatch.Entry)item.Tag;
                batch.Remove(e.Spec, e.Slot);
            }
            AfterChange();
        }

        private void JumpToPending() {
            if (pendingList.SelectedItems.Count == 0) return;
            var e = (SlotBatch.Entry)pendingList.SelectedItems[0].Tag;
            search.Text = "";
            onlyChanged.Checked = false;
            FillSlotList();
            slotList.SelectedItem = slotList.Items.Cast<SlotItem>().First(i => i.Slot == e.Slot);
            tabs.SelectedTab = pages[e.Spec];
        }

        // ================= step 3: apply =================

        private List<SlotTableSpec> ChangedTables() =>
            batch == null ? new List<SlotTableSpec>() : Specs.Where(s => batch.HasBase(s) && batch.HasChanges(s)).ToList();

        private bool ConfirmFresh(IEnumerable<SlotTableSpec> specs) {
            var stale = specs.Where(IsStale).Select(TableName).ToList();
            if (stale.Count == 0) return true;
            return MessageBox.Show(this,
                $"The {string.Join(" and ", stale).ToLower()} table is over {StaleMinutes} minutes old. Applying a full table built from it " +
                "puts back every slot you did not change, undoing in-game edits made since then.\n\nContinue anyway?",
                "Old table", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        private async Task InjectAll() {
            if (working) return;
            var specs = ChangedTables();
            if (specs.Count == 0) { MessageBox.Show(this, "No changes to inject yet."); return; }
            if (!ConfirmFresh(specs)) return;
            working = true;
            UseWaitCursor = true;
            var report = new List<string>();
            var injected = new List<SlotTableSpec>();
            try {
                foreach (var spec in specs) { // wrestler info first, then moveset; stop at the first failure
                    Status($"Injecting {TableName(spec).ToLower()} (progress in the main window)...");
                    var lines = await injectIntoConsole(spec.Region, batch.Build(spec), chkUniverse.Checked);
                    if (IsDisposed) return;
                    if (lines == null) { report.Add($"{TableName(spec)}: not injected (see the message from the main window)"); break; }
                    report.AddRange(lines.Select(l => $"{TableName(spec)}: {l}"));
                    if (lines.Any(l => l.StartsWith("FAILED"))) break;
                    injected.Add(spec);
                }
            }
            finally {
                working = false;
                if (!IsDisposed) UseWaitCursor = false;
            }
            if (IsDisposed) return;
            Status(injected.Count > 0 ? "Injected. Trigger a save in the game to keep the changes." : "Nothing was injected.");
            MessageBox.Show(this, string.Join("\n", report), "Inject result");
            if (injected.Count == 0) return;
            if (MessageBox.Show(this, "Dump the injected tables again now?\n\nChanges that are now in the game drop off the list, " +
                    "so anything you change next is compared with what is really on the PS4.", "Refresh tables",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await DumpBoth(injected);
        }

        private void SaveFiles() {
            var specs = ChangedTables();
            if (specs.Count == 0) { MessageBox.Show(this, "No changes to save yet."); return; }
            if (!ConfirmFresh(specs)) return;
            var written = new List<string>();
            foreach (var spec in specs) {
                using (var d = new SaveFileDialog { Title = $"Save {TableName(spec).ToLower()} file", FileName = spec.Region.FileName, Filter = "All files (*.*)|*.*", OverwritePrompt = true }) {
                    if (d.ShowDialog(this) != DialogResult.OK) continue;
                    try { FileUtil.WriteAtomic(d.FileName, batch.Build(spec)); written.Add(d.FileName); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, $"Could not write {TableName(spec).ToLower()}"); }
                }
            }
            if (written.Count > 0)
                MessageBox.Show(this, "Saved:\n" + string.Join("\n", written) + "\n\nOpen them in a 2K19 save editor, or load them in the main window and Poke.", "Files saved");
        }

        // ================= small dialog =================

        private int? PromptSlot(string question, int suggested) {
            using (var f = new Form { Text = "Pick source slot", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                                      ClientSize = new Size(460, 150), MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi })
            using (var num = new NumericUpDown { Minimum = 0, Maximum = P.SlotCount - 1, Value = suggested, Location = new Point(12, 60), Width = 80 }) {
                var q = new Label { Text = question, Location = new Point(12, 12), AutoSize = true };
                var name = new Label { Location = new Point(100, 63), AutoSize = true, Text = Wwe2k19SlotNames.Get(suggested) };
                num.ValueChanged += (s, e) => name.Text = Wwe2k19SlotNames.Get((int)num.Value);
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(270, 108) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(360, 108) };
                f.Controls.AddRange(new Control[] { q, num, name, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? (int)num.Value : (int?)null;
            }
        }
    }
}
