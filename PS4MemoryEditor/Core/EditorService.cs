using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using libdebug;

namespace PS4_Elf_Loader.Core
{
    // Everything the form does against the console, minus the UI. ps4debug itself never rejects a bad
    // address (unmapped reads come back as zeros, unmapped writes are dropped silently), so every check lives here.
    // libdebug talks over one socket, so every public call holds `gate`: callers on any thread never interleave packets.
    public sealed class EditorService
    {
        public const int ChunkSize = 0x10000;
        private readonly PS4DBG dbg;
        private readonly object gate = new object();

        public EditorService(PS4DBG dbg) { this.dbg = dbg ?? throw new ArgumentNullException(nameof(dbg)); }

        private static string Hex(ulong v) => "0x" + v.ToString("X");

        public (ulong Start, ulong End)[] GetMaps(int pid)
        {
            lock (gate) return dbg.GetProcessMaps(pid).entries.Select(e => (e.start, e.end)).ToArray();
        }

        public ProcessList GetProcessList()
        {
            lock (gate) return dbg.GetProcessList();
        }

        public void LoadElf(int pid, byte[] elf)
        {
            if (elf == null || elf.Length == 0) throw new ArgumentException("ELF file is empty.", nameof(elf));
            lock (gate) dbg.LoadElf(pid, elf);
        }

        public void Disconnect()
        {
            lock (gate) { if (dbg.IsConnected) dbg.Disconnect(); }
        }

        public ulong? DetectImageBase(int pid, out string[] mapNames)
        {
            lock (gate)
            {
                var entries = dbg.GetProcessMaps(pid).entries;
                mapNames = entries.Select(m => m.name).Where(n => !string.IsNullOrEmpty(n)).Distinct().ToArray();
                return MemoryMath.FindImageBase(entries.Select(m => (m.name, m.start)));
            }
        }

        // progress receives bytes done so far, once per chunk
        public byte[] Read(int pid, ulong address, int length, IProgress<long> progress = null)
        {
            if (length <= 0) throw new ArgumentOutOfRangeException(nameof(length), "Length must be at least 1 byte.");
            lock (gate)
            {
                if (!MemoryMath.IsRangeMapped(address, length, GetMaps(pid)))
                    throw new InvalidOperationException($"{Hex(address)} + {Hex((ulong)length)} is not mapped in the selected process.");
                return ReadChunked(pid, address, length, progress);
            }
        }

        public void Write(int pid, ulong address, byte[] data, IProgress<long> progress = null)
        {
            if (data == null || data.Length == 0) throw new ArgumentException("Nothing to write.", nameof(data));
            lock (gate)
            {
                if (!MemoryMath.IsRangeMapped(address, data.Length, GetMaps(pid)))
                    throw new InvalidOperationException($"{Hex(address)} + {Hex((ulong)data.Length)} is not mapped in the selected process.");
                WriteChunked(pid, address, data, progress, 0);
            }
        }

        // Writes a WWE table to its main slot (and universe copies) where each target looks valid.
        // Returns one line per target, each starting with OK, SKIPPED or FAILED. Stops at the first failure.
        public List<string> PokeRegion(int pid, GameRegion region, ulong imageBase, byte[] data, bool includeUniverse, IProgress<long> progress = null)
        {
            if (data == null || data.Length != region.Length)
                throw new ArgumentException($"{region.Name} must be exactly {Hex((ulong)region.Length)} bytes, got {Hex((ulong)(data?.Length ?? 0))}. Nothing was written.", nameof(data));
            lock (gate) return PokeRegionLocked(pid, region, imageBase, data, includeUniverse, progress);
        }

        private List<string> PokeRegionLocked(int pid, GameRegion region, ulong imageBase, byte[] data, bool includeUniverse, IProgress<long> progress)
        {
            long done = 0;
            var maps = GetMaps(pid);
            var report = new List<string>();
            foreach (ulong target in region.Targets(includeUniverse))
            {
                string tag = target == region.Address ? region.Name : $"{region.Name} universe {Hex(target)}";
                ulong addr;
                try { addr = MemoryMath.Rebase(target, imageBase); }
                catch (OverflowException) { report.Add($"SKIPPED {tag}: image base is invalid"); continue; }

                if (!MemoryMath.IsRangeMapped(addr, data.Length, maps)) { report.Add($"SKIPPED {tag}: not mapped"); continue; }
                try
                {
                    // Large tables are never all zero once the title screen is up; 4-byte money can legitimately be 0.
                    if (region.Length >= 0x100 && MemoryMath.IsAllZero(dbg.ReadMemory(pid, addr, Math.Min(region.Length, ChunkSize))))
                    {
                        report.Add($"SKIPPED {tag}: memory is empty (universe not created, wrong game version, or not at title screen)");
                        continue;
                    }
                    WriteChunked(pid, addr, data, progress, done);
                    done += data.Length;
                    report.Add($"OK {tag} at {Hex(addr)}");
                }
                catch (Exception ex)
                {
                    report.Add($"FAILED {tag}: {ex.Message}");
                    break;
                }
            }
            return report;
        }

        public static GameRegion RegionAt(ulong address, ulong imageBase)
        {
            try { return Wwe2k19.All.FirstOrDefault(r => MemoryMath.Rebase(r.Address, imageBase) == address); }
            catch (OverflowException) { return null; } // nonsense base typed in
        }

        private byte[] ReadChunked(int pid, ulong address, int length, IProgress<long> progress)
        {
            var buffer = new byte[length];
            int offset = 0;
            foreach (var c in MemoryMath.Chunks(address, (ulong)length, ChunkSize))
            {
                Array.Copy(dbg.ReadMemory(pid, c.Address, c.Length), 0, buffer, offset, c.Length);
                offset += c.Length;
                progress?.Report(offset);
            }
            return buffer;
        }

        // Chunked so a dropped connection leaves a clear record of how far it got.
        private void WriteChunked(int pid, ulong address, byte[] data, IProgress<long> progress, long doneBefore)
        {
            int offset = 0;
            foreach (var c in MemoryMath.Chunks(address, (ulong)data.Length, ChunkSize))
            {
                byte[] part = new byte[c.Length];
                Array.Copy(data, offset, part, 0, c.Length);
                try { dbg.WriteMemory(pid, c.Address, part); }
                catch (Exception ex)
                {
                    throw new IOException($"Write failed at {Hex(c.Address)} after {Hex((ulong)offset)} of {Hex((ulong)data.Length)} bytes: {ex.Message}", ex);
                }
                offset += c.Length;
                progress?.Report(doneBefore + offset);
            }
        }
    }
}
