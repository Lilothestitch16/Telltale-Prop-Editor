using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace TelltalePropEditor
{
    /// <summary>An uncompressed .ttarch2 archive (NCTT container, version 4), as written by modding tools.</summary>
    public sealed class Archive
    {
        public sealed class Entry
        {
            public string Name;
            public byte[] Data;
        }

        const int HeaderSize = 12, EntrySize = 28, NamePage = 0x10000;

        public string Path;
        /// <summary>In the order in which the data is stored.</summary>
        public List<Entry> Entries = new List<Entry>();
        /// <summary>Some tools store a size that is a few bytes larger than the content. Kept as it was.</summary>
        long sizeExtra;

        public static Archive Load(string path)
        {
            byte[] d = File.ReadAllBytes(path);
            if (d.Length < HeaderSize + 12) throw new FormatException("The archive is too small.");
            string magic = Encoding.ASCII.GetString(d, 0, 4);
            if (magic != "NCTT") throw new FormatException("The archive is compressed or encrypted, which the editor does not support.");
            if (Encoding.ASCII.GetString(d, HeaderSize, 4) != "4ATT") throw new FormatException("Unsupported archive version.");
            Archive a = new Archive();
            a.Path = path;
            a.sizeExtra = BitConverter.ToInt64(d, 4) - (d.Length - HeaderSize);
            uint names = BitConverter.ToUInt32(d, 16), count = BitConverter.ToUInt32(d, 20);
            long table = HeaderSize + 12, nameStart = table + (long)count * EntrySize, data = nameStart + names;
            if (data > d.Length) throw new FormatException("The archive is truncated.");
            List<KeyValuePair<long, Entry>> found = new List<KeyValuePair<long, Entry>>();
            for (int i = 0; i < count; i++)
            {
                int p = (int)table + i * EntrySize;
                ulong hash = BitConverter.ToUInt64(d, p);
                long offset = BitConverter.ToInt64(d, p + 8);
                uint size = BitConverter.ToUInt32(d, p + 16);
                long name = nameStart + BitConverter.ToUInt16(d, p + 24) * (long)NamePage + BitConverter.ToUInt16(d, p + 26);
                if (offset < 0 || offset > d.Length - data || size > d.Length - data - offset || name >= data) throw new FormatException("The archive's file table is damaged.");
                int end = (int)name;
                while (end < data && d[end] != 0) end++;
                Entry e = new Entry();
                e.Name = Encoding.UTF8.GetString(d, (int)name, end - (int)name);
                if (Crc64.Of(e.Name) != hash) throw new FormatException("The archive's file table is damaged.");
                e.Data = new byte[size];
                Buffer.BlockCopy(d, (int)(data + offset), e.Data, 0, (int)size);
                found.Add(new KeyValuePair<long, Entry>(offset, e));
            }
            found.Sort(delegate(KeyValuePair<long, Entry> x, KeyValuePair<long, Entry> y)
            {
                int c = x.Key.CompareTo(y.Key);
                return c != 0 ? c : x.Value.Data.Length.CompareTo(y.Value.Data.Length);
            });
            foreach (KeyValuePair<long, Entry> f in found) a.Entries.Add(f.Value);
            if (!PropFile.Same(d, a.Save())) throw new FormatException("The archive has a layout that the editor cannot write back exactly.");
            return a;
        }

        public byte[] Save()
        {
            Dictionary<Entry, long> offsets = new Dictionary<Entry, long>();
            long at = 0;
            foreach (Entry e in Entries) { offsets[e] = at; at += e.Data.Length; }
            List<Entry> sorted = new List<Entry>(Entries);
            sorted.Sort(delegate(Entry x, Entry y) { return Crc64.Of(x.Name).CompareTo(Crc64.Of(y.Name)); });

            MemoryStream names = new MemoryStream(), table = new MemoryStream(), result = new MemoryStream();
            BinaryWriter t = new BinaryWriter(table), w = new BinaryWriter(result);
            foreach (Entry e in sorted)
            {
                t.Write(Crc64.Of(e.Name));
                t.Write(offsets[e]);
                t.Write((uint)e.Data.Length);
                t.Write(0u);
                t.Write((ushort)(names.Length / NamePage));
                t.Write((ushort)(names.Length % NamePage));
                byte[] n = Encoding.UTF8.GetBytes(e.Name);
                names.Write(n, 0, n.Length);
                names.WriteByte(0);
            }
            while (names.Length % NamePage != 0) names.WriteByte(0);

            long length = 12 + table.Length + names.Length + at;
            w.Write(Encoding.ASCII.GetBytes("NCTT"));
            w.Write(length + sizeExtra);
            w.Write(Encoding.ASCII.GetBytes("4ATT"));
            w.Write((uint)names.Length);
            w.Write((uint)Entries.Count);
            w.Write(table.ToArray());
            w.Write(names.ToArray());
            foreach (Entry e in Entries) w.Write(e.Data);
            w.Flush();
            return result.ToArray();
        }
    }

    /// <summary>One file that a mod contains in different versions for different episodes.</summary>
    public sealed class Clash
    {
        public string Mod, File;
        /// <summary>Folder inside a .zip or .rar that holds several versions of the mod, otherwise empty.</summary>
        public string Folder = "";
        /// <summary>Episode or archive set, for example WalkingDead203, and the archive that holds that version.</summary>
        public List<KeyValuePair<string, string>> Places = new List<KeyValuePair<string, string>>();

        public bool IsProp { get { return File.EndsWith(".prop", StringComparison.OrdinalIgnoreCase); } }

        public override string ToString()
        {
            List<string> sets = new List<string>();
            foreach (KeyValuePair<string, string> p in Places) sets.Add(p.Key);
            return File + "   in " + string.Join(", ", sets.ToArray()) + "   (" + (Folder.Length > 0 ? Folder + ": " : "") + Mod + ")";
        }
    }

    /// <summary>
    /// The Telltale Script Editor gives all archives of a mod the same priority and keeps them loaded in every episode.
    /// When a mod changes the same file differently per episode, one version therefore wins everywhere.
    /// </summary>
    public static class ModCheck
    {
        // Mod archives carry the mod's name after the archive type. The game's own archives do not, so they never match.
        static readonly Regex ModArchive = new Regex(
            @"^[A-Za-z0-9]+_pc_(?<set>.+)_(?<kind>data|txmesh|anichore|ms|voice|compressed|uncompressed|all)_(?<mod>[A-Za-z0-9]+)\.ttarch2$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static List<Clash> Find(string folder, List<string> checkedFiles, List<string> problems)
        {
            Dictionary<string, List<KeyValuePair<string, KeyValuePair<string, byte[]>>>> all =
                new Dictionary<string, List<KeyValuePair<string, KeyValuePair<string, byte[]>>>>(StringComparer.OrdinalIgnoreCase);
            List<string> order = new List<string>();
            string[] files = Directory.GetFiles(folder, "*.ttarch2");
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                Match m = ModArchive.Match(Path.GetFileName(f));
                if (!m.Success) continue;
                Archive a;
                try { a = Archive.Load(f); }
                catch (FormatException e) { problems.Add(Path.GetFileName(f) + ": " + e.Message); continue; }
                checkedFiles.Add(f);
                foreach (Archive.Entry e in a.Entries)
                {
                    string key = m.Groups["mod"].Value + "|" + e.Name;
                    if (!all.ContainsKey(key)) { all[key] = new List<KeyValuePair<string, KeyValuePair<string, byte[]>>>(); order.Add(key); }
                    all[key].Add(new KeyValuePair<string, KeyValuePair<string, byte[]>>(m.Groups["set"].Value, new KeyValuePair<string, byte[]>(f, e.Data)));
                }
            }
            Dictionary<string, string> homes = Homes(folder);
            List<Clash> clashes = new List<Clash>();
            foreach (string key in order)
            {
                bool differ = false;
                foreach (KeyValuePair<string, KeyValuePair<string, byte[]>> v in all[key]) if (!PropFile.Same(v.Value.Value, all[key][0].Value.Value)) differ = true;
                if (!differ) continue;
                // No clash when every version is already loaded inside an episode of its own.
                bool separate = true;
                List<string> used = new List<string>();
                foreach (KeyValuePair<string, KeyValuePair<string, byte[]>> v in all[key])
                {
                    string home;
                    if (!homes.TryGetValue(Path.GetFileName(v.Value.Key), out home) || home == Shared || used.Contains(home)) separate = false;
                    used.Add(home);
                }
                if (separate) continue;
                Clash c = new Clash();
                c.Mod = key.Substring(0, key.IndexOf('|'));
                c.File = key.Substring(key.IndexOf('|') + 1);
                foreach (KeyValuePair<string, KeyValuePair<string, byte[]>> v in all[key]) c.Places.Add(new KeyValuePair<string, string>(v.Key, v.Value.Key));
                clashes.Add(c);
            }
            clashes.Sort(delegate(Clash x, Clash y) { return x.IsProp != y.IsProp ? (x.IsProp ? -1 : 1) : string.Compare(x.File, y.File, StringComparison.OrdinalIgnoreCase); });
            return clashes;
        }

        /// <summary>The engine's shared location, which is visible in every episode.</summary>
        const string Shared = "<>";

        static List<GameScript> Scripts(string folder)
        {
            List<GameScript> l = new List<GameScript>();
            foreach (string f in Directory.GetFiles(folder, "_resdesc_*.lua"))
            {
                if (!f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)) continue;
                try { l.Add(GameScript.Load(f)); }
                catch (FormatException) { /* another game's or a damaged script: archives it lists are reported as having no script */ }
            }
            return l;
        }

        static bool Lists(GameScript s, string archive)
        {
            return s.Text.IndexOf("\"" + archive + "\"", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Archive name to the location its files end up in: "&lt;&gt;" or, for example, "&lt;WalkingDead203&gt;".</summary>
        static Dictionary<string, string> Homes(string folder)
        {
            Dictionary<string, string> homes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (GameScript s in Scripts(folder))
                foreach (Match m in Regex.Matches(s.Text, "\"([^\"\\r\\n]+\\.ttarch2)\""))
                {
                    try { homes[m.Groups[1].Value] = s.Get("logicalName") == Shared ? Shared : s.Get("logicalDestination"); }
                    catch (FormatException) { homes[m.Groups[1].Value] = Shared; }
                }
            return homes;
        }

        /// <summary>
        /// Changes the mod's load scripts so that each archive with a clashing file is mounted inside its own episode:
        /// archive -> &lt;mod's own location&gt; -> &lt;WalkingDead203&gt;, which the game only makes visible during that episode.
        /// </summary>
        public static string Separate(List<Clash> clashes)
        {
            Dictionary<string, GameScript> changed = new Dictionary<string, GameScript>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> targets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<GameScript>> folders = new Dictionary<string, List<GameScript>>(StringComparer.OrdinalIgnoreCase);
            foreach (Clash c in clashes)
                foreach (KeyValuePair<string, string> place in c.Places)
                {
                    string folder = Path.GetDirectoryName(place.Value);
                    List<GameScript> scripts;
                    if (!folders.TryGetValue(folder, out scripts)) folders[folder] = scripts = Scripts(folder);
                    string archive = Path.GetFileName(place.Value);
                    List<GameScript> own = scripts.FindAll(delegate(GameScript s) { return Lists(s, archive); });
                    if (own.Count != 1)
                        throw new FormatException((own.Count == 0 ? "No load script (_resdesc_...lua) was found for " : "More than one load script was found for ") + archive +
                            ". Choose the folder, .zip or .rar that contains the whole mod. Nothing was changed.");
                    GameScript script = own[0];
                    // The game's own script for the episode names the location. Without it, only plain episode names are safe to assume.
                    string home = null;
                    string game = "_" + place.Key + ".lua";
                    foreach (GameScript s in scripts) if (Path.GetFileName(s.Path).EndsWith(game, StringComparison.OrdinalIgnoreCase)) home = s.Get("logicalName");
                    if (home == null && Regex.IsMatch(place.Key, @"^[A-Za-z]+\d{3}$")) home = "<" + place.Key + ">";
                    if (home == null || home == Shared) throw new FormatException(place.Key + " is not an episode, so " + archive + " cannot be limited to it. Nothing was changed.");
                    string known;
                    if (targets.TryGetValue(script.Path, out known) && known != home) throw new FormatException(Path.GetFileName(script.Path) + " loads files for several episodes. Nothing was changed.");
                    targets[script.Path] = home;
                    if (changed.ContainsKey(script.Path)) continue;
                    if (script.Get("logicalName") == Shared) script.Set("logicalName", "<" + script.Get("setName") + ">");
                    script.Set("logicalDestination", home);
                    script.Set("enableMode", "constant");
                    changed[script.Path] = script;
                }
            StringBuilder report = new StringBuilder();
            foreach (KeyValuePair<string, GameScript> s in changed)
            {
                string backup = s.Key + ".bak", temp = s.Key + ".tmp";
                if (!File.Exists(backup)) File.Copy(s.Key, backup);
                File.WriteAllBytes(temp, s.Value.Save());
                GameScript.Load(temp);
                File.Delete(s.Key);
                File.Move(temp, s.Key);
                report.AppendLine(Path.GetFileName(s.Key));
            }
            return report.ToString();
        }

        /// <summary>Removes the files from every archive of the mod that contains them. Nothing is written unless all archives can be.</summary>
        public static string Remove(List<Clash> clashes)
        {
            Dictionary<string, Archive> open = new Dictionary<string, Archive>(StringComparer.OrdinalIgnoreCase);
            foreach (Clash c in clashes)
                foreach (KeyValuePair<string, string> p in c.Places)
                {
                    if (!open.ContainsKey(p.Value)) open[p.Value] = Archive.Load(p.Value);
                    open[p.Value].Entries.RemoveAll(delegate(Archive.Entry e) { return string.Equals(e.Name, c.File, StringComparison.OrdinalIgnoreCase); });
                }
            foreach (KeyValuePair<string, Archive> a in open)
                if (a.Value.Entries.Count == 0)
                    throw new FormatException(Path.GetFileName(a.Key) + " would be left empty. Nothing was changed. Uninstall that archive and its _resdesc_ file instead.");
            StringBuilder report = new StringBuilder();
            foreach (KeyValuePair<string, Archive> a in open)
            {
                byte[] d = a.Value.Save();
                string backup = a.Key + ".bak", temp = a.Key + ".tmp";
                if (!File.Exists(backup)) File.Copy(a.Key, backup);
                File.WriteAllBytes(temp, d);
                Archive.Load(temp); // never install something this program cannot read back
                File.Delete(a.Key);
                File.Move(temp, a.Key);
                report.AppendLine(Path.GetFileName(a.Key));
            }
            return report.ToString();
        }

        public static string Report(string folder)
        {
            List<string> done = new List<string>(), problems = new List<string>();
            List<Clash> clashes;
            if (File.Exists(folder)) using (ModPackage p = new ModPackage(folder)) clashes = p.Find(done, problems);
            else clashes = Find(folder, done, problems);
            StringBuilder b = new StringBuilder();
            b.AppendLine(done.Count + " mod archive(s) checked, " + clashes.Count + " clashing file(s).");
            foreach (Clash c in clashes) b.AppendLine("CLASH    " + c);
            foreach (string p in problems) b.AppendLine("SKIPPED  " + p);
            return b.ToString();
        }
    }

    sealed class ModCheckDialog : Form
    {
        readonly CheckedListBox list = new CheckedListBox();
        readonly Button fix = new Button(), separate = new Button();
        /// <summary>True for "own version per episode", false for "remove".</summary>
        public bool KeepSeparate;

        public ModCheckDialog(List<Clash> clashes, List<string> problems)
        {
            Text = "Files that clash between episodes";
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(760, 440);
            MinimumSize = new Size(560, 360);
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = MinimizeBox = false;

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.Padding = new Padding(12);
            t.ColumnCount = 1;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.Controls.Add(Text1("This mod has different versions of these files for different episodes. The Telltale Script Editor keeps all of a mod's " +
                "archives loaded in every episode, so one version is used everywhere."));
            list.Dock = DockStyle.Fill;
            list.CheckOnClick = true;
            list.HorizontalScrollbar = true;
            list.IntegralHeight = false;
            foreach (Clash c in clashes) list.Items.Add(c, c.IsProp);
            t.Controls.Add(list);
            t.Controls.Add(Text1("Use each version only in its own episode (recommended): keeps all of your changes. It edits the mod's _resdesc_ load scripts, " +
                "and applies to everything in the same archives."));
            t.Controls.Add(Text1("Remove from the mod: the game uses its own version of the file and your changes to it are lost. " +
                "Do not remove .skl skeletons that the mod's models need."));
            if (problems.Count > 0) t.Controls.Add(Text1("Not checked:\n" + string.Join("\n", problems.ToArray())));
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Dock = DockStyle.Fill;
            Button close = new Button();
            close.Text = "Close";
            close.AutoSize = fix.AutoSize = separate.AutoSize = true;
            separate.Text = "Use each version only in its own episode";
            separate.Click += delegate { KeepSeparate = true; DialogResult = DialogResult.OK; };
            AcceptButton = separate;
            close.DialogResult = DialogResult.Cancel;
            fix.Text = "Remove from the mod";
            fix.Click += delegate { DialogResult = DialogResult.OK; };
            buttons.Controls.Add(close);
            buttons.Controls.Add(fix);
            buttons.Controls.Add(separate);
            t.Controls.Add(buttons);
            for (int i = 0; i < t.Controls.Count; i++) t.RowStyles.Add(i == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            Controls.Add(t);
            CancelButton = close;
            list.ItemCheck += delegate(object s, ItemCheckEventArgs e)
            {
                int n = list.CheckedItems.Count + (e.NewValue == CheckState.Checked ? 1 : -1);
                fix.Enabled = separate.Enabled = n > 0;
            };
            fix.Enabled = separate.Enabled = list.CheckedItems.Count > 0;
        }

        static Label Text1(string s)
        {
            Label l = new Label();
            l.Text = s;
            l.UseMnemonic = false;
            l.AutoSize = true;
            l.MaximumSize = new Size(720, 0);
            l.Margin = new Padding(3, 3, 3, 8);
            return l;
        }

        public List<Clash> Ticked
        {
            get
            {
                List<Clash> l = new List<Clash>();
                foreach (object o in list.CheckedItems) l.Add((Clash)o);
                return l;
            }
        }
    }
}
