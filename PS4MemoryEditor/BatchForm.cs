using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using PS4_Elf_Loader.Core;

namespace PS4_Elf_Loader {
    // Slot batch builder: fresh base dumps + per-slot imports/field edits -> one full WrestlerInfo file and one
    // Movesets file (same format as *_dump.save). All rules live in Core (SlotTable/SlotBatch/SlotField), tested there.
    public sealed class BatchForm : Form {
        private const int StaleMinutes = 30;

        private readonly Func<GameRegion, Task<byte[]>> dumpFromConsole;
        private readonly Func<GameRegion, byte[], bool> sendToEditor;

        private SlotBatch batch;
        private readonly Dictionary<SlotTableSpec, SlotTable> bases = new Dictionary<SlotTableSpec, SlotTable>();
        private readonly Dictionary<SlotTableSpec, (string Source, DateTime Time)> baseInfo = new Dictionary<SlotTableSpec, (string, DateTime)>();
        private bool loadingGrid;

        private readonly TextBox search = new TextBox { Dock = DockStyle.Top };
        private readonly ListBox slotList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, Font = new Font(FontFamily.GenericMonospace, 9f) };
        private readonly RadioButton rbPofo = new RadioButton { Text = "WrestlerInfo (pofo)", Checked = true, AutoSize = true };
        private readonly RadioButton rbMoveset = new RadioButton { Text = "Moveset", AutoSize = true };
        private readonly Label lblSlot = new Label { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        private readonly Label lblPofoBase = new Label { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        private readonly Label lblMovesetBase = new Label { AutoSize = true, Padding = new Padding(0, 6, 0, 0) };
        private readonly DataGridView grid = new DataGridView {
            Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.CellSelect
        };
        private readonly ListView pendingList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false };
        private readonly Timer ageTimer = new Timer { Interval = 30000 };

        public BatchForm(Func<GameRegion, Task<byte[]>> dumpFromConsole, Func<GameRegion, byte[], bool> sendToEditor) {
            this.dumpFromConsole = dumpFromConsole;
            this.sendToEditor = sendToEditor;
            Text = "WWE 2k19 Slot Batch Builder";
            Size = new Size(1000, 720);
            MinimumSize = new Size(800, 560);
            StartPosition = FormStartPosition.CenterParent;
            BuildLayout();
            FillSlotList();
            RefreshAll();
            ageTimer.Tick += (s, e) => RefreshBaseLabels();
            ageTimer.Start();
            FormClosed += (s, e) => ageTimer.Dispose();
            FormClosing += (s, e) => {
                if (e.CloseReason == CloseReason.UserClosing && batch != null && batch.Entries.Count > 0 &&
                    MessageBox.Show(this, $"{batch.Entries.Count} pending change(s) have not been built. Close and lose them?",
                        "Unsaved batch", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                    e.Cancel = true;
            };
        }

        private SlotTableSpec Spec => rbPofo.Checked ? Wwe2k19.PofoSlots : Wwe2k19.MovesetSlots;
        private int? SelectedSlot => (slotList.SelectedItem as SlotItem)?.Slot;

        private sealed class SlotItem {
            public int Slot; public string Text;
            public override string ToString() => Text;
        }

        // ---------------- layout ----------------

        private static Button Btn(string text, EventHandler click) {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(4, 2, 4, 2) };
            b.Click += click;
            return b;
        }

        private static FlowLayoutPanel Row(params Control[] controls) {
            var p = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4, 2, 4, 2) };
            p.Controls.AddRange(controls);
            return p;
        }

