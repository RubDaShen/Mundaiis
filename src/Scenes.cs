using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Mundaiis
{
    /// The scenes the living wallpaper can show. One is Mundaiis' own: the meadow that Blockland draws,
    /// whose name here is the empty one. The others are lands read from layout files (each made by
    /// tools\import-world from a world built in Minecraft), named after their files. They are looked for
    /// in two places:
    ///   - inside Mundaiis.exe itself, where build.cmd packs every .land file of assets\lands, so that the
    ///     one file people download has them;
    ///   - the folder assets\lands beside Mundaiis.exe, where there is one: a land that was just imported
    ///     can be picked without building again. A file there stands in for a packed land of its name.
    internal static class Scenes
    {
        public const string Meadow = "";                // the name of the scene Mundaiis draws itself
        const string Ending = ".land";
        const string PackName = "Mundaiis.lands";       // what the packed lands are called inside Mundaiis.exe
        const int PackMark = 0x4B504C4D;                // how they begin: the letters MLPK

        /// A land packed into Mundaiis.exe: its name, and where in the pack it lies.
        sealed class Packed
        {
            public string Name;
            public long At;
            public int Length;
        }

        static readonly List<Packed> packed = ReadPack();

        /// The pack: its mark, how many lands it holds, each one's name and length, and then the lands
        /// themselves (each as its layout file was), one after another.
        static List<Packed> ReadPack()
        {
            var list = new List<Packed>();
            try
            {
                using (Stream pack = Assembly.GetExecutingAssembly().GetManifestResourceStream(PackName))
                {
                    if (pack == null) return list;      // (built without one)
                    var read = new BinaryReader(pack, Encoding.UTF8);
                    if (read.ReadInt32() != PackMark) return list;
                    int count = read.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        var land = new Packed();
                        land.Name = read.ReadString();
                        land.Length = read.ReadInt32();
                        list.Add(land);
                    }
                    long at = pack.Position;
                    foreach (Packed land in list)
                    {
                        if (land.Length < 0 || at + land.Length > pack.Length) throw new InvalidDataException("The packed lands are damaged.");
                        land.At = at;
                        at += land.Length;
                    }
                }
            }
            catch (Exception e)
            {
                ErrorLog.Write(e);
                list.Clear();
            }
            return list;
        }

        static string Folder
        {
            get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "assets", "lands"); }
        }

        /// The file in the folder beside Mundaiis.exe that holds the land of this name, or null if there is none.
        static string FileOf(string name)
        {
            try
            {
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
                string file = Path.Combine(Folder, name + Ending);
                return File.Exists(file) ? file : null;
            }
            catch (Exception) { return null; }
        }

        /// A layout file, opened so that it can be written afresh meanwhile (by an import under way).
        static FileStream Reading(string file)
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        /// The names of the lands there are to pick besides the meadow, in the alphabet's order.
        public static List<string> Names()
        {
            var names = new List<string>();
            foreach (Packed land in packed) names.Add(land.Name);
            try
            {
                string folder = Folder;
                if (Directory.Exists(folder))
                    foreach (string file in Directory.GetFiles(folder, "*" + Ending))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (name.Length == 0 || !file.EndsWith(Ending, StringComparison.OrdinalIgnoreCase)) continue;
                        if (names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase))) continue;
                        try
                        {
                            using (FileStream layout = Reading(file))
                                if (Blockland.Fits(layout)) names.Add(name);    // (one this Mundaiis cannot read is not offered)
                        }
                        catch (Exception) { }
                    }
            }
            catch (Exception) { }
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names;
        }

        /// The scene of that name, as its name is spelt (capitals may differ), or null if there is none.
        public static string Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return Meadow;
            return Names().Find(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        }

        /// When the land of that name was last written, if it is a file in the folder beside Mundaiis.exe: a
        /// land that is imported again can then be shown right away. (The same every time for any other.)
        public static DateTime Stamp(string name)
        {
            try
            {
                string file = FileOf(name);
                return file == null ? DateTime.MinValue : File.GetLastWriteTimeUtc(file);
            }
            catch (Exception) { return DateTime.MinValue; }
        }

        /// Makes the land of that name: the meadow is drawn, any other is read. One that cannot be read
        /// says why in what is thrown.
        public static Blockland Open(string name)
        {
            if (string.IsNullOrEmpty(name)) return new Blockland();
            Packed inside = packed.Find(land => string.Equals(land.Name, name, StringComparison.OrdinalIgnoreCase));
            string file = FileOf(name);
            if (file != null)
            {
                try { return Read(file); }
                catch (Exception)
                {
                    if (inside == null) throw;          // (or else the packed land of its name will do)
                }
            }
            if (inside == null) throw new FileNotFoundException("There is no land called \"" + name + "\".");
            using (Stream pack = Assembly.GetExecutingAssembly().GetManifestResourceStream(PackName))
            using (var layout = new Part(pack, inside.At, inside.Length))
                return new Blockland(layout);
        }

        static Blockland Read(string file)
        {
            try
            {
                using (FileStream layout = Reading(file)) return new Blockland(layout);
            }
            catch (IOException)
            {
                // (it may be in the middle of being imported again: one more try, a moment later)
                Thread.Sleep(500);
                using (FileStream layout = Reading(file)) return new Blockland(layout);
            }
        }

        /// Packs the lands of a folder into one file, which build.cmd then puts inside Mundaiis.exe (see
        /// ReadPack for how it is laid out). Only lands that this Mundaiis can read are taken. Answers what
        /// was done, in words.
        public static string Pack(string folder, string file)
        {
            var names = new List<string>();
            var lands = new List<byte[]>();
            var said = new StringBuilder();
            if (Directory.Exists(folder))
            {
                string[] found = Directory.GetFiles(folder, "*" + Ending);
                Array.Sort(found, StringComparer.OrdinalIgnoreCase);
                foreach (string each in found)
                {
                    if (!each.EndsWith(Ending, StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        byte[] all = File.ReadAllBytes(each);
                        using (var layout = new MemoryStream(all))
                        using (new Blockland(layout)) { }       // (read once in full, as it will be when it is picked)
                        names.Add(Path.GetFileNameWithoutExtension(each));
                        lands.Add(all);
                    }
                    catch (Exception e)
                    {
                        said.AppendLine("  Left out: " + Path.GetFileName(each) + ". " + e.Message);
                    }
                }
            }
            using (var pack = new FileStream(file, FileMode.Create, FileAccess.Write))
            {
                var write = new BinaryWriter(pack, Encoding.UTF8);
                write.Write(PackMark);
                write.Write(names.Count);
                for (int i = 0; i < names.Count; i++)
                {
                    write.Write(names[i]);
                    write.Write(lands[i].Length);
                }
                foreach (byte[] land in lands) write.Write(land);
                write.Flush();
            }
            string list = names.Count == 0 ? "none" : string.Join(", ", names.ToArray());
            return "Scenes packed into Mundaiis.exe from " + folder + ": " + list + Environment.NewLine + said;
        }

        /// A stretch of another stream, to be read from its start to its end and no further.
        sealed class Part : Stream
        {
            readonly Stream whole;
            long left;

            public Part(Stream whole, long at, long length)
            {
                this.whole = whole;
                whole.Position = at;
                left = length;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                if (count > left) count = (int)left;
                if (count <= 0) return 0;
                int got = whole.Read(buffer, offset, count);
                left -= got;
                return got;
            }

            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        }
    }
}
