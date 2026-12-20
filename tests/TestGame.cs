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
        fake.Processes.Add(new Proc("SceShellCore", 50));
        fake.Processes.Add(p);
        return p;
    }
}
