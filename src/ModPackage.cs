using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace TelltalePropEditor
{
    /// <summary>A mod inside a .zip or .rar file. The file itself is never changed: Save writes a new one.</summary>
    public sealed class ModPackage : IDisposable
    {
        delegate void Visitor(string name, bool folder, DateTime time, Stream data);

        static readonly Regex Wanted = new Regex(@"^([A-Za-z0-9_. -]+\.ttarch2|_resdesc_[A-Za-z0-9_. -]+\.lua)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public readonly string Source;
        readonly string temp;
        /// <summary>Extracted file to its name inside the package.</summary>
        readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Folder on disk to the folder inside the package, or "" if the whole package is one mod.</summary>
        readonly List<KeyValuePair<string, string>> groups = new List<KeyValuePair<string, string>>();
        readonly List<string> contents = new List<string>();

        public static bool IsPackage(string path) { return Extension(path) == ".zip" || Extension(path) == ".rar"; }
        static string Extension(string path) { return Path.GetExtension(path).ToLowerInvariant(); }

        public ModPackage(string path)
        {
            Source = Path.GetFullPath(path);
            temp = Path.Combine(Path.GetTempPath(), "TelltalePropEditor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            try { Extract(); }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---------------------------------------------------------------- reading

        void Extract()
        {
            // Files get numbered names first: a name from the package is never used as a path until it has passed the check above.
            List<string[]> found = new List<string[]>(); // file on disk, folder in the package, file name, full name in the package
            Read(Source, delegate(string name, bool folder, DateTime time, Stream data)
            {
                int slash = name.LastIndexOf('/');
                string file = name.Substring(slash + 1);
                if (folder || !Wanted.IsMatch(file)) { contents.Add(Mark(name, folder, folder ? "" : Hash(data))); return; }
                string raw = Path.Combine(temp, found.Count + ".raw");
                using (FileStream o = File.Create(raw)) data.CopyTo(o);
                contents.Add(Mark(name, false, HashFile(raw)));
                found.Add(new string[] { raw, slash < 0 ? "" : name.Substring(0, slash), file, name });
            });
            // Episodes may be in folders of their own. If names repeat, the folders are alternatives (option A, option B) and each is a mod.
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool single = true;
            foreach (string[] f in found) if (!seen.Add(f[2])) single = false;
            Dictionary<string, string> made = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] f in found)
            {
                string key = single ? "" : f[1], dir;
                if (!made.TryGetValue(key, out dir))
                {
                    dir = Path.Combine(temp, "mod" + made.Count);
                    Directory.CreateDirectory(dir);
                    made[key] = dir;
                    groups.Add(new KeyValuePair<string, string>(dir, key));
                }
                string target = Path.Combine(dir, f[2]);
                if (File.Exists(target)) throw new FormatException("The archive contains " + f[3] + " twice.");
                File.Move(f[0], target);
                names[target] = f[3];
            }
        }

        public List<Clash> Find(List<string> done, List<string> problems)
        {
            List<Clash> all = new List<Clash>();
            foreach (KeyValuePair<string, string> g in groups)
                foreach (Clash c in ModCheck.Find(g.Key, done, problems)) { c.Folder = g.Value; all.Add(c); }
            return all;
        }

        static string Mark(string name, bool folder, string hash) { return name + "|" + (folder ? "folder" : hash); }

        static string Hash(Stream s) { using (SHA256 h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(s)); }
        static string HashFile(string path) { using (FileStream s = File.OpenRead(path)) return Hash(s); }

        /// <summary>Calls the visitor for everything in a .zip or .rar, in order. All library errors come out as FormatException.</summary>
        static void Read(string path, Visitor visit)
        {
            bool zip = IsZip(path);
            try { if (zip) ReadZip(path, visit); else ReadRar(path, visit); }
            catch (FormatException) { throw; }
            catch (IOException) { throw; }
            catch (UnauthorizedAccessException) { throw; }
            catch (Exception e)
            {
                throw new FormatException(Path.GetFileName(path) + " cannot be read. It may be damaged, incomplete or protected with a password. If WinRAR or 7-Zip can open it, extract it and choose the folder instead. (" + e.Message + ")");
            }
        }

        /// <summary>Goes by the content, because downloads are sometimes named .rar when they are .zip and the other way round.</summary>
        static bool IsZip(string path)
        {
            byte[] b = new byte[4];
            int n;
            using (FileStream s = File.OpenRead(path)) n = s.Read(b, 0, 4);
            if (n == 4 && b[0] == 'P' && b[1] == 'K') return true;
            if (n == 4 && b[0] == 'R' && b[1] == 'a' && b[2] == 'r' && b[3] == '!') return false;
            throw new FormatException(Path.GetFileName(path) + " is not a .zip or .rar file.");
        }

        static FormatException Password(string path)
        {
            return new FormatException(Path.GetFileName(path) + " is protected with a password. Extract it and choose the folder instead.");
        }

        static void ReadZip(string path, Visitor visit)
        {
            // The .NET reader ignores both encryption and checksums, so those come from the library.
            List<long> sums = new List<long>();
            using (SharpCompress.Archives.Zip.ZipArchive check = SharpCompress.Archives.Zip.ZipArchive.Open(path))
                foreach (SharpCompress.Archives.Zip.ZipArchiveEntry e in check.Entries)
                {
                    if (e.IsEncrypted) throw Password(path);
                    sums.Add(e.Crc);
                }
            using (FileStream s = File.OpenRead(path))
            using (ZipArchive z = new ZipArchive(s, ZipArchiveMode.Read))
            {
                if (z.Entries.Count != sums.Count) throw new FormatException(Path.GetFileName(path) + " is damaged.");
                for (int i = 0; i < sums.Count; i++)
                {
                    ZipArchiveEntry e = z.Entries[i];
                    string name = e.FullName.Replace('\\', '/');
                    using (Stream d = e.Open())
                    {
                        Counter c = new Counter(d);
                        visit(name, name.EndsWith("/"), e.LastWriteTime.DateTime, c);
                        c.CopyTo(Stream.Null);
                        if (c.Crc != (uint)sums[i]) throw new FormatException(name + " in the .zip is damaged.");
                    }
                }
            }
        }

        static void ReadRar(string path, Visitor visit)
        {
            using (RarArchive a = RarArchive.Open(path))
            {
                if (a.IsMultipartVolume() && !a.IsFirstVolume()) throw new FormatException("This is a later part of a split .rar. Choose the first part.");
                foreach (RarArchiveEntry e in a.Entries)
                {
                    if (e.IsEncrypted) throw Password(path);
                    if (!e.IsComplete) throw new FormatException("A part of this split .rar is missing. All parts must be in the same folder.");
                }
                List<Stream> parts = new List<Stream>();
                try
                {
                    if (a.IsMultipartVolume()) foreach (string part in Parts(path)) parts.Add(File.OpenRead(part));
                    using (IReader r = parts.Count > 0 ? SharpCompress.Readers.Rar.RarReader.Open(parts) : a.ExtractAllEntries())
                        while (r.MoveToNextEntry())
                        {
                            if (r.Entry.IsDirectory) VisitRar(r.Entry, null, visit);
                            else using (Stream d = r.OpenEntryStream()) VisitRar(r.Entry, d, visit);
                        }
                }
                finally { foreach (Stream p in parts) p.Dispose(); }
            }
        }

        /// <summary>All files of a split .rar: name.part1.rar, name.part2.rar... or the older name.rar, name.r00, name.r01...</summary>
        static List<string> Parts(string first)
        {
            List<string> l = new List<string>();
            Match m = Regex.Match(first, @"^(.*\.part)(\d+)(\.rar)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            string next = first;
            for (int n = 0; File.Exists(next); )
            {
                l.Add(next);
                n++;
                if (m.Success) next = m.Groups[1].Value + (int.Parse(m.Groups[2].Value) + n).ToString("D" + m.Groups[2].Length) + m.Groups[3].Value;
                else next = Path.ChangeExtension(first, null) + "." + (char)('r' + (n - 1) / 100) + ((n - 1) % 100).ToString("D2");
            }
            return l;
        }

        static void VisitRar(IEntry e, Stream d, Visitor visit)
        {
            string name = e.Key.Replace('\\', '/');
            DateTime time = e.LastModifiedTime ?? DateTime.Now;
            if (e.IsDirectory) { visit(name.TrimEnd('/') + "/", true, time, Stream.Null); return; }
            Counter c = new Counter(d);
            visit(name, false, time, c);
            c.CopyTo(Stream.Null); // the checksum is tested at the end of the data
            if (c.Count != e.Size) throw new FormatException(name + " in the .rar is incomplete.");
        }

        /// <summary>Read-only pass-through that counts bytes and computes their CRC32.</summary>
        sealed class Counter : Stream
        {
            readonly Stream s;
            public long Count;
            uint crc = 0xFFFFFFFF;
            static readonly uint[] table = Table();
            public uint Crc { get { return ~crc; } }
            static uint[] Table()
            {
                uint[] t = new uint[256];
                for (uint i = 0; i < 256; i++)
                {
                    uint c = i;
                    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1;
                    t[i] = c;
                }
                return t;
            }
            public Counter(Stream s) { this.s = s; }
            public override int Read(byte[] b, int o, int n) { int r = s.Read(b, o, n); Count += r; for (int i = 0; i < r; i++) crc = (crc >> 8) ^ table[(byte)(crc ^ b[o + i])]; return r; }
            public override bool CanRead { get { return true; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { return Count; } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override long Seek(long o, SeekOrigin w) { throw new NotSupportedException(); }
            public override void SetLength(long l) { throw new NotSupportedException(); }
            public override void Write(byte[] b, int o, int n) { throw new NotSupportedException(); }
        }

        // ---------------------------------------------------------------- writing

        /// <summary>Extracted file to package name, for every file the fix changed (the fix leaves a .bak next to those).</summary>
        Dictionary<string, string> Changed()
        {
            Dictionary<string, string> l = new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> n in names) if (File.Exists(n.Key + ".bak")) l[n.Value] = n.Key;
            return l;
        }

        /// <summary>Only WinRAR can create .rar files; its format is not open for writing.</summary>
        public bool CanSaveRar { get { return !IsZip(Source) && !IsSplit() && FindRar() != null; } }

        bool IsSplit()
        {
            using (RarArchive a = RarArchive.Open(Source)) return a.IsMultipartVolume();
        }

        static string FindRar()
        {
            List<string> places = new List<string>();
            foreach (string key in new string[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WinRAR", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\WinRAR", @"HKEY_CURRENT_USER\SOFTWARE\WinRAR" })
                foreach (string value in new string[] { "exe64", "exe32" })
                {
                    string exe = Registry.GetValue(key, value, null) as string;
                    if (!string.IsNullOrEmpty(exe)) places.Add(Path.GetDirectoryName(exe));
                }
            foreach (string v in new string[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
            {
                string p = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(p)) places.Add(Path.Combine(p, "WinRAR"));
            }
            foreach (string dir in places)
                if (dir != null && File.Exists(Path.Combine(dir, "Rar.exe"))) return Path.Combine(dir, "Rar.exe");
            return null;
        }

        /// <summary>Writes a copy of the package with the changed files, reads it back and compares it with the source. Returns the changed names.</summary>
        public string Save(string target)
        {
            target = Path.GetFullPath(target);
            if (string.Equals(target, Source, StringComparison.OrdinalIgnoreCase)) throw new FormatException("Choose another file name. The original is kept unchanged.");
            Dictionary<string, string> changed = Changed();
            if (changed.Count == 0) throw new FormatException("Nothing was changed.");
            bool rar = Extension(target) == ".rar";
            if (rar && !CanSaveRar) throw new FormatException("A .rar can only be saved with WinRAR installed, from a .rar that is not split. Save as .zip instead.");
            string work = Path.Combine(temp, rar ? "new.rar" : "new.zip");
            if (File.Exists(work)) File.Delete(work);

            if (rar) UpdateRar(work, changed);
            else if (IsZip(Source)) UpdateZip(work, changed);
            else ConvertToZip(work, changed);

            List<string> expected = new List<string>(), written = new List<string>();
            foreach (string c in contents)
            {
                string name = c.Substring(0, c.LastIndexOf('|')), file;
                expected.Add(changed.TryGetValue(name, out file) ? Mark(name, false, HashFile(file)) : c);
            }
            Read(work, delegate(string name, bool folder, DateTime time, Stream data) { written.Add(Mark(name, folder, folder ? "" : Hash(data))); });
            expected.Sort(StringComparer.Ordinal);
            written.Sort(StringComparer.Ordinal);
            if (string.Join("\n", expected.ToArray()) != string.Join("\n", written.ToArray()))
                throw new FormatException("The new archive did not pass the check, so it was not saved." + (rar ? " Save as .zip instead." : ""));

            File.Copy(work, target, true);
            List<string> report = new List<string>(changed.Keys);
            report.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join("\n", report.ToArray()) + "\n";
        }

        void UpdateZip(string work, Dictionary<string, string> changed)
        {
            File.Copy(Source, work);
            File.SetAttributes(work, FileAttributes.Normal);
            using (FileStream s = new FileStream(work, FileMode.Open, FileAccess.ReadWrite))
            using (ZipArchive z = new ZipArchive(s, ZipArchiveMode.Update))
                foreach (ZipArchiveEntry e in new List<ZipArchiveEntry>(z.Entries))
                {
                    string file;
                    if (!changed.TryGetValue(e.FullName.Replace('\\', '/'), out file)) continue;
                    string name = e.FullName;
                    e.Delete();
                    Add(z, name, DateTime.Now, file);
                }
        }

        void ConvertToZip(string work, Dictionary<string, string> changed)
        {
            using (FileStream s = File.Create(work))
            using (ZipArchive z = new ZipArchive(s, ZipArchiveMode.Create))
                Read(Source, delegate(string name, bool folder, DateTime time, Stream data)
                {
                    string file;
                    if (changed.TryGetValue(name, out file)) { Add(z, name, DateTime.Now, file); return; }
                    ZipArchiveEntry e = z.CreateEntry(name);
                    if (time.Year >= 1980 && time.Year <= 2107) e.LastWriteTime = time;
                    if (!folder) using (Stream o = e.Open()) data.CopyTo(o);
                });
        }

        static void Add(ZipArchive z, string name, DateTime time, string file)
        {
            ZipArchiveEntry e = z.CreateEntry(name);
            e.LastWriteTime = time;
            using (Stream o = e.Open())
            using (FileStream i = File.OpenRead(file)) i.CopyTo(o);
        }

        void UpdateRar(string work, Dictionary<string, string> changed)
        {
            File.Copy(Source, work);
            File.SetAttributes(work, FileAttributes.Normal);
            // WinRAR stores a file under its path, so the changed files are laid out as they are in the package.
            string stage = Path.Combine(temp, "stage");
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            StringBuilder list = new StringBuilder();
            foreach (KeyValuePair<string, string> c in changed)
            {
                string[] parts = c.Key.Split('/');
                foreach (string p in parts)
                    if (p.Trim(' ', '.').Length == 0 || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.IndexOfAny(new char[] { ':', '"', '*', '?' }) >= 0)
                        throw new FormatException("The folder name in " + c.Key + " cannot be used. Save as .zip instead.");
                string to = Path.Combine(stage, string.Join(Path.DirectorySeparatorChar.ToString(), parts));
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(c.Value, to, true);
                list.AppendLine(string.Join(Path.DirectorySeparatorChar.ToString(), parts));
            }
            string files = Path.Combine(temp, "files.txt");
            File.WriteAllText(files, list.ToString(), new UnicodeEncoding(false, true));
            ProcessStartInfo i = new ProcessStartInfo(FindRar(), "a -cfg- -y -idq -inul -scul \"" + work + "\" \"@" + files + "\"");
            i.WorkingDirectory = stage;
            i.UseShellExecute = false;
            i.CreateNoWindow = true;
            using (Process p = Process.Start(i))
            {
                p.WaitForExit();
                if (p.ExitCode != 0) throw new FormatException("WinRAR could not update the archive (code " + p.ExitCode + "). Save as .zip instead.");
            }
        }

        // ---------------------------------------------------------------- library

        /// <summary>SharpCompress.dll is stored inside the .exe, so the program stays a single file.</summary>
        public static Assembly LoadLibrary(object sender, ResolveEventArgs e)
        {
            if (new AssemblyName(e.Name).Name != "SharpCompress") return null;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SharpCompress.dll"))
            {
                byte[] b = new byte[s.Length];
                int n = 0, r;
                while (n < b.Length && (r = s.Read(b, n, b.Length - n)) > 0) n += r;
                return Assembly.Load(b);
            }
        }
    }
}
