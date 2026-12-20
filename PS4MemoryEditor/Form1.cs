using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Net;
using System.Net.Sockets;
using System.Windows.Forms;
using System.Threading.Tasks;

using libdebug;
using Be.Windows.Forms;
using PS4_Elf_Loader.Core;

namespace PS4_Elf_Loader {
    public partial class Form1 : Form {
        private const int MaxPeekLength = 0x1000000;     // 16 MB in the hex view
        private const int MaxDumpLength = 0x10000000;    // 256 MB on disk

        public static PS4DBG PS4 = null;
        private EditorService editor = null;
        private string selectedProcess = null;
        private ProcessList pList = null;

        //Memory Viewer
        private static byte[] MemoryData = null;

        //Socket Listener
        private Task socketListener;
        private bool listenerOn = false;
        private static Socket ServerListener;

        // Shared with the simple screen: one connection, one selected game.
        private readonly ConsoleSession session;

        public Form1() : this(NewSession()) { }

        private static ConsoleSession NewSession() {
            var s = new ConsoleSession();
            EnvOverrides.Apply(s, EnvOverrides.Process);
            return s;
        }

        public Form1(ConsoleSession session) {
            this.session = session;
            InitializeComponent();
            // fixed designer layout: scroll instead of hiding the bottom row behind the taskbar on short screens
            AutoScroll = true;
            Height = Math.Min(Height, Screen.PrimaryScreen.WorkingArea.Height);
            textBox1.Text = Properties.Settings.Default.PS4IP;
            comboBox2.Text = Properties.Settings.Default.PS4Version;
            ShowBytes(new byte[0x1000]);
            PickUpSession();
        }

        // Opened from the simple screen: continue with its connection and game instead of starting over.
        private void PickUpSession() {
            if (!session.IsConnected) return;
            PS4 = session.Dbg;
            editor = session.Editor;
            label1.Text = "PS4 Connected";
            if (session.LastProcessList != null) {
                pList = session.LastProcessList;
                foreach (Process p in pList.processes) comboBox1.Items.Add(p.name);
            }
            if (session.Game != null && session.ImageBase.HasValue) {
                selectedProcess = session.Game.name;
                comboBox1.SelectedItem = session.Game.name;
                textBoxBase.Text = Hex(session.ImageBase.Value);
                label1.Text = "Process Selected, base " + Hex(session.ImageBase.Value);
            }
        }

        private void Form1_FormClosing(object sender, FormClosingEventArgs e) {
            Properties.Settings.Default.PS4IP = textBox1.Text;
            Properties.Settings.Default.PS4Version = comboBox2.Text;
            Properties.Settings.Default.Save();
        }

        private const int PayloadConnectTimeoutMs = 5000;

        // ---- shared helpers ----

        private void ShowBytes(byte[] data) {
            MemoryData = data;
            hexBox1.ByteProvider = new DynamicByteProvider(data);
        }

        // What is on screen, including unsaved hex edits.
        private byte[] CurrentBytes() {
            var provider = hexBox1.ByteProvider as DynamicByteProvider;
            return provider != null ? provider.Bytes.ToArray() : MemoryData;
        }

        private bool TryGetProcess(out Process process) {
            process = null;
            if (PS4 == null || !PS4.IsConnected) { MessageBox.Show("Connect to the PS4 first"); return false; }
            if (selectedProcess == null || pList == null) { MessageBox.Show("Select a Process First"); return false; }
            process = pList.FindProcess(selectedProcess);
            if (process == null) { MessageBox.Show("Selected process is gone, update processes"); return false; }
            return true;
        }

        private bool TryGetBase(out ulong imageBase) {
            if (MemoryMath.TryParseHex(textBoxBase.Text, out imageBase) && imageBase != 0) return true;
            MessageBox.Show("Image base is not set. Select the game process (eboot.bin) first, or type the base in hex.");
            return false;
        }

        private static string Hex(ulong v) => "0x" + v.ToString("X");

        // ---- background console work: one operation at a time, UI stays responsive ----

        private bool busy;

        private void SetBusy(bool on) {
            busy = on;
            foreach (Control c in new Control[] { button1, button3, button4, button6, button7, button8, button12 })
                c.Enabled = !on;
        }

