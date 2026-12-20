using System;
using System.Globalization;

namespace PS4_Elf_Loader.Core
{
    // Test hooks: the end-to-end UI tests point the app at a fake console on free ports and a temp backups folder.
    // Unset (normal use) means the real ports 744 / 9090 and the Backups folder next to the exe.
    public static class EnvOverrides
    {
        public const string DebugPortVar = "PS4ME_DEBUG_PORT";
        public const string BinLoaderPortVar = "PS4ME_BINLOADER_PORT";
        public const string BackupsDirVar = "PS4ME_BACKUPS_DIR";

        public static bool TryPort(string text, out int port)
        {
            port = 0;
            return int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out port) && port >= 1 && port <= 65535;
        }

        public static void Apply(ConsoleSession session, Func<string, string> env)
        {
            if (TryPort(env(DebugPortVar), out int d)) session.DebugPort = d;
            if (TryPort(env(BinLoaderPortVar), out int b)) session.BinLoaderPort = b;
        }

        public static string BackupsRoot(string defaultRoot, Func<string, string> env)
        {
            string v = env(BackupsDirVar);
            return string.IsNullOrWhiteSpace(v) ? defaultRoot : v;
        }

        public static Func<string, string> Process => Environment.GetEnvironmentVariable;
    }
}