        private void BuildLayout() {
            // left: searchable slot list
            var left = new Panel { Dock = DockStyle.Left, Width = 300, Padding = new Padding(6) };
            var listNote = new Label { Dock = DockStyle.Bottom, Height = 32, Text = "PS4 has 409 slots (0-408). Sheet slots 409-508 are PC-only.\n* = pending change" };
            left.Controls.Add(slotList);
            left.Controls.Add(listNote);
            left.Controls.Add(search);
            left.Controls.Add(new Label { Dock = DockStyle.Top, Text = "Search name or slot number:", Height = 18 });
            search.TextChanged += (s, e) => FillSlotList();
            slotList.SelectedIndexChanged += (s, e) => RefreshSlot();

            // right: slot details + field grid + pending list
            var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Field", HeaderText = "Field", ReadOnly = true, FillWeight = 34 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Offset", HeaderText = "Offset", ReadOnly = true, FillWeight = 10 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "Bytes", ReadOnly = true, FillWeight = 8 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Value", HeaderText = "Value (190 or 0xBE)", FillWeight = 20 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Hex", HeaderText = "Hex", ReadOnly = true, FillWeight = 12 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Note", HeaderText = "Note", ReadOnly = true, FillWeight = 16 });
            grid.CellValidating += Grid_CellValidating;
            grid.CellEndEdit += Grid_CellEndEdit;

            pendingList.Columns.Add("Table", 110);
            pendingList.Columns.Add("Slot", 50);
            pendingList.Columns.Add("Superstar", 220);
            pendingList.Columns.Add("Source", 300);
            pendingList.DoubleClick += (s, e) => JumpToPending();

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 230 };
            bottom.Controls.Add(pendingList);
            bottom.Controls.Add(Row(
                Btn("Remove selected change", (s, e) => RemoveSelectedPending()),
                Btn("Build files...", (s, e) => BuildFiles()),
                Btn("Load WrestlerInfo into editor", (s, e) => SendToEditor(Wwe2k19.PofoSlots)),
                Btn("Load Movesets into editor", (s, e) => SendToEditor(Wwe2k19.MovesetSlots))));
            bottom.Controls.Add(new Label { Dock = DockStyle.Top, Text = "Pending changes (double-click to jump):", Height = 18 });

            rbPofo.CheckedChanged += (s, e) => RefreshSlot();
            right.Controls.Add(grid);
            right.Controls.Add(bottom);
            right.Controls.Add(Row(
                Btn("Import into slot...", (s, e) => ImportIntoSlot()),
                Btn("Export slot...", (s, e) => ExportSlot()),
                Btn("Revert slot", (s, e) => RevertSlot())));
            right.Controls.Add(Row(rbPofo, rbMoveset, lblSlot));

            // top: base dumps
            var top = new Panel { Dock = DockStyle.Top, AutoSize = true };
            top.Controls.Add(Row(
                Btn("Load Movesets base...", (s, e) => LoadBaseFile(Wwe2k19.MovesetSlots)),
                Btn("Dump Movesets from PS4", (s, e) => DumpBase(Wwe2k19.MovesetSlots)),
                lblMovesetBase));
            top.Controls.Add(Row(
                Btn("Load WrestlerInfo base...", (s, e) => LoadBaseFile(Wwe2k19.PofoSlots)),
                Btn("Dump WrestlerInfo from PS4", (s, e) => DumpBase(Wwe2k19.PofoSlots)),
                lblPofoBase));