        // `work` runs on a pool thread and must not touch controls; `done` runs back on the UI thread.
        private async Task<bool> RunConsole<T>(string status, Func<T> work, Action<T> done, string failMessage) {
            if (busy) { MessageBox.Show("Wait for the current PS4 operation to finish."); return false; }
            SetBusy(true);
            label1.Text = status;
            try {
                T result = await Task.Run(work);
                if (IsDisposed) return false;
                done(result);
                return true;
            }
            catch (Exception ex) {
                if (IsDisposed) return false;
                label1.Text = PS4 != null && !PS4.IsConnected ? "Disconnected, reconnect" : "Error";
                MessageBox.Show(failMessage + "\n" + ex.Message);
                return false;
            }
            finally {
                if (!IsDisposed) SetBusy(false);
            }
        }

        private IProgress<long> StatusProgress(string verb, long total) =>
            new Progress<long>(n => { if (!IsDisposed) label1.Text = $"{verb} {Hex((ulong)n)} / {Hex((ulong)total)}"; });

        private GameRegion RegionAtCurrentBase(ulong address) =>
            MemoryMath.TryParseHex(textBoxBase.Text, out ulong imageBase) && imageBase != 0 ? EditorService.RegionAt(address, imageBase) : null;

        // ---- connection / process ----

        private async void button2_Click(object sender, EventArgs e) {
            string path = Path.Combine(comboBox2.Text, "ps4debug.bin");
            if (!File.Exists(path)) {
                MessageBox.Show($"Missing {path}. Put the GoldHEN ps4debug.bin there.");
                return;
            }
            string ip = textBox1.Text;
            button2.Enabled = false; // no second send while one is in flight
            label1.Text = "Sending ps4debug...";
            try {
                byte[] payload = File.ReadAllBytes(path);
                await Task.Run(() => ConsoleSession.SendPayload(ip, session.BinLoaderPort, payload, PayloadConnectTimeoutMs));
                if (IsDisposed) return;
                label1.Text = "ps4debug Sent!";
            }
            catch(Exception ex) {
                if (IsDisposed) return;
                label1.Text = "Error";
                MessageBox.Show($"Unable to send payload to port {session.BinLoaderPort}. Is GoldHEN BinLoader enabled?\n{ex.Message}");
            }
            finally {
                if (!IsDisposed) button2.Enabled = true;
            }
        }

        private async void button1_Click(object sender, EventArgs e) {
            if (busy) { MessageBox.Show("Wait for the current PS4 operation to finish."); return; }
            PS4DBG dbg;
            try { dbg = new PS4DBG(textBox1.Text, session.DebugPort); } // bad IP text fails here, instantly
            catch (Exception ex) { MessageBox.Show(ex.Message, "Invalid IP"); return; }

            PS4 = null;
            editor = null;
            selectedProcess = null;
            pList = null;
            textBoxBase.Text = "";

            await RunConsole("Connecting...", () => {
                session.Disconnect();
                dbg.Connect();
                return dbg;
            }, connected => {
                session.Adopt(connected);
                PS4 = session.Dbg;
                editor = session.Editor;
                label1.Text = "PS4 Connected";
            }, "Unable to connect to ps4debug on port 744. Was ps4debug.bin loaded?");

            if (IsDisposed && dbg.IsConnected) { try { dbg.Disconnect(); } catch (Exception) { } } // window closed meanwhile
        }

        private async void button3_Click(object sender, EventArgs e) {
            if (editor == null || !PS4.IsConnected) { MessageBox.Show("Connect to the PS4 first"); return; }
            var ed = editor;
            await RunConsole("Reading processes...", () => ed.GetProcessList(), list => {
                pList = list;
                comboBox1.Items.Clear();
                foreach (Process p in list.processes) comboBox1.Items.Add(p.name);
                label1.Text = list.processes.Length + " processes";
            }, "Unable to Grab Processes. Are you connected?");
        }

