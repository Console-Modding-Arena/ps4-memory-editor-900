using System;
using System.Linq;
using PS4_Elf_Loader.Core;
using Map = FakePs4Debug.Map;
using Proc = FakePs4Debug.Proc;

// Builds a fake WWE 2K19 process inside FakePs4Debug, shared by the integration and session tests.
public static class TestGame
{
    public const int Pid = 77;

    // eboot text + two adjacent data maps; the split at rel 0x3900000 cuts through the movesets table
    public static Proc Add(FakePs4Debug fake, ulong imageBase, string ebootName = "executable", params ulong[] leaveEmpty)
    {
        var p = new Proc("eboot.bin", Pid);
        p.Maps.Add(new Map("libkernel.sprx", imageBase - 0x10000000, imageBase - 0xF000000, 5)); // lib mapped below eboot
        p.Maps.Add(new Map(ebootName, imageBase, imageBase + 0x3000000, 5));
        p.Maps.Add(new Map(ebootName, imageBase + 0x3000000, imageBase + 0x3900000));
        p.Maps.Add(new Map(ebootName, imageBase + 0x3900000, imageBase + 0x4600000));
        p.Maps.Add(new Map("anon:heap", imageBase + 0x10000000, imageBase + 0x10100000));
        byte seed = 1;
        foreach (var r in Wwe2k19.All)
            foreach (var t in r.Targets(true))
                if (!leaveEmpty.Contains(t)) p.Fill(MemoryMath.Rebase(t, imageBase), r.Length, seed++);
        foreach (var t in Wwe2k19.WrestlerInfo.Targets(true))
            if (!leaveEmpty.Contains(t)) MakeWrestlersRealistic(p, MemoryMath.Rebase(t, imageBase));
        fake.Processes.Add(new Proc("SceShellCore", 50));
        fake.Processes.Add(p);
        return p;
    }

    // Plausible field values (so screenshots of the field editor read like a real roster), rest stays patterned.
    static void MakeWrestlersRealistic(Proc p, ulong table)
    {
        var spec = Wwe2k19.PofoSlots;
        for (int s = 0; s < spec.SlotCount; s++)
        {
            ulong at = table + (ulong)(s * spec.SlotSize);
            byte[] slot = p.Read(at, spec.SlotSize);
            uint weight = 180 + (uint)(s * 7 % 150);
            uint cls = weight <= 205 ? 1u : weight <= 240 ? 2u : weight <= 300 ? 3u : 4u;
            slot = Pofo(slot, characterId: 100 + (uint)s, heightCm: 170 + s % 40, female: s % 9 == 0, weightLbs: weight, weightClass: cls);
            p.Write(at, slot);
        }
    }

    public static byte[] Pofo(byte[] slot, uint characterId, double heightCm, bool female, uint weightLbs, uint weightClass)
    {
        SlotField F(string n) => Wwe2k19Fields.Pofo.Single(f => f.Name == n);
        slot = F("Character ID").Write(slot, characterId);
        slot = F("Height").Write(slot, (uint)Math.Round(heightCm * 20));
        slot = F("Name ID").Write(slot, 3000 + characterId);
        slot = F("Unlock").Write(slot, 1);
        slot = F("Gender").Write(slot, female ? 1u : 0u);
        slot = F("Weight (lbs)").Write(slot, weightLbs);
        slot = F("Weight Class").Write(slot, weightClass);
        return slot;
    }
}
