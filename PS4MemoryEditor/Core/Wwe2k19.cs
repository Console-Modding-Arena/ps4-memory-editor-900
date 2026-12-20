using System.Collections.Generic;
using System.Linq;

namespace PS4_Elf_Loader.Core
{
    public sealed class GameRegion
    {
        public string Name { get; }
        public ulong Address { get; }          // no-ASLR address (base 0x400000), rebase before use
        public int Length { get; }
        public string FileName { get; }
        public ulong[] UniverseAddresses { get; }

        public GameRegion(string name, ulong address, int length, string fileName, params ulong[] universeAddresses)
        {
            Name = name; Address = address; Length = length; FileName = fileName; UniverseAddresses = universeAddresses;
        }

        public IEnumerable<ulong> Targets(bool includeUniverse) =>
            includeUniverse ? new[] { Address }.Concat(UniverseAddresses) : new[] { Address };
    }

    // WWE 2K19 CUSA12320 v1.04 addresses from tekken57's trainer (psxhax thread 8221).
    public static class Wwe2k19
    {
        public static readonly GameRegion WrestlerInfo = new GameRegion("WrestlerInfo", 0x3DCCCA0, 0x30544, "wrestler_info_dump.save", 0x431F298, 0x4509C60, 0x46F4628);
        public static readonly GameRegion Movesets = new GameRegion("Movesets", 0x3C46328, 0x159E48, "movesets_dump.save", 0x43A4100, 0x458EAC8, 0x4779490);
        public static readonly GameRegion Teams = new GameRegion("TeamInfo", 0x3DFDB88, 0xABE0, "teams_dump.save");
        public static readonly GameRegion Money = new GameRegion("Money", 0x42D7720, 4, "money_dump.save");

        public static readonly byte[] MoneyValue = { 0xFF, 0xC9, 0x9A, 0x3B }; // 999,999,999 little-endian

        public static readonly GameRegion[] All = { WrestlerInfo, Movesets, Teams, Money };

        // Per-superstar slots (Pozzum's 1.04 table: 484-byte pofo / 3464-byte moveset, 409 slots on PS4)
        public static readonly SlotTableSpec PofoSlots = new SlotTableSpec(WrestlerInfo, 484);
        public static readonly SlotTableSpec MovesetSlots = new SlotTableSpec(Movesets, 3464);
    }
}