        private async void button4_Click(object sender, EventArgs e) {
            if (pList == null) { MessageBox.Show("Update Processes First"); return; }
            if (comboBox1.SelectedItem == null) { MessageBox.Show("You cannot select an empty process!"); return; }
            if (editor == null || !PS4.IsConnected) { MessageBox.Show("Connect to the PS4 first"); return; }

            selectedProcess = comboBox1.SelectedItem.ToString();
            textBoxBase.Text = "";
            Process process = pList.FindProcess(selectedProcess);
            if (process == null) { MessageBox.Show("Selected process is gone, update processes"); return; }
            var ed = editor;
            await RunConsole("Reading process maps...", () => {
                ulong? b = ed.DetectImageBase(process.pid, out string[] names);
                return (Base: b, Names: names);
            }, r => {
                if (r.Base.HasValue) {
                    session.SetGame(process, r.Base.Value);
                    textBoxBase.Text = Hex(r.Base.Value);
                    label1.Text = "Process Selected, base " + Hex(r.Base.Value);
                }
                else {
                    label1.Text = "Process Selected, base unknown";
                    MessageBox.Show("Could not find the eboot.bin mapping, so WWE addresses cannot be rebased.\n" +
                        "Is this the game process? Map names seen: " + string.Join(", ", r.Names.Take(30)));
                }
            }, "Unable to read process maps");
        }

        // ---- ELF loader (unchanged behaviour) ----

        private void button5_Click(object sender, EventArgs e) {
            try {
                OpenFileDialog openFileDialog1 = new OpenFileDialog();
                openFileDialog1.Filter = "ELF Files|*.elf";
                openFileDialog1.Title = "Select a  File";

                if (openFileDialog1.ShowDialog() == System.Windows.Forms.DialogResult.OK) {
                    textBox2.Text = openFileDialog1.FileName;
                }
            }
            catch (Exception) {
                label1.Text = "Error";
                MessageBox.Show("Unable to open File Dialog");
            }
        }

        private async void button6_Click(object sender, EventArgs e) {
            if (string.IsNullOrEmpty(textBox2.Text)) { MessageBox.Show("Choose an ELF first"); return; }
            if (!TryGetProcess(out Process process)) return;
            string path = textBox2.Text;
            var ed = editor;
            await RunConsole("Loading ELF...", () => { ed.LoadElf(process.pid, File.ReadAllBytes(path)); return true; },
                _ => label1.Text = "Elf Loaded", "Unable to Load ELF");
        }

        // ---- peek / poke / dump ----

        private async void button7_Click(object sender, EventArgs e) {
            if (!TryGetProcess(out Process process)) return;
            if (!MemoryMath.TryParseHex(textBox3.Text, out ulong address)) { MessageBox.Show("Address must be hex, e.g. 0x1234"); return; }
            if (!MemoryMath.TryParseLength(textBox4.Text, MaxPeekLength, out int length)) { MessageBox.Show($"Length must be hex between 0x1 and {Hex(MaxPeekLength)}"); return; }
            var ed = editor;
            var progress = StatusProgress("Peeking", length);
            await RunConsole("Peeking...", () => ed.Read(process.pid, address, length, progress), data => {
                ShowBytes(data);
                label1.Text = $"Peeked {Hex((ulong)length)} bytes at {Hex(address)}";
            }, "Unable to Peek Memory");
        }

        private async void button8_Click(object sender, EventArgs e) {
            if (!TryGetProcess(out Process process)) return;
            if (!MemoryMath.TryParseHex(textBox3.Text, out ulong address)) { MessageBox.Show("Address must be hex, e.g. 0x1234"); return; }
            byte[] data = CurrentBytes(); // snapshot: edits made while poking are not sent
            if (data == null || data.Length == 0) { MessageBox.Show("Nothing to poke"); return; }
            GameRegion region = RegionAtCurrentBase(address);
            MemoryMath.TryParseHex(textBoxBase.Text, out ulong imageBase);
            bool universe = chkUniverseSave.Checked;
            var ed = editor;

            if (region == null) {
                var progress = StatusProgress("Poking", data.Length);
                await RunConsole("Poking...", () => { ed.Write(process.pid, address, data, progress); return true; },
                    _ => label1.Text = $"Poked {Hex((ulong)data.Length)} bytes at {Hex(address)}", "Unable to Poke Memory");
                return;
            }
            int targets = region.Targets(universe && region.UniverseAddresses.Length > 0).Count();
            var regionProgress = StatusProgress("Poking " + region.Name, (long)data.Length * targets);
            await RunConsole("Poking " + region.Name + "...",
                () => ed.PokeRegion(process.pid, region, imageBase, data, universe && region.UniverseAddresses.Length > 0, regionProgress),
                report => {
                    label1.Text = region.Name + " poke done";
                    MessageBox.Show(string.Join("\n", report), region.Name + " poke");
                }, "Unable to Poke Memory");
        }

