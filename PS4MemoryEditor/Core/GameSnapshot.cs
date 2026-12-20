using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PS4_Elf_Loader.Core
{
    // The WWE tables as read from the game, saved as a backup folder using tekken57's file names
    // (wrestler_info_dump.save, ... .uni1/.uni2/.uni3) so the files also open in the Steam save editors.
    public sealed class GameSnapshot
    {
        public sealed class Entry
        {
            public GameRegion Region { get; }
            public ulong Target { get; }
            public byte[] Data { get; }
            public string FileName => FileNameFor(Region, Target);
            public Entry(GameRegion region, ulong target, byte[] data) { Region = region; Target = target; Data = data; }
        }

        public IReadOnlyList<Entry> Entries { get; }
        public IReadOnlyList<string> Problems { get; }

        public GameSnapshot(List<Entry> entries, List<string> problems) { Entries = entries; Problems = problems; }

        public byte[] Main(GameRegion region) => Entries.FirstOrDefault(e => e.Region == region && e.Target == region.Address)?.Data;

        private static readonly GameRegion[] Regions = { Wwe2k19.WrestlerInfo, Wwe2k19.Movesets, Wwe2k19.Teams };

        public static string FileNameFor(GameRegion region, ulong target)
        {
            int i = Array.IndexOf(region.UniverseAddresses, target);
            return i < 0 ? region.FileName : $"{region.FileName}.uni{i + 1}";
        }

        // Saves into <root>/yyyyMMdd-HHmmss (suffix -2, -3... if taken). Returns the folder.
        public string Save(string root, DateTime time)
        {
            string name = time.ToString("yyyyMMdd-HHmmss");
            string folder = Path.Combine(root, name);
            for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(root, $"{name}-{n}");
            Directory.CreateDirectory(folder);
            foreach (var e in Entries) FileUtil.WriteAtomic(Path.Combine(folder, e.FileName), e.Data);
            return folder;
        }

        // Loads every known file in the folder; wrong-sized ones are listed in Problems and skipped.
        public static GameSnapshot Load(string folder)
        {
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Backup folder not found: " + folder);
            var entries = new List<Entry>();
            var problems = new List<string>();
            foreach (var region in Regions)
                foreach (ulong target in region.Targets(true))
                {
                    string path = Path.Combine(folder, FileNameFor(region, target));
                    if (!File.Exists(path)) continue;
                    byte[] data = File.ReadAllBytes(path);
                    if (data.Length != region.Length)
                    {
                        problems.Add($"{Path.GetFileName(path)}: {data.Length} bytes, expected {region.Length}; skipped");
                        continue;
                    }
                    entries.Add(new Entry(region, target, data));
                }
            return new GameSnapshot(entries, problems);
        }
    }
}
