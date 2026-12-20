using System;
using System.Drawing;
using System.Windows.Forms;
using PS4_Elf_Loader.Core;

namespace PS4_Elf_Loader {
    // Small UI pieces shared by the simple screen and the batch builder.
    internal static class UiHelpers {
        public const string VideoUrl = "https://www.youtube.com/watch?v=Pyz64HosuIc";
        public const string PayloadUrl = "https://github.com/GoldHEN/ps4debug/releases/tag/v1.1.19";

        public static string TableName(SlotTableSpec spec) => spec == Wwe2k19.PofoSlots ? "Wrestler info" : "Moveset";

        public static void OpenUrl(string url) {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Could not open the browser: " + ex.Message + "\n" + url); }
        }

        // Asks for a slot 0-408, showing the superstar name as the number changes. Null when cancelled.
        public static int? PromptSlot(IWin32Window owner, string question, int suggested) {
            using (var f = new Form { Text = "Pick source slot", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
                                      ClientSize = new Size(460, 150), MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.Dpi })
            using (var num = new NumericUpDown { Minimum = 0, Maximum = Wwe2k19.PofoSlots.SlotCount - 1, Value = suggested, Location = new Point(12, 60), Width = 80 }) {
                var q = new Label { Text = question, Location = new Point(12, 12), AutoSize = true };
                var name = new Label { Location = new Point(100, 63), AutoSize = true, Text = Wwe2k19SlotNames.Get(suggested) };
                num.ValueChanged += (s, e) => name.Text = Wwe2k19SlotNames.Get((int)num.Value);
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(270, 108) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(360, 108) };
                f.Controls.AddRange(new Control[] { q, num, name, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(owner) == DialogResult.OK ? (int)num.Value : (int?)null;
            }
        }
    }
}