        private async void button12_Click(object sender, EventArgs e) {
            if (!TryGetProcess(out Process process)) return;
            if (!MemoryMath.TryParseHex(textBox5.Text, out ulong address)) { MessageBox.Show("Address must be hex, e.g. 0x1234"); return; }
            if (!MemoryMath.TryParseLength(textBox6.Text, MaxDumpLength, out int length)) { MessageBox.Show($"Length must be hex between 0x1 and {Hex(MaxDumpLength)}"); return; }
            if (busy) { MessageBox.Show("Wait for the current PS4 operation to finish."); return; }

            string fileName = RegionAtCurrentBase(address)?.FileName ?? "memoryDump.bin";
            string path;
            using (var dialog = new SaveFileDialog { FileName = fileName, Filter = "All files (*.*)|*.*" }) {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                path = dialog.FileName;
            }
            var ed = editor;
            var progress = StatusProgress("Dumping", length);
            await RunConsole("Dumping...", () => { FileUtil.WriteAtomic(path, ed.Read(process.pid, address, length, progress)); return true; },
                _ => {
                    label1.Text = $"Dumped {Hex((ulong)length)} bytes";
                    MessageBox.Show("Memory dump complete!");
                }, "Unable to Dump Memory");
        }

        // ---- WWE 2k19 ----

        private void SelectRegion(GameRegion region, ulong imageBase) {
            string addr = Hex(MemoryMath.Rebase(region.Address, imageBase));
            string len = Hex((ulong)region.Length);
            textBox3.Text = addr; textBox5.Text = addr;
            textBox4.Text = len;  textBox6.Text = len;
        }

        // Puts a full table into the hex view with Poke/Dump pointed at it (used by file load and the batch builder).
        private bool LoadRegionBytes(GameRegion region, byte[] bytes) {
            if (!TryGetBase(out ulong imageBase)) return false;
            if (bytes == null || bytes.Length != region.Length) {
                MessageBox.Show($"{region.Name} data must be exactly {Hex((ulong)region.Length)} bytes, this is {Hex((ulong)(bytes?.Length ?? 0))}.", "Invalid data");
                return false;
            }
            ShowBytes(bytes);
            SelectRegion(region, imageBase);
            label1.Text = region.Name + " loaded, click Poke";
            return true;
        }

        private void LoadRegionFile(GameRegion region) {
            if (!TryGetBase(out _)) return;
            using (var dialog = new OpenFileDialog { Title = "Open 2k19 PS4 save file", Filter = "All files (*.*)|*.*", FileName = region.FileName + "*" }) {
                if (dialog.ShowDialog() != DialogResult.OK) return;
                try {
                    var info = new FileInfo(dialog.FileName);
                    if (info.Length != region.Length) {
                        MessageBox.Show($"{region.Name} files must be exactly {Hex((ulong)region.Length)} bytes, this one is {Hex((ulong)info.Length)}.", "Invalid file");
                        return;
                    }
                    LoadRegionBytes(region, File.ReadAllBytes(dialog.FileName));
                }
                catch (Exception ex) {
                    MessageBox.Show("Unable to read file\n" + ex.Message, "Invalid file");
                }
            }
        }

        private void btnWrestlerInfo_Click(object sender, EventArgs e) => LoadRegionFile(Wwe2k19.WrestlerInfo);
        private void btnMovesets_Click(object sender, EventArgs e) => LoadRegionFile(Wwe2k19.Movesets);
        private void btnTeamInfo_Click(object sender, EventArgs e) => LoadRegionFile(Wwe2k19.Teams);

        private BatchForm batchForm;