            Controls.Add(right);
            Controls.Add(left);
            Controls.Add(top);
        }

        // ---------------- refresh ----------------

        private void RefreshAll() {
            RefreshBaseLabels();
            RefreshPending();
            FillSlotList();
            RefreshSlot();
        }

        private bool IsStale(SlotTableSpec spec) =>
            baseInfo.TryGetValue(spec, out var info) && (DateTime.Now - info.Time).TotalMinutes > StaleMinutes;

        private void RefreshBaseLabels() {
            SetBaseLabel(lblPofoBase, Wwe2k19.PofoSlots);
            SetBaseLabel(lblMovesetBase, Wwe2k19.MovesetSlots);
        }

        private void SetBaseLabel(Label label, SlotTableSpec spec) {
            if (!baseInfo.TryGetValue(spec, out var info)) {
                label.Text = "no base loaded";
                label.ForeColor = SystemColors.GrayText;
                return;
            }
            int mins = (int)Math.Max(0, (DateTime.Now - info.Time).TotalMinutes);
            label.Text = $"{info.Source}  ({info.Time:g}, {mins} min old)" + (IsStale(spec) ? "  STALE: dump again before injecting" : "");
            label.ForeColor = IsStale(spec) ? Color.DarkRed : SystemColors.ControlText;
        }

        private HashSet<int> ChangedSlots(SlotTableSpec spec) =>
            new HashSet<int>(batch?.Entries.Where(e => e.Spec == spec).Select(e => e.Slot) ?? Enumerable.Empty<int>());

        private void FillSlotList() {
            int? keep = SelectedSlot;
            string q = search.Text.Trim();
            var changed = ChangedSlots(Spec);
            slotList.BeginUpdate();
            slotList.Items.Clear();
            for (int s = 0; s < Wwe2k19.PofoSlots.SlotCount; s++) {
                string name = Wwe2k19SlotNames.Get(s);
                if (q.Length > 0 && name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && s.ToString() != q) continue;
                slotList.Items.Add(new SlotItem { Slot = s, Text = $"{s:000} {(changed.Contains(s) ? "*" : " ")} {name}" });
            }
            slotList.EndUpdate();
            if (keep.HasValue) {
                var match = slotList.Items.Cast<SlotItem>().FirstOrDefault(i => i.Slot == keep.Value);
                if (match != null) slotList.SelectedItem = match;
            }
        }

        private void RefreshSlot() {
            loadingGrid = true;
            try {
                grid.Rows.Clear();
                if (!SelectedSlot.HasValue) { lblSlot.Text = "Pick a slot on the left."; return; }
                int slot = SelectedSlot.Value;
                if (batch == null || !batch.HasBase(Spec)) {
                    lblSlot.Text = $"Slot {slot} {Wwe2k19SlotNames.Get(slot)}: load or dump a {Spec.Region.Name} base first.";
                    return;
                }
                var entry = batch.Entries.FirstOrDefault(e => e.Spec == Spec && e.Slot == slot);
                lblSlot.Text = $"Slot {slot} {Wwe2k19SlotNames.Get(slot)}: " + (entry == null ? "unchanged (base)" : "CHANGED from " + entry.Source);
                byte[] current = batch.CurrentSlot(Spec, slot);
                foreach (var f in Wwe2k19Fields.For(Spec)) {
                    uint v = f.Read(current);
                    int i = grid.Rows.Add(f.Name, "0x" + f.Offset.ToString("X"), f.Size, v.ToString(), "0x" + v.ToString("X"),
                        f.SizeFromSpacing ? "" : "size unverified");
                    grid.Rows[i].Tag = f;
                }
            }
            finally { loadingGrid = false; }
        }

        private void RefreshPending() {
            pendingList.BeginUpdate();
            pendingList.Items.Clear();
            foreach (var e in batch?.Entries ?? Enumerable.Empty<SlotBatch.Entry>()) {
                var item = new ListViewItem(new[] { e.Spec.Region.Name, e.Slot.ToString(), Wwe2k19SlotNames.Get(e.Slot), e.Source }) { Tag = e };
                pendingList.Items.Add(item);
            }
            pendingList.EndUpdate();
        }

        // ---------------- bases ----------------

        private void LoadBaseFile(SlotTableSpec spec) {
            using (var d = new OpenFileDialog { Title = $"Open {spec.Region.Name} base dump", Filter = "All files (*.*)|*.*", FileName = spec.Region.FileName + "*" }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { SetBase(spec, File.ReadAllBytes(d.FileName), Path.GetFileName(d.FileName), File.GetLastWriteTime(d.FileName)); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Cannot use this base"); }
            }
        }

        private bool dumping;

        private async void DumpBase(SlotTableSpec spec) {
            if (dumping) return; // ignore repeat clicks while a dump is running
            dumping = true;
            UseWaitCursor = true;
            try {
                byte[] bytes = await dumpFromConsole(spec.Region); // runs off the UI thread in the main window
                if (IsDisposed) return;
                if (bytes != null) SetBase(spec, bytes, "PS4 dump", DateTime.Now);
            }
            catch (Exception ex) { if (!IsDisposed) MessageBox.Show(this, ex.Message, "Dump failed"); }
            finally {
                dumping = false;
                if (!IsDisposed) UseWaitCursor = false;
            }
        }

        // Replacing a base keeps pending changes: each is re-applied against the new base (identical ones drop out).
        private void SetBase(SlotTableSpec spec, byte[] bytes, string source, DateTime time) {
            var table = new SlotTable(spec, bytes); // size check throws with expected/actual sizes
            var old = batch?.Entries.ToList() ?? new List<SlotBatch.Entry>();
            bases[spec] = table;
            baseInfo[spec] = (source, time);
            batch = new SlotBatch(bases.TryGetValue(Wwe2k19.PofoSlots, out var p) ? p : null,
                                  bases.TryGetValue(Wwe2k19.MovesetSlots, out var m) ? m : null);
            int dropped = old.Count(e => batch.Assign(e.Spec, e.Slot, e.Bytes, e.Source) == AssignResult.NoChange);
            RefreshAll();
            if (dropped > 0)
                MessageBox.Show(this, $"{dropped} pending change(s) already match the new base and were dropped.", "Base replaced");
        }

        // ---------------- slot actions ----------------

        private bool RequireSlotAndBase(out int slot) {
            slot = SelectedSlot ?? -1;
            if (slot < 0) { MessageBox.Show(this, "Pick a slot first."); return false; }
            if (batch == null || !batch.HasBase(Spec)) { MessageBox.Show(this, $"Load or dump a {Spec.Region.Name} base first."); return false; }
            return true;
        }

        private void Apply(int slot, byte[] bytes, string source) {
            var previous = batch.Entries.FirstOrDefault(e => e.Spec == Spec && e.Slot == slot);
            var result = batch.Assign(Spec, slot, bytes, source);
            RefreshPending();
            FillSlotList();
            RefreshSlot();
            if (result == AssignResult.NoChange)
                MessageBox.Show(this, previous == null ? "That is identical to the base; nothing to change." : "Slot is back to the base; its pending change was removed.");
            else if (result == AssignResult.Replaced && source != null && !source.StartsWith(previous?.Source ?? "\0"))
                MessageBox.Show(this, $"Slot {slot} already had a pending change from \"{previous?.Source}\". It was replaced.");
        }

        private void ImportIntoSlot() {
            if (!RequireSlotAndBase(out int slot)) return;
            using (var d = new OpenFileDialog { Title = $"Import {Spec.Region.Name} into slot {slot}", Filter = "All files (*.*)|*.*" }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try {
                    byte[] file = File.ReadAllBytes(d.FileName);
                    int? fromSlot = null;
                    if (file.Length == Spec.Region.Length) {
                        fromSlot = PromptSlot($"This is a full {Spec.Region.Name} dump. Take which slot from it?", slot);
                        if (!fromSlot.HasValue) return;
                    }
                    byte[] bytes = SlotTable.ExtractSlot(Spec, file, fromSlot);
                    string src = Path.GetFileName(d.FileName) + (fromSlot.HasValue ? $" slot {fromSlot}" : "");
                    Apply(slot, bytes, src);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Import failed"); }
            }
        }

        private void ExportSlot() {
            if (!RequireSlotAndBase(out int slot)) return;
            string kind = Spec == Wwe2k19.PofoSlots ? "pofo" : "moveset";
            using (var d = new SaveFileDialog { FileName = $"{kind}_slot{slot:000}.slot", Filter = "Slot files (*.slot)|*.slot|All files (*.*)|*.*", OverwritePrompt = true }) {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { FileUtil.WriteAtomic(d.FileName, batch.CurrentSlot(Spec, slot)); }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Export failed"); }
            }
        }

        private void RevertSlot() {
            if (!RequireSlotAndBase(out int slot)) return;
            if (!batch.Remove(Spec, slot)) { MessageBox.Show(this, "This slot has no pending change."); return; }
            RefreshPending(); FillSlotList(); RefreshSlot();
        }

        private void RemoveSelectedPending() {
            if (batch == null || pendingList.SelectedItems.Count == 0) return;
            foreach (ListViewItem item in pendingList.SelectedItems) {
                var e = (SlotBatch.Entry)item.Tag;
                batch.Remove(e.Spec, e.Slot);
            }
            RefreshPending(); FillSlotList(); RefreshSlot();
        }

        private void JumpToPending() {
            if (pendingList.SelectedItems.Count == 0) return;
            var e = (SlotBatch.Entry)pendingList.SelectedItems[0].Tag;
            (e.Spec == Wwe2k19.PofoSlots ? rbPofo : rbMoveset).Checked = true;
            search.Text = "";
            FillSlotList();
            slotList.SelectedItem = slotList.Items.Cast<SlotItem>().First(i => i.Slot == e.Slot);
        }

        // ---------------- field editor ----------------

        private void Grid_CellValidating(object sender, DataGridViewCellValidatingEventArgs e) {
            if (loadingGrid || grid.Columns[e.ColumnIndex].Name != "Value") return;
            var f = (SlotField)grid.Rows[e.RowIndex].Tag;
            if (f.TryParse(e.FormattedValue?.ToString(), out _, out string error)) { grid.Rows[e.RowIndex].ErrorText = ""; return; }
            grid.Rows[e.RowIndex].ErrorText = error;
            e.Cancel = true;
        }

        private void Grid_CellEndEdit(object sender, DataGridViewCellEventArgs e) {
            if (loadingGrid || grid.Columns[e.ColumnIndex].Name != "Value" || !SelectedSlot.HasValue || batch == null) return;
            var f = (SlotField)grid.Rows[e.RowIndex].Tag;
            int slot = SelectedSlot.Value;
            if (!f.TryParse(grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value?.ToString(), out uint v, out _)) return;
            byte[] current = batch.CurrentSlot(Spec, slot);
            if (f.Read(current) == v) return;
            var previous = batch.Entries.FirstOrDefault(x => x.Spec == Spec && x.Slot == slot);
            string src = previous == null ? "field edit" : (previous.Source.EndsWith("+ edits") || previous.Source == "field edit" ? previous.Source : previous.Source + " + edits");
            BeginInvoke((Action)(() => Apply(slot, f.Write(current, v), src))); // after the grid finishes its edit
        }

        // ---------------- output ----------------

        private bool ConfirmFresh(IEnumerable<SlotTableSpec> specs) {
            var stale = specs.Where(IsStale).Select(s => s.Region.Name).ToList();
            if (stale.Count == 0) return true;
            return MessageBox.Show(this,
                $"The {string.Join(" and ", stale)} base is over {StaleMinutes} minutes old. Injecting a full table built from it " +
                "puts back every slot you did not change, undoing in-game edits made since that dump.\n\nContinue anyway?",
                "Old base", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes;
        }

        private void BuildFiles() {
            if (batch == null) { MessageBox.Show(this, "Load or dump a base first."); return; }
            var specs = new[] { Wwe2k19.PofoSlots, Wwe2k19.MovesetSlots }.Where(s => batch.HasBase(s) && batch.HasChanges(s)).ToList();
            if (specs.Count == 0) { MessageBox.Show(this, "No pending changes, nothing to build."); return; }
            if (!ConfirmFresh(specs)) return;
            var written = new List<string>();
            foreach (var spec in specs) {
                using (var d = new SaveFileDialog { Title = $"Save batched {spec.Region.Name}", FileName = spec.Region.FileName, Filter = "All files (*.*)|*.*", OverwritePrompt = true }) {
                    if (d.ShowDialog(this) != DialogResult.OK) continue;
                    try { FileUtil.WriteAtomic(d.FileName, batch.Build(spec)); written.Add(d.FileName); }
                    catch (Exception ex) { MessageBox.Show(this, ex.Message, $"Could not write {spec.Region.Name}"); }
                }
            }
            if (written.Count > 0) MessageBox.Show(this, "Wrote:\n" + string.Join("\n", written) + "\n\nLoad them with Load WrestlerInfo / Load Movesets, then Poke.", "Batch built");
        }

        private void SendToEditor(SlotTableSpec spec) {
            if (batch == null || !batch.HasBase(spec)) { MessageBox.Show(this, $"Load or dump a {spec.Region.Name} base first."); return; }
            if (!batch.HasChanges(spec) &&
                MessageBox.Show(this, $"No pending {spec.Region.Name} changes. Load the unchanged base anyway?", "Nothing changed", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
            if (!ConfirmFresh(new[] { spec })) return;
            if (sendToEditor(spec.Region, batch.Build(spec)))
                MessageBox.Show(this, $"{spec.Region.Name} batch is in the editor. Click Poke in the main window to inject it.", "Ready");
        }

        // ---------------- small dialog ----------------

        private int? PromptSlot(string question, int suggested) {
            using (var f = new Form { Text = "Pick source slot", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                                      ClientSize = new Size(420, 130), MinimizeBox = false, MaximizeBox = false })
            using (var num = new NumericUpDown { Minimum = 0, Maximum = Wwe2k19.PofoSlots.SlotCount - 1, Value = suggested, Location = new Point(12, 44), Width = 80 }) {
                var q = new Label { Text = question, Location = new Point(12, 12), AutoSize = true };
                var name = new Label { Location = new Point(100, 47), AutoSize = true, Text = Wwe2k19SlotNames.Get(suggested) };
                num.ValueChanged += (s, e) => name.Text = Wwe2k19SlotNames.Get((int)num.Value);
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(230, 90) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(320, 90) };
                f.Controls.AddRange(new Control[] { q, num, name, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(this) == DialogResult.OK ? (int)num.Value : (int?)null;
            }
        }
    }
}
