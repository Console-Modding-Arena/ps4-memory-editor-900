using System;
using System.IO;

namespace PS4_Elf_Loader.Core
{
    public static class FileUtil
    {
        // Write to a temp file next to the target, then swap it in, so a crash or full disk never leaves half a file.
        public static void WriteAtomic(string path, byte[] data)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("No path.", nameof(path));
            if (data == null) throw new ArgumentException("No data.", nameof(data));
            string tmp = path + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, data);
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                throw;
            }
        }
    }
}