        private void btnBatch_Click(object sender, EventArgs e) {
            if (batchForm == null || batchForm.IsDisposed)
                batchForm = new BatchForm(DumpForBatch, InjectForBatch);
            batchForm.Show(this);
            batchForm.Activate();
        }

        // Batch builder "Inject into PS4": same checked write path as Poke. Null (with a message) when it could not run.
        private async Task<List<string>> InjectForBatch(GameRegion region, byte[] data, bool universe) {
            if (!TryGetProcess(out Process process) || !TryGetBase(out ulong imageBase)) return null;
            bool uni = universe && region.UniverseAddresses.Length > 0;
            List<string> report = null;
            var ed = editor;
            var progress = StatusProgress("Injecting " + region.Name, (long)data.Length * region.Targets(uni).Count());
            await RunConsole("Injecting " + region.Name + "...", () => ed.PokeRegion(process.pid, region, imageBase, data, uni, progress),
                r => { report = r; label1.Text = region.Name + " injected"; }, "Unable to inject " + region.Name);
            return report;
        }

        // Fresh base for the batch builder straight from the console; null (with a message) when not possible.
        private async Task<byte[]> DumpForBatch(GameRegion region) {
            if (!TryGetProcess(out Process process) || !TryGetBase(out ulong imageBase)) return null;
            ulong address;
            try { address = MemoryMath.Rebase(region.Address, imageBase); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Bad image base"); return null; }
            byte[] result = null;
            var ed = editor;
            var progress = StatusProgress("Dumping " + region.Name, region.Length);
            await RunConsole("Dumping " + region.Name + "...", () => ed.Read(process.pid, address, region.Length, progress),
                data => { result = data; label1.Text = region.Name + " dumped for batch"; }, "Unable to dump " + region.Name);
            return result;
        }

        private void btnMoney_Click(object sender, EventArgs e) {
            if (!TryGetBase(out ulong imageBase)) return;
            ShowBytes((byte[])Wwe2k19.MoneyValue.Clone());
            SelectRegion(Wwe2k19.Money, imageBase);
            label1.Text = "Money set, click Poke";
        }

        // ---- socket listener (unchanged) ----

        private void button9_Click(object sender, EventArgs e) {
            var progress = new Progress<string>(s => richTextBox1.AppendText(s));
            listenerOn = true;

            richTextBox1.AppendText("Starting Listener\n");
            socketListener = Task.Factory.StartNew(() => SocketThread(progress), TaskCreationOptions.LongRunning);
        }

        private void button10_Click(object sender, EventArgs e) {
            listenerOn = false;

            IPAddress ipAddress = IPAddress.Parse("127.0.0.1");
            IPEndPoint localEndPoint = new IPEndPoint(ipAddress, 29975);
            Socket signalEnd = new Socket(ipAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            signalEnd.Connect(localEndPoint);
            signalEnd.Send(System.Text.Encoding.ASCII.GetBytes("Stopping Listener\n"));
            signalEnd.Shutdown(SocketShutdown.Both);
            signalEnd.Close();
        }

        private void button11_Click(object sender, EventArgs e) {
            richTextBox1.Clear();
        }


        private void SocketThread(IProgress<string> progress) {
            IPAddress ipAddress = IPAddress.Parse("127.0.0.1");
            IPEndPoint localEndPoint = new IPEndPoint(ipAddress, 29975);
            ServerListener = new Socket(ipAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp);

            try {
                ServerListener.Bind(localEndPoint);
                ServerListener.Listen(100);
            }
            catch(Exception) {
                listenerOn = false;
                progress.Report("Unable to Start Listener\n");
            }

            while(listenerOn) {
                try {
                    Socket client = ServerListener.Accept();

                    byte[] buffer = new byte[0x100];
                    client.Receive(buffer, 0x100, SocketFlags.None);

                    string output = System.Text.Encoding.ASCII.GetString(buffer);
                    progress.Report(output);

                    client.Shutdown(SocketShutdown.Both);
                    client.Close();
                }
                catch(Exception) {
                    listenerOn = false;
                    ServerListener.Close();
                }
            }

            ServerListener.Close();
        }
    }
}
