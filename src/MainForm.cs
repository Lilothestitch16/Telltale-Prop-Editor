using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace TelltalePropEditor
{
    /// <summary>What a tree node stands for.</summary>
    enum NodeKind { Set, Parents, Parent, Group, Property, Value, Entry, Undecoded }

    sealed class NodeInfo
    {
        public NodeKind Kind;
        public PropSet Set;       // the property set this node belongs to (or is)
        public Group Group;
        public Prop Prop;
        public Val Value;         // the value shown and edited for this node
        public Val Owner;         // list or map that contains this item
        public int Index;
        public string Title;
        /// <summary>True for nodes whose item can be deleted from its owner.</summary>
        public bool Removable;
    }

    public sealed class MainForm : Form
    {
        const int MaxRows = 200, MaxHex = 4096;

        PropFile file;
        string path;
        byte[] savedBytes;
        readonly List<byte[]> undo = new List<byte[]>(), redo = new List<byte[]>();
        readonly List<Row> rows = new List<Row>();

        readonly TreeView tree = new TreeView();
        readonly TextBox filter = new TextBox();
        readonly Label title = new Label(), subtitle = new Label();
        readonly TableLayoutPanel editor = new TableLayoutPanel();
        readonly FlowLayoutPanel actions = new FlowLayoutPanel();
        readonly TextBox hex = new TextBox();
        readonly ToolStripStatusLabel status = new ToolStripStatusLabel(), check = new ToolStripStatusLabel();
        readonly Font mono = new Font(FontFamily.GenericMonospace, 9f);
        readonly ToolTip tips = new ToolTip();
        ToolStripItem miSave, miSaveAs, miUndo, miRedo, miAdd, miDelete, miExport, tbSave, tbUndo, tbRedo, tbAdd, tbDelete, miState, tbState, miTexture, tbTexture, miUp, miDown, tbUp, tbDown, miCopy, tbCopy;
        bool loading;

        /// <summary>One editable text box or check box bound to a leaf value.</summary>
        sealed class Row
        {
            public Control Box;
            public Action<string> Apply;
            public Func<string> Read;
            public string Shown;
        }

        public MainForm(string open)
        {
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96); // sizes below are for 100% scaling
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1120, 720);
            MinimumSize = new Size(760, 480);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { /* the icon is cosmetic */ }
            BuildLayout();
            DragEnter += delegate(object s, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += delegate(object s, DragEventArgs e)
            {
                string[] f = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (f != null && f.Length > 0 && ConfirmDiscard()) Open(f[0]);
            };
            FormClosing += delegate(object s, FormClosingEventArgs e) { if (!ConfirmDiscard()) e.Cancel = true; else Names.SaveLearned(); };
            RefreshAll(null);
            if (open != null) Shown += delegate { Open(open); };
        }

        // ---------------------------------------------------------------- layout

        void BuildLayout()
        {
            SplitContainer split = new SplitContainer();
            split.Dock = DockStyle.Fill;
            split.Size = new Size(1120, 640);
            split.SplitterDistance = 560;
            split.FixedPanel = FixedPanel.None;

            tree.Dock = DockStyle.Fill;
            tree.HideSelection = false;
            tree.ShowNodeToolTips = true;
            tree.BorderStyle = BorderStyle.None;
            tree.AfterSelect += delegate { if (!loading) ShowEditor(); };
            tree.BeforeSelect += delegate(object s, TreeViewCancelEventArgs e) { if (!loading && !Commit()) e.Cancel = true; };
            ContextMenuStrip context = new ContextMenuStrip();
            context.Items.Add("-"); // an empty menu would never open
            context.Opening += delegate(object s, System.ComponentModel.CancelEventArgs e)
            {
                TreeNode at = tree.GetNodeAt(tree.PointToClient(MousePosition));
                if (at != null) tree.SelectedNode = at;
                context.Items.Clear();
                e.Cancel = file == null || Selected == null;
                if (e.Cancel) return;
                TreeNode state = StateNode();
                ContextItem(context, "Add texture...", AddTexture);
                if (state != null)
                {
                    PropSet set = ((NodeInfo)state.Tag).Value.Set;
                    ContextItem(context, "Override a property...", delegate { OverrideProperty(set); });
                }
                ContextItem(context, "Add property...", AddProperty);
                ContextItem(context, "Add state...", delegate { AddState(null); });
                if (CanMove(-1)) ContextItem(context, "Move up", delegate { MoveSelected(-1); });
                if (CanMove(1)) ContextItem(context, "Move down", delegate { MoveSelected(1); });
                if (CanDuplicate) ContextItem(context, "Duplicate...", DuplicateSelected);
                if (Selected.Removable) ContextItem(context, "Delete", DeleteSelected);
            };
            tree.ContextMenuStrip = context;
            tree.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = true; } };

            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 32;
            Label fl = new Label();
            fl.Text = "Filter:";
            fl.AutoSize = true;
            fl.Location = new Point(6, 8);
            filter.Location = new Point(54, 5);
            filter.Width = 480;
            filter.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            filter.TextChanged += delegate { if (Commit()) RefreshAll(PathOf(tree.SelectedNode)); };
            top.Width = 560;
            top.Controls.Add(filter);
            top.Controls.Add(fl);
            split.Panel1.Controls.Add(tree);
            split.Panel1.Controls.Add(top);

            title.Dock = DockStyle.Top;
            title.Font = new Font(Font.FontFamily, Font.Size + 3, FontStyle.Bold);
            title.Height = 32;
            title.Padding = new Padding(8, 6, 8, 0);
            title.AutoEllipsis = true;
            subtitle.Dock = DockStyle.Top;
            subtitle.Height = 24;
            subtitle.Padding = new Padding(9, 2, 8, 0);
            subtitle.ForeColor = SystemColors.GrayText;
            subtitle.AutoEllipsis = true;
            actions.Dock = DockStyle.Top;
            actions.AutoSize = true;
            actions.Padding = new Padding(5, 4, 5, 4);
            editor.Dock = DockStyle.Fill;
            editor.AutoScroll = true;
            editor.Padding = new Padding(8, 4, 20, 8);
            editor.ColumnCount = 2;
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            editor.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            SplitContainer right = new SplitContainer();
            right.Dock = DockStyle.Fill;
            right.Orientation = Orientation.Horizontal;
            right.Size = new Size(556, 640);
            right.SplitterDistance = 470;
            hex.Dock = DockStyle.Fill;
            hex.Multiline = hex.ReadOnly = true;
            hex.WordWrap = false;
            hex.ScrollBars = ScrollBars.Both;
            hex.Font = mono;
            Label hl = new Label();
            hl.Text = "Bytes of the selected item";
            hl.Dock = DockStyle.Top;
            hl.Height = 22;
            hl.Padding = new Padding(8, 3, 0, 0);
            right.Panel1.Controls.Add(editor);
            right.Panel1.Controls.Add(actions);
            right.Panel1.Controls.Add(subtitle);
            right.Panel1.Controls.Add(title);
            right.Panel2.Controls.Add(hex);
            right.Panel2.Controls.Add(hl);
            split.Panel2.Controls.Add(right);

            MenuStrip menu = new MenuStrip();
            ToolStripMenuItem fm = TopMenu(menu, "&File"), em = TopMenu(menu, "&Edit"), tm = TopMenu(menu, "&Tools"), hm = TopMenu(menu, "&Help");
            Item(fm, "&Open...", Keys.Control | Keys.O, OpenDialog);
            miSave = Item(fm, "&Save", Keys.Control | Keys.S, delegate { Save(false); });
            miSaveAs = Item(fm, "Save &as...", Keys.Control | Keys.Shift | Keys.S, delegate { Save(true); });
            fm.DropDownItems.Add(new ToolStripSeparator());
            miExport = Item(fm, "&Export as text...", Keys.None, ExportText);
            fm.DropDownItems.Add(new ToolStripSeparator());
            Item(fm, "E&xit", Keys.None, Close);
            miUndo = Item(em, "&Undo", Keys.None, delegate { Step(undo, redo); });
            miRedo = Item(em, "&Redo", Keys.None, delegate { Step(redo, undo); });
            em.DropDownItems.Add(new ToolStripSeparator());
            miAdd = Item(em, "&Add property...", Keys.Control | Keys.N, AddProperty);
            miState = Item(em, "Add &state...", Keys.Control | Keys.T, delegate { AddState(null); });
            miTexture = Item(em, "Add &texture...", Keys.Control | Keys.Shift | Keys.T, AddTexture);
            em.DropDownItems.Add(new ToolStripSeparator());
            miUp = Item(em, "Move u&p", Keys.Alt | Keys.Up, delegate { MoveSelected(-1); });
            miDown = Item(em, "Move do&wn", Keys.Alt | Keys.Down, delegate { MoveSelected(1); });
            em.DropDownItems.Add(new ToolStripSeparator());
            miCopy = Item(em, "D&uplicate...", Keys.Control | Keys.D, DuplicateSelected);
            miDelete = Item(em, "&Delete selected item", Keys.None, DeleteSelected);
            em.DropDownItems.Add(new ToolStripSeparator());
            Item(em, "&Filter", Keys.Control | Keys.F, delegate { filter.Focus(); filter.SelectAll(); });
            Item(tm, "&Learn names from a game folder...", Keys.None, LearnFolder);
            Item(tm, "Load a &name list...", Keys.None, LoadNames);
            Item(tm, "&Hash calculator...", Keys.None, delegate { Ask.Hash(this); });
            tm.DropDownItems.Add(new ToolStripSeparator());
            Item(tm, "&Verify a folder of .prop files...", Keys.None, VerifyFolder);
            ToolStripMenuItem clash = new ToolStripMenuItem("&Fix episode clashes in a mod");
            tm.DropDownItems.Add(clash);
            Item(clash, "In a &folder...", Keys.None, FixFolder);
            Item(clash, "In a .&zip or .rar file...", Keys.None, FixPackage);
            Item(hm, "&About", Keys.F1, About);

            ToolStrip bar = new ToolStrip();
            bar.GripStyle = ToolStripGripStyle.Hidden;
            bar.ShowItemToolTips = false;
            Tool(bar, "Open", OpenDialog);
            tbSave = Tool(bar, "Save", delegate { Save(false); });
            bar.Items.Add(new ToolStripSeparator());
            tbUndo = Tool(bar, "Undo", delegate { Step(undo, redo); });
            tbRedo = Tool(bar, "Redo", delegate { Step(redo, undo); });
            bar.Items.Add(new ToolStripSeparator());
            tbAdd = Tool(bar, "Add property", AddProperty);
            tbState = Tool(bar, "Add state", delegate { AddState(null); });
            tbTexture = Tool(bar, "Add texture", AddTexture);
            bar.Items.Add(new ToolStripSeparator());
            tbUp = Tool(bar, "Move up", delegate { MoveSelected(-1); });
            tbDown = Tool(bar, "Move down", delegate { MoveSelected(1); });
            bar.Items.Add(new ToolStripSeparator());
            tbCopy = Tool(bar, "Duplicate", DuplicateSelected);
            tbDelete = Tool(bar, "Delete", DeleteSelected);

            StatusStrip strip = new StatusStrip();
            status.Spring = true;
            status.TextAlign = ContentAlignment.MiddleLeft;
            strip.Items.Add(status);
            strip.Items.Add(check);

            Controls.Add(split);
            Controls.Add(bar);
            Controls.Add(menu);
            Controls.Add(strip);
            MainMenuStrip = menu;
        }

        static ToolStripMenuItem TopMenu(MenuStrip m, string text)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text);
            m.Items.Add(i);
            return i;
        }

        static ToolStripItem Item(ToolStripMenuItem parent, string text, Keys keys, Action run)
        {
            ToolStripMenuItem i = new ToolStripMenuItem(text);
            if (keys != Keys.None) i.ShortcutKeys = keys;
            i.Click += delegate { run(); };
            parent.DropDownItems.Add(i);
            return i;
        }

        static void ContextItem(ContextMenuStrip menu, string text, Action run)
        {
            menu.Items.Add(text).Click += delegate { run(); };
        }

        static ToolStripItem Tool(ToolStrip bar, string text, Action run)
        {
            ToolStripButton b = new ToolStripButton(text);
            b.DisplayStyle = ToolStripItemDisplayStyle.Text;
            b.Click += delegate { run(); };
            bar.Items.Add(b);
            return b;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            // Inside a text box with unapplied typing, Ctrl+Z belongs to the text box.
            bool typing = false;
            foreach (Row r in rows) if (r.Box.Focused && r.Read() != r.Shown) typing = true;
            if (keys == (Keys.Control | Keys.Z) && !typing && !filter.Focused) { Step(undo, redo); return true; }
            if (keys == (Keys.Control | Keys.Y) && !typing && !filter.Focused) { Step(redo, undo); return true; }
            return base.ProcessCmdKey(ref msg, keys);
        }

        // ---------------------------------------------------------------- files

        bool Dirty { get { return file != null && !PropFile.Same(savedBytes, file.Save()); } }

        bool ConfirmDiscard()
        {
            if (!Commit()) return false;
            if (!Dirty) return true;
            DialogResult r = MessageBox.Show(this, "Save changes to " + Path.GetFileName(path) + "?", "Telltale Prop Editor", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            return r == DialogResult.No || r == DialogResult.Yes && Save(false);
        }

        void OpenDialog()
        {
            if (!ConfirmDiscard()) return;
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Filter = "Telltale property sets (*.prop)|*.prop|All files (*.*)|*.*";
                if (d.ShowDialog(this) == DialogResult.OK) Open(d.FileName);
            }
        }

        void Open(string p)
        {
            try
            {
                byte[] d = File.ReadAllBytes(p);
                PropFile f = PropFile.Load(d);
                Names.GuessFrom(p);
                bool same = PropFile.Same(d, f.Save());
                file = f;
                path = p;
                savedBytes = d;
                undo.Clear();
                redo.Clear();
                filter.Text = "";
                RefreshAll("");
                foreach (TreeNode n in tree.Nodes) { n.Expand(); foreach (TreeNode c in n.Nodes) c.Expand(); }
                if (tree.Nodes.Count > 0) tree.Nodes[0].EnsureVisible();
                string partial = Verifier.Undecoded(f.Root);
                check.Text = !same ? "Round-trip check FAILED" : partial != null ? "Partly decoded, saves safely" : "Round-trip check passed";
                check.ForeColor = same ? Color.DarkGreen : Color.Firebrick;
                Say("Opened " + Path.GetFileName(p) + ": " + f.Magic + ", " + d.Length.ToString("N0") + " bytes, " + f.Root.CountText + ".");
                if (!same)
                    MessageBox.Show(this, "Writing this file back without changes does not give identical bytes. Keep a backup before you save over it.",
                        "Telltale Prop Editor", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            catch (Exception e)
            {
                if (!(e is FormatException || e is IOException || e is UnauthorizedAccessException)) throw;
                MessageBox.Show(this, Path.GetFileName(p) + " could not be opened.\n\n" + e.Message, "Telltale Prop Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        bool Save(bool ask)
        {
            if (file == null || !Commit()) return false;
            string target = path;
            if (ask)
                using (SaveFileDialog d = new SaveFileDialog())
                {
                    d.Filter = "Telltale property sets (*.prop)|*.prop|All files (*.*)|*.*";
                    d.FileName = Path.GetFileName(path);
                    d.InitialDirectory = Path.GetDirectoryName(Path.GetFullPath(path));
                    if (d.ShowDialog(this) != DialogResult.OK) return false;
                    target = d.FileName;
                }
            try
            {
                byte[] d = file.Save();
                PropFile.Load(d); // never write something this program cannot read back
                string backup = target + ".bak";
                if (File.Exists(target) && !File.Exists(backup)) File.Copy(target, backup);
                string temp = target + ".tmp";
                File.WriteAllBytes(temp, d);
                if (File.Exists(target)) File.Delete(target);
                File.Move(temp, target);
                path = target;
                savedBytes = d;
                Names.SaveLearned();
                UpdateTitle();
                Say("Saved " + Path.GetFileName(target) + " (" + d.Length.ToString("N0") + " bytes)." + (File.Exists(backup) ? " The original is kept as " + Path.GetFileName(backup) + "." : ""));
                return true;
            }
            catch (Exception e)
            {
                if (!(e is FormatException || e is IOException || e is UnauthorizedAccessException)) throw;
                MessageBox.Show(this, "The file could not be saved.\n\n" + e.Message, "Telltale Prop Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        void ExportText()
        {
            if (file == null || !Commit()) return;
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "Text files (*.txt)|*.txt";
                d.FileName = Path.GetFileNameWithoutExtension(path) + ".txt";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Try(delegate { File.WriteAllText(d.FileName, file.Dump()); Say("Exported " + Path.GetFileName(d.FileName) + "."); });
            }
        }

        void Try(Action a)
        {
            try { a(); }
            catch (Exception e)
            {
                if (!(e is FormatException || e is IOException || e is UnauthorizedAccessException)) throw;
                MessageBox.Show(this, e.Message, "Telltale Prop Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ---------------------------------------------------------------- tools

        void LearnFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Choose a folder with extracted game files. Only the file names are used, to turn hashes into readable names.";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Try(delegate
                {
                    int n = 0;
                    foreach (string f in Directory.GetFiles(d.SelectedPath, "*", SearchOption.AllDirectories)) if (Names.Learn(Path.GetFileName(f))) n++;
                    Learned(n);
                });
            }
        }

        void LoadNames()
        {
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose a text file with one name per line";
                d.Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                Try(delegate
                {
                    int n = 0;
                    foreach (string line in File.ReadAllLines(d.FileName)) if (Names.Learn(line.Trim())) n++;
                    Learned(n);
                });
            }
        }

        void Learned(int n)
        {
            Names.SaveLearned();
            if (Commit()) RefreshAll(PathOf(tree.SelectedNode));
            Say(n.ToString("N0") + " new names learned, " + Names.Count.ToString("N0") + " known in total.");
        }

        void VerifyFolder()
        {
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Every .prop file in this folder is opened and re-written in memory to check that no byte changes. Nothing is modified on disk.";
                if (d.ShowDialog(this) == DialogResult.OK) Try(delegate { Ask.Report(this, "Verify results", Verifier.Folder(d.SelectedPath)); });
            }
        }

        const string FixTitle = "Telltale Prop Editor";

        void FixFolder()
        {
            string folder;
            using (FolderBrowserDialog d = new FolderBrowserDialog())
            {
                d.Description = "Choose the folder with the mod's .ttarch2 files, for example the game's Archives folder. Only mod archives are checked, never the game's own.";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                folder = d.SelectedPath;
            }
            Try(delegate
            {
                bool keep;
                string changed = FixClashes("folder", delegate(List<string> done, List<string> problems) { return ModCheck.Find(folder, done, problems); }, out keep);
                if (changed == null) return;
                MessageBox.Show(this, "Changed:\n" + changed + "\nThe originals are next to them, ending in .bak. Restart the game and replay from the start of the episode.\n\n" +
                    Again(keep), FixTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Say("Mod fixed.");
            });
        }

        void FixPackage()
        {
            string path;
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Choose the mod's .zip or .rar file";
                d.Filter = "Mod archives (*.zip;*.rar)|*.zip;*.rar|All files|*.*";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                path = d.FileName;
            }
            Try(delegate
            {
                ModPackage package;
                Cursor = Cursors.WaitCursor;
                try { package = new ModPackage(path); }
                finally { Cursor = Cursors.Default; }
                using (package)
                {
                    bool keep;
                    if (FixClashes("file", package.Find, out keep) == null) return;
                    bool rar = package.CanSaveRar, wasRar = path.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);
                    string target, changed;
                    using (SaveFileDialog d = new SaveFileDialog())
                    {
                        d.Title = wasRar && !rar ? "Save the fixed mod as .zip (saving a .rar needs WinRAR)" : "Save the fixed mod";
                        d.Filter = rar ? "RAR archive (*.rar)|*.rar|ZIP archive (*.zip)|*.zip" : "ZIP archive (*.zip)|*.zip";
                        d.DefaultExt = rar ? "rar" : "zip";
                        d.AddExtension = true;
                        d.InitialDirectory = Path.GetDirectoryName(package.Source);
                        d.FileName = Path.GetFileNameWithoutExtension(path) + "_fixed" + (rar ? ".rar" : ".zip");
                        if (d.ShowDialog(this) != DialogResult.OK) { Say("Nothing was saved."); return; }
                        target = d.FileName;
                    }
                    Cursor = Cursors.WaitCursor;
                    try { changed = package.Save(target); }
                    finally { Cursor = Cursors.Default; }
                    MessageBox.Show(this, "Saved " + Path.GetFileName(target) + ".\n\nChanged in it:\n" + changed + "\nThe original file was not changed. Uninstall the old version of the mod, " +
                        "install this one, then restart the game and replay from the start of the episode.\n\n" + Again(keep), FixTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    Say("Fixed mod saved as " + Path.GetFileName(target) + ".");
                }
            });
        }

        static string Again(bool keep)
        {
            return keep ? "If you rebuild the mod, run this tool again." : "If you rebuild the mod, remove these files from the mod project first.";
        }

        delegate List<Clash> Finder(List<string> done, List<string> problems);

        /// <summary>Shows the clashes and applies the chosen fix. Returns the changed files, or null if there was nothing to do.</summary>
        string FixClashes(string place, Finder find, out bool keep)
        {
            keep = false;
            List<string> done = new List<string>(), problems = new List<string>();
            List<Clash> clashes;
            Cursor = Cursors.WaitCursor;
            try { clashes = find(done, problems); }
            finally { Cursor = Cursors.Default; }
            if (clashes.Count == 0)
            {
                string text = done.Count == 0 ? "No mod archives were found in this " + place + ". Their names look like WDC_pc_WalkingDead203_data_MyMod.ttarch2."
                    : done.Count + " mod archives checked. No file clashes between episodes.";
                if (problems.Count > 0) text += "\n\nNot checked:\n" + string.Join("\n", problems.ToArray());
                MessageBox.Show(this, text, FixTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            using (ModCheckDialog d = new ModCheckDialog(clashes, problems))
            {
                if (d.ShowDialog(this) != DialogResult.OK) return null;
                keep = d.KeepSeparate;
                return keep ? ModCheck.Separate(d.Ticked) : ModCheck.Remove(d.Ticked);
            }
        }

        void About()
        {
            MessageBox.Show(this, "Telltale Prop Editor 2.0\n\nEdits PropertySet (.prop) files of Telltale Tool games in MSV5 and MSV6 format.\n" +
                Names.Count.ToString("N0") + " names known.\n\nType layouts and property names come from TelltaleToolKit by Ivan Panayotov (MIT licence), " +
                "with thanks to Lucas Saragosa's TelltaleToolLib. Reads .rar files with SharpCompress by Adam Hathcock (MIT licence). Not affiliated with Telltale Games.", "About", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---------------------------------------------------------------- changing the file

        /// <summary>Runs a change with undo support. Returns false and leaves the file untouched if it is not valid.</summary>
        void Change(Action change)
        {
            byte[] before = file.Save();
            try { change(); file.Save(); }
            catch (FormatException)
            {
                file = PropFile.Load(before);
                throw;
            }
            if (PropFile.Same(before, file.Save())) return;
            undo.Add(before);
            if (undo.Count > 200) undo.RemoveAt(0);
            redo.Clear();
        }

        void Structural(string select, Action change)
        {
            if (!Commit()) return;
            string at = select ?? PathOf(tree.SelectedNode);
            Try(delegate { try { Change(change); Say("Changed."); } finally { RefreshAll(at); } });
        }

        void Step(List<byte[]> from, List<byte[]> to)
        {
            if (file == null || !Commit() || from.Count == 0) return;
            to.Add(file.Save());
            file = PropFile.Load(from[from.Count - 1]);
            from.RemoveAt(from.Count - 1);
            RefreshAll(PathOf(tree.SelectedNode));
            Say(from == undo ? "Undone." : "Redone.");
        }

        /// <summary>Applies text the user typed but has not confirmed yet. False if some of it is invalid.</summary>
        bool Commit()
        {
            foreach (Row r in new List<Row>(rows)) if (!CommitRow(r)) return false;
            return true;
        }

        bool CommitRow(Row r)
        {
            string text = r.Read();
            if (text == r.Shown || file == null) return true;
            try
            {
                string typed = text;
                Change(delegate { r.Apply(typed); });
                r.Shown = typed;
                if (!r.Box.IsDisposed && r.Box is TextBox) r.Box.BackColor = SystemColors.Window;
                RefreshLabels();
                Say("Changed.");
                return true;
            }
            catch (FormatException e)
            {
                string at = PathOf(tree.SelectedNode);
                string bad = text;
                int index = rows.IndexOf(r);
                RefreshAll(at); // Change() reloaded the file, so rebind everything, then put the invalid text back
                if (index >= 0 && index < rows.Count && rows[index].Box is TextBox)
                {
                    rows[index].Box.Text = bad;
                    rows[index].Box.BackColor = Color.MistyRose;
                    rows[index].Box.Focus();
                }
                Say(e.Message + " Correct it, or press Esc to restore the old value.");
                return false;
            }
        }

        void AddProperty()
        {
            if (file == null || !Commit()) return;
            NodeInfo n = Selected;
            PropSet set = n == null ? file.Root : n.Value != null && n.Value.Set != null ? n.Value.Set : n.Set;
            ulong added = 0;
            TypeDef type = null;
            if (!Ask.Property(this, delegate(string name, TypeDef t)
            {
                added = Names.Parse(name);
                type = t;
                if (added == 0) throw new FormatException("Enter a property name.");
                if (set.Find(added) != null) throw new FormatException("This property set already contains \"" + Names.Show(added) + "\".");
            })) return;
            try { Change(delegate { set.Add(added, type, file); }); }
            catch (FormatException e)
            {
                RefreshAll(PathOf(tree.SelectedNode));
                MessageBox.Show(this, e.Message, "Telltale Prop Editor", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            filter.Text = "";
            RefreshAll(null);
            SelectWhere(delegate(NodeInfo x) { return x.Kind == NodeKind.Property && x.Set == set && x.Prop.Key == added; });
            Say("Added " + Names.Show(added) + ".");
        }

        void DeleteSelected()
        {
            NodeInfo n = Selected;
            if (n == null || !n.Removable) return;
            string name = tree.SelectedNode.Text;
            Structural(ParentPath(PathOf(tree.SelectedNode)), delegate
            {
                if (n.Kind == NodeKind.Property) n.Set.Remove(n.Prop);
                else if (n.Kind == NodeKind.Parent) n.Set.Parents.RemoveAt(n.Index);
                else if (n.Kind == NodeKind.Entry) n.Owner.Entries.RemoveAll(delegate(Val[] e) { return e[1] == n.Value; });
                else n.Owner.Items.RemoveAt(n.Index);
            });
            Say("Deleted " + name + ". Ctrl+Z brings it back.");
        }

        bool CanDuplicate
        {
            get
            {
                NodeInfo n = Selected;
                return n != null && (n.Kind == NodeKind.Property || n.Kind == NodeKind.Entry || n.Kind == NodeKind.Value && n.Removable);
            }
        }

        void DuplicateSelected()
        {
            if (file == null || !Commit() || !CanDuplicate) return;
            NodeInfo n = Selected;
            if (IsState(n)) { AddState(StateName(n.Value)); return; }
            Val copy = null;
            if (n.Kind == NodeKind.Value)
            {
                Structural(null, delegate { copy = file.Clone(n.Value); n.Owner.Items.Insert(n.Owner.Items.IndexOf(n.Value) + 1, copy); });
            }
            else if (n.Kind == NodeKind.Entry)
            {
                Val key = null;
                Val from = n.Owner.Entries.Find(delegate(Val[] e) { return e[1] == n.Value; })[0];
                if (!from.IsLeaf) { Say("Entries with this kind of key cannot be duplicated."); return; }
                if (!Ask.Duplicate(this, "New key", from.Text, "", null, null, delegate(string name, string text)
                {
                    key = Val.Default(from.Type, file);
                    key.SetText(name);
                    CheckFree(n.Owner, key, null);
                })) return;
                Structural(null, delegate { copy = file.Clone(n.Value); InsertEntry(n.Owner, key, copy); });
            }
            else
            {
                Prop p = new Prop();
                if (!Ask.Duplicate(this, "New property name (it must be different)", Names.Show(n.Prop.Key), null,
                    n.Value.IsLeaf ? n.Value.Text : null, ExtensionFor(n.Value.Type), delegate(string name, string text)
                {
                    Val v = file.Clone(n.Value);
                    if (text != null) v.SetText(text);
                    ulong key = Names.Parse(name);
                    if (key == 0) throw new FormatException("Enter a property name.");
                    if (n.Set.Find(key) != null) throw new FormatException("\"" + Names.Show(key) + "\" already exists here. Give the copy a different name.");
                    p.Key = key;
                    p.Value = v;
                })) return;
                copy = p.Value;
                Structural(null, delegate { n.Set.Insert(p); });
            }
            if (filter.Text.Length > 0) filter.Text = "";
            SelectWhere(delegate(NodeInfo x) { return copy != null && x.Value == copy; });
            Say("Duplicated.");
        }

        /// <summary>Position of the selected item among its siblings, and how many there are. -1 when it cannot be moved.</summary>
        int Position(out int count)
        {
            NodeInfo n = Selected;
            count = 0;
            if (n == null) return -1;
            if (n.Kind == NodeKind.Parent) { count = n.Set.Parents.Count; return n.Index; }
            if (n.Kind == NodeKind.Property)
                foreach (Group g in n.Set.Groups)
                    if (g.Props.Contains(n.Prop)) { count = g.Props.Count; return g.Props.IndexOf(n.Prop); }
            if (n.Owner == null) return -1;
            // Looked up by identity, because a rename that was just applied may have changed the order.
            if (n.Kind == NodeKind.Entry) { count = n.Owner.Entries.Count; return n.Owner.Entries.FindIndex(delegate(Val[] e) { return e[1] == n.Value; }); }
            if (n.Owner.Type.Kind == Kind.List) { count = n.Owner.Items.Count; return n.Owner.Items.IndexOf(n.Value); }
            return -1;
        }

        bool CanMove(int step)
        {
            int count, at = Position(out count);
            return at >= 0 && at + step >= 0 && at + step < count;
        }

        void MoveSelected(int step)
        {
            if (file == null || !Commit() || !CanMove(step)) return;
            NodeInfo n = Selected;
            int count, at = Position(out count);
            string target = PathOf(tree.SelectedNode);
            if (n.Kind == NodeKind.Parent) target = ParentPath(target) + "/p" + (at + step);
            else if (n.Kind == NodeKind.Value) target = ParentPath(target) + "/i" + (at + step);
            Structural(target, delegate
            {
                if (n.Kind == NodeKind.Parent) Swap(n.Set.Parents, at, at + step);
                else if (n.Kind == NodeKind.Entry) Swap(n.Owner.Entries, at, at + step);
                else if (n.Kind == NodeKind.Value) Swap(n.Owner.Items, at, at + step);
                else foreach (Group g in n.Set.Groups) if (g.Props.Contains(n.Prop)) Swap(g.Props, at, at + step);
            });
            Say(step < 0 ? "Moved up." : "Moved down.");
        }

        static void Swap<T>(List<T> l, int a, int b) { T x = l[a]; l[a] = l[b]; l[b] = x; }

        // ---------------------------------------------------------------- tree

        NodeInfo Selected { get { return tree.SelectedNode == null ? null : tree.SelectedNode.Tag as NodeInfo; } }

        static string PathOf(TreeNode n)
        {
            if (n == null) return "";
            string s = n.Name;
            while ((n = n.Parent) != null) s = n.Name + "/" + s;
            return s;
        }

        static string ParentPath(string p) { int i = p.LastIndexOf('/'); return i < 0 ? "" : p.Substring(0, i); }

        TreeNode Find(string p)
        {
            TreeNode found = null;
            TreeNodeCollection level = tree.Nodes;
            foreach (string part in p.Split('/'))
            {
                TreeNode[] m = level.Find(part, false);
                if (m.Length == 0) break;
                found = m[0];
                level = found.Nodes;
            }
            return found;
        }

        delegate bool NodeTest(NodeInfo n);

        void SelectWhere(NodeTest test)
        {
            foreach (TreeNode n in Walk(tree.Nodes))
                if (test((NodeInfo)n.Tag)) { tree.SelectedNode = n; n.EnsureVisible(); return; }
        }

        static IEnumerable<TreeNode> Walk(TreeNodeCollection c)
        {
            foreach (TreeNode n in c)
            {
                yield return n;
                foreach (TreeNode x in Walk(n.Nodes)) yield return x;
            }
        }

        void RefreshAll(string select)
        {
            loading = true;
            rows.Clear();
            Dictionary<string, bool> open = new Dictionary<string, bool>();
            foreach (TreeNode n in Walk(tree.Nodes)) if (n.Nodes.Count > 0) open[PathOf(n)] = n.IsExpanded;
            tree.BeginUpdate();
            tree.Nodes.Clear();
            if (file != null)
            {
                NodeInfo i = new NodeInfo();
                i.Kind = NodeKind.Set;
                i.Set = file.Root;
                i.Title = Path.GetFileName(path);
                TreeNode root = Node(tree.Nodes, "root", i);
                Fill(root, file.Root);
                string f = filter.Text.Trim();
                if (f.Length > 0) { Prune(root, f); root.ExpandAll(); }
                else
                    foreach (TreeNode n in Walk(tree.Nodes))
                    {
                        bool was;
                        if (open.TryGetValue(PathOf(n), out was) ? was : n.Level == 0 || ((NodeInfo)n.Tag).Kind == NodeKind.Group && n.Level == 1) n.Expand();
                    }
            }
            tree.EndUpdate();
            TreeNode sel = select == null || file == null ? null : Find(select);
            if (sel == null && tree.Nodes.Count > 0) sel = tree.Nodes[0];
            tree.SelectedNode = sel;
            if (sel != null) sel.EnsureVisible();
            loading = false;
            ShowEditor();
            UpdateTitle();
        }

        /// <summary>Removes every branch that neither matches the filter nor contains a match.</summary>
        static bool Prune(TreeNode n, string f)
        {
            if (n.Level > 0 && n.Text.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            for (int i = n.Nodes.Count - 1; i >= 0; i--) if (!Prune(n.Nodes[i], f)) n.Nodes.RemoveAt(i);
            return n.Nodes.Count > 0;
        }

        static TreeNode Node(TreeNodeCollection c, string key, NodeInfo i)
        {
            TreeNode n = new TreeNode(LabelOf(i));
            n.Name = key;
            n.Tag = i;
            if (i.Kind == NodeKind.Undecoded) n.ForeColor = Color.Firebrick;
            if (i.Kind == NodeKind.Group || i.Kind == NodeKind.Parents) n.ForeColor = Color.RoyalBlue;
            c.Add(n);
            return n;
        }

        static string LabelOf(NodeInfo i)
        {
            string s;
            switch (i.Kind)
            {
                case NodeKind.Set: return i.Title;
                case NodeKind.Parents: return "Parents (" + i.Set.Parents.Count + ")";
                case NodeKind.Parent: return Names.Show(i.Set.Parents[i.Index]);
                case NodeKind.Group: return i.Group.Type.Name + " (" + i.Group.Props.Count + ")";
                case NodeKind.Property: s = Names.Show(i.Prop.Key) + " = " + i.Value.Summary; break;
                case NodeKind.Entry: s = i.Owner.Entries[i.Index][0].Summary + " = " + i.Value.Summary; break;
                case NodeKind.Undecoded: return "Undecoded data (" + i.Set.Opaque.Length + " bytes)";
                default: s = i.Title + " = " + i.Value.Summary; break;
            }
            return s.Length > 250 ? s.Substring(0, 250) + "..." : s;
        }

        void RefreshLabels()
        {
            tree.BeginUpdate();
            foreach (TreeNode n in Walk(tree.Nodes))
            {
                string s = LabelOf((NodeInfo)n.Tag);
                if (n.Text != s) n.Text = s;
            }
            tree.EndUpdate();
            ShowHex();
            UpdateTitle();
        }

        static void Fill(TreeNode at, PropSet s)
        {
            NodeInfo ps = new NodeInfo();
            ps.Kind = NodeKind.Parents;
            ps.Set = s;
            if (s.Parents.Count > 0 || at.Level == 0)
            {
                TreeNode pn = Node(at.Nodes, "parents", ps);
                for (int k = 0; k < s.Parents.Count; k++)
                {
                    NodeInfo p = new NodeInfo();
                    p.Kind = NodeKind.Parent;
                    p.Set = s;
                    p.Index = k;
                    p.Removable = true;
                    Node(pn.Nodes, "p" + k, p);
                }
            }
            foreach (Group g in s.Groups)
            {
                NodeInfo gi = new NodeInfo();
                gi.Kind = NodeKind.Group;
                gi.Set = s;
                gi.Group = g;
                TreeNode gn = Node(at.Nodes, g.Type.Hash.ToString("X16"), gi);
                foreach (Prop p in g.Props)
                {
                    NodeInfo i = new NodeInfo();
                    i.Kind = NodeKind.Property;
                    i.Set = s;
                    i.Prop = p;
                    i.Value = p.Value;
                    i.Removable = true;
                    Fill(Node(gn.Nodes, p.Key.ToString("X16"), i), p.Value, s);
                }
            }
            if (s.EmbeddedParent != null)
            {
                NodeInfo e = new NodeInfo();
                e.Kind = NodeKind.Set;
                e.Set = s.EmbeddedParent;
                e.Title = "Embedded parent";
                Fill(Node(at.Nodes, "embedded", e), s.EmbeddedParent);
            }
            if (s.Opaque.Length > 0)
            {
                NodeInfo o = new NodeInfo();
                o.Kind = NodeKind.Undecoded;
                o.Set = s;
                Node(at.Nodes, "opaque", o);
            }
        }

        static void Fill(TreeNode at, Val v, PropSet s)
        {
            if (v.Set != null) { Fill(at, v.Set); return; }
            if (v.Entries != null)
                for (int k = 0; k < v.Entries.Count; k++) Child(at, v, k, v.Entries[k][1], s, NodeKind.Entry, null);
            // Simple classes such as Color or Vector3 are edited on their own node; no need for a branch per number.
            if (v.Items == null || v.Type.Kind == Kind.Class && v.Items.TrueForAll(delegate(Val x) { return x.IsLeaf; })) return;
            for (int k = 0; k < v.Items.Count; k++)
                Child(at, v, k, v.Items[k], s, NodeKind.Value, v.Type.Kind == Kind.Class ? v.Type.Members[k].Name : "[" + k + "]");
        }

        static void Child(TreeNode at, Val owner, int index, Val v, PropSet s, NodeKind kind, string name)
        {
            NodeInfo i = new NodeInfo();
            i.Kind = kind;
            i.Set = s;
            i.Owner = owner;
            i.Index = index;
            i.Value = v;
            i.Title = name;
            i.Removable = owner.Type.Kind == Kind.List || owner.Type.Kind == Kind.Map;
            string id = kind == NodeKind.Entry ? "k" + owner.Entries[index][0].Text.Replace('/', '_') : "i" + index;
            Fill(Node(at.Nodes, id, i), v, s);
        }

        // ---------------------------------------------------------------- right-hand editor

        void UpdateTitle()
        {
            bool dirty = Dirty;
            Text = (path == null ? "" : Path.GetFileName(path) + (dirty ? " *" : "") + " - ") + "Telltale Prop Editor";
            NodeInfo n = Selected;
            miSave.Enabled = tbSave.Enabled = dirty;
            miSaveAs.Enabled = miExport.Enabled = miAdd.Enabled = tbAdd.Enabled = miState.Enabled = tbState.Enabled = miTexture.Enabled = tbTexture.Enabled = file != null;
            miUndo.Enabled = tbUndo.Enabled = undo.Count > 0;
            miRedo.Enabled = tbRedo.Enabled = redo.Count > 0;
            miUp.Enabled = tbUp.Enabled = CanMove(-1);
            miDown.Enabled = tbDown.Enabled = CanMove(1);
            miCopy.Enabled = tbCopy.Enabled = CanDuplicate;
            miDelete.Enabled = tbDelete.Enabled = n != null && n.Removable;
        }

        void Say(string s) { status.Text = s; }

        void ShowEditor()
        {
            // The controls below are about to be destroyed. Without a focused control, keyboard shortcuts stop working.
            bool refocus = editor.ContainsFocus || actions.ContainsFocus;
            rows.Clear();
            if (refocus) tree.Focus();
            editor.SuspendLayout();
            actions.SuspendLayout();
            Clear(editor);
            Clear(actions);
            editor.RowStyles.Clear();
            editor.RowCount = 0;
            NodeInfo n = Selected;
            if (n == null)
            {
                title.Text = "No file open";
                subtitle.Text = "Use File > Open, or drop a .prop file on this window.";
            }
            else Build(n);
            editor.ResumeLayout();
            actions.ResumeLayout();
            ShowHex();
            UpdateTitle();
        }

        static void Clear(Control c)
        {
            while (c.Controls.Count > 0) { Control x = c.Controls[0]; c.Controls.RemoveAt(0); x.Dispose(); }
        }

        void Build(NodeInfo n)
        {
            PropSet s = n.Set;
            switch (n.Kind)
            {
                case NodeKind.Set:
                case NodeKind.Parents:
                    title.Text = n.Kind == NodeKind.Set ? n.Title : "Parents";
                    subtitle.Text = n.Kind == NodeKind.Set ? "PropertySet, " + s.CountText : "Values missing from this file are inherited from these .prop files.";
                    SetActions(s);
                    if (n.Kind == NodeKind.Set) SetRows(s);
                    else for (int k = 0; k < s.Parents.Count; k++) ParentRow(s, k);
                    break;
                case NodeKind.Parent:
                    title.Text = Names.Show(s.Parents[n.Index]);
                    subtitle.Text = "Parent property set";
                    ParentRow(s, n.Index);
                    break;
                case NodeKind.Group:
                    title.Text = n.Group.Type.Name;
                    subtitle.Text = n.Group.Props.Count + (n.Group.Props.Count == 1 ? " property" : " properties") + " of this type";
                    if (StateNode() != null)
                    {
                        Action("Add texture...", AddTexture);
                        Action("Add new property...", AddProperty);
                    }
                    GroupRows(n.Group);
                    break;
                case NodeKind.Undecoded:
                    title.Text = "Undecoded data";
                    subtitle.Text = "Kept exactly as it is when you save.";
                    Note(s.OpaqueReason + "\n\nThe file does not store the size of a property type, so everything after an unknown type stays as raw bytes. " +
                         "The properties listed above it can still be edited.");
                    break;
                default:
                    if (n.Kind == NodeKind.Property)
                    {
                        title.Text = Names.Show(n.Prop.Key);
                        subtitle.Text = n.Value.Type.Name + "    key " + Names.Hex(n.Prop.Key);
                        AddRow("Property name", TextRow(Names.Show(n.Prop.Key), null, delegate(string t)
                        {
                            ulong key = Names.Parse(t);
                            s.Rename(n.Prop, key);
                            title.Text = Names.Show(key);
                            BeginInvoke(new Action(RebuildKeepingSelection));
                        }));
                    }
                    else if (n.Kind == NodeKind.Entry)
                    {
                        Val key = n.Owner.Entries[n.Index][0];
                        title.Text = key.Summary;
                        subtitle.Text = n.Value.Type.Name + ", map entry";
                        if (IsState(n)) subtitle.Text = "State, " + n.Value.Set.CountText;
                        if (key.IsLeaf)
                            AddRow(IsState(n) ? "State name" : "Key", TextRow(key.Text, key.Type, delegate(string t)
                            {
                                Val renamed = Val.Default(key.Type, file);
                                renamed.SetText(t);
                                CheckFree(n.Owner, renamed, n.Value);
                                int was = n.Owner.Entries.FindIndex(delegate(Val[] e) { return e[1] == n.Value; });
                                bool sorted = IsSorted(n.Owner);
                                n.Owner.Entries.RemoveAt(was);
                                if (sorted) InsertEntry(n.Owner, renamed, n.Value);
                                else n.Owner.Entries.Insert(was, new Val[] { renamed, n.Value });
                                BeginInvoke(new Action(RebuildKeepingSelection));
                            }));
                    }
                    else
                    {
                        title.Text = n.Title;
                        subtitle.Text = n.Value.Type.Name;
                    }
                    ValueEditor(n);
                    break;
            }
        }

        void SetActions(PropSet s)
        {
            if (s.OpaqueGroups < 0) return;
            Action("Add property...", AddProperty);
            Action("Add parent...", delegate
            {
                Ask.Line(this, "Add parent", "File name of the parent property set, for example character.prop", "Add", ".prop", delegate(string t)
                {
                    ulong h = Names.Parse(t);
                    if (h == 0) throw new FormatException("Enter a file name.");
                    if (s.Parents.Contains(h)) throw new FormatException("This parent is already in the list.");
                    BeginInvoke(new Action(delegate { Structural(null, delegate { s.Parents.Add(h); }); }));
                });
            });
        }

        void SetRows(PropSet s)
        {
            AddRow("Flags (hex)", TextRow("0x" + s.Flags.ToString("X"), null, delegate(string t)
            {
                t = t.Trim();
                if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t.Substring(2);
                uint f;
                if (!uint.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out f)) throw new FormatException("Flags must be a hexadecimal number.");
                const uint shape = PropSet.FlagEmbeddedParent | PropSet.FlagEmptyBody;
                if ((f & shape) != (s.Flags & shape)) throw new FormatException("Flags 0x400 and 0x4000000 change the file structure and cannot be edited here.");
                s.Flags = f;
            }));
            if (s != file.Root) return;
            StringBuilder b = new StringBuilder("Format: " + file.Magic + "\n\nClasses listed in the file header:\n");
            foreach (KeyValuePair<ulong, uint> v in file.Versions)
            {
                TypeDef t = Types.ByHash(v.Key);
                b.Append("  " + (t != null ? t.Name : Names.Hex(v.Key)) + "  (version " + v.Value.ToString("X8") + ")\n");
            }
            Note(b.ToString());
        }

        void ParentRow(PropSet s, int k)
        {
            AddRow("Parent " + (k + 1), TextRow(Names.Show(s.Parents[k]), Types.ByName("Handle<PropertySet>"), delegate(string t)
            {
                ulong h = Names.Parse(t);
                if (h == 0) throw new FormatException("Enter a file name.");
                s.Parents[k] = h;
            }));
        }

        void ValueEditor(NodeInfo n)
        {
            Val v = n.Value;
            if (n.Kind != NodeKind.Property)
            {
                if (CanMove(-1)) Action("Move up", delegate { MoveSelected(-1); });
                if (CanMove(1)) Action("Move down", delegate { MoveSelected(1); });
            }
            if (IsState(n))
            {
                Action("Override a property...", delegate { OverrideProperty(v.Set); });
                Action("Add texture...", AddTexture);
                Action("Add new property...", AddProperty);
                Action("Duplicate state...", delegate { AddState(StateName(v)); });
                Action("Delete state", DeleteSelected);
                StateRows(v.Set);
                if (v.Set.Count == 0) Note("This state changes nothing yet. Add the properties that should be different while it is active.");
                return;
            }
            if (v.Set != null) { SetActions(v.Set); SetRows(v.Set); return; }
            if (IsStates(v))
            {
                Action("Add state...", delegate { AddState(null); });
                Action("Add texture...", AddTexture);
                foreach (Val[] e in v.Entries)
                {
                    Heading(e[0].Text);
                    if (e[1].Set.Count == 0) Note("Changes nothing yet.");
                    StateRows(e[1].Set);
                }
                Note("Select a state in the tree to rename it or to add and remove what it changes.");
                return;
            }
            if (v.Type.Kind == Kind.List)
                Action("Add item", delegate
                {
                    Structural(PathOf(tree.SelectedNode) + "/i" + v.Items.Count, delegate { v.Items.Add(Val.Default(v.Type.Element, file)); });
                });
            if (v.Type.Kind == Kind.Map)
            {
                Action("Add entry...", delegate { AddEntry(v); });
                for (int k = 0; k < v.Entries.Count && k < MaxRows; k++)
                    if (v.Entries[k][1].IsLeaf) LeafRow(v.Entries[k][0].Summary, v.Entries[k][1]);
                if (rows.Count <= 1) Note("Open this node in the tree to edit its entries.");
                return;
            }
            if (v.Type.Name == "Color") ColorButton(v);
            if (v.IsLeaf) LeafRow("Value", v);
            else Rows(v, "");
        }

        void AddEntry(Val v)
        {
            if (!v.Type.Key.Kind.Equals(Kind.String) && !Val.Default(v.Type.Key, file).IsLeaf) { Say("Maps with this key type cannot be extended."); return; }
            string at = PathOf(tree.SelectedNode);
            Ask.Line(this, "Add entry", "Key (" + v.Type.Key.Name + ")", "Add", v.Type.Key.Kind == Kind.Symbol ? "" : null, delegate(string t)
            {
                Val key = Val.Default(v.Type.Key, file);
                key.SetText(t);
                CheckFree(v, key, null);
                BeginInvoke(new Action(delegate
                {
                    Val value = null;
                    Structural(at, delegate { value = Val.Default(v.Type.Element, file); InsertEntry(v, key, value); });
                    SelectWhere(delegate(NodeInfo x) { return x.Value != null && x.Value == value; });
                }));
            });
        }

        static bool IsSorted(Val map)
        {
            for (int i = 1; i < map.Entries.Count; i++) if (Compare(map.Entries[i - 1][0], map.Entries[i][0]) > 0) return false;
            return true;
        }

        /// <summary>The engine's maps are sorted by key. In a map the user has reordered, new entries go to the end.</summary>
        static void InsertEntry(Val map, Val key, Val value)
        {
            int i = IsSorted(map) ? 0 : map.Entries.Count;
            while (i < map.Entries.Count && Compare(map.Entries[i][0], key) < 0) i++;
            map.Entries.Insert(i, new Val[] { key, value });
        }

        static void CheckFree(Val map, Val key, Val self)
        {
            if (key.Text.Trim().Length == 0) throw new FormatException("Enter a name.");
            foreach (Val[] e in map.Entries)
                if (e[1] != self && string.Equals(e[0].Text, key.Text, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("\"" + e[0].Text + "\" already exists.");
        }

        /// <summary>Rebuilds the tree after a rename changed the order of items. The user may already have moved to another node.</summary>
        void RebuildKeepingSelection()
        {
            NodeInfo n = Selected;
            string at = PathOf(tree.SelectedNode);
            RefreshAll(at);
            if (n != null && n.Value != null) SelectWhere(delegate(NodeInfo x) { return x.Value == n.Value; });
        }

        // ---------------------------------------------------------------- states

        const string StatesType = "Map<String,PropertySet,less<String>>";
        static readonly ulong StatesKey = Crc64.Of("States");

        /// <summary>The "States" property: a map from state name to the properties that differ while the state is active.</summary>
        Val States
        {
            get
            {
                Prop p = file == null ? null : file.Root.Find(StatesKey);
                return p != null && p.Value.Entries != null && p.Value.Type.Name == StatesType ? p.Value : null;
            }
        }

        bool IsStates(Val v) { return v != null && v == States; }
        bool IsState(NodeInfo n) { return n.Kind == NodeKind.Entry && IsStates(n.Owner); }

        string StateName(Val state)
        {
            foreach (Val[] e in States.Entries) if (e[1] == state) return e[0].Text;
            return null;
        }

        void AddState(string copy)
        {
            if (file == null || !Commit()) return;
            // A rename that was still being typed has just been applied, so the name to copy may have changed.
            NodeInfo sel = Selected;
            if (copy != null && sel != null && IsState(sel)) copy = StateName(sel.Value);
            if (States == null && (file.Root.Find(StatesKey) != null || file.Root.Opaque.Length > 0))
            {
                MessageBox.Show(this, "States cannot be added here, because this file has a States property or other data that the editor cannot decode.",
                    "Telltale Prop Editor", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            List<string> names = new List<string>();
            if (States != null) foreach (Val[] e in States.Entries) names.Add(e[0].Text);
            Val key = null;
            string source = null;
            if (!Ask.State(this, names, copy, delegate(string name, string from)
            {
                key = Val.Default(Types.ByName("String"), file);
                key.SetText(name.Trim());
                if (name.Trim().Length == 0) throw new FormatException("Enter a state name.");
                if (States != null) CheckFree(States, key, null);
                source = from;
            })) return;
            filter.Text = "";
            Val value = null;
            Structural(null, delegate
            {
                Val map = States ?? file.Root.Add(StatesKey, Types.ByName(StatesType), file).Value;
                foreach (Val[] e in map.Entries) if (e[0].Text == source) value = file.Clone(e[1]);
                if (value == null) value = Val.Default(Types.ByName("PropertySet"), file);
                InsertEntry(map, key, value);
            });
            SelectWhere(delegate(NodeInfo x) { return value != null && x.Value == value; });
            Say("Added state " + key.Text + ".");
        }

        /// <summary>Copies one of the character's normal properties into a state, where it can be given another value.</summary>
        void OverrideProperty(PropSet state)
        {
            if (!Commit()) return;
            List<Prop> free = new List<Prop>();
            foreach (Group g in file.Root.Groups)
                foreach (Prop p in g.Props) if (p.Key != StatesKey && state.Find(p.Key) == null) free.Add(p);
            free.Sort(delegate(Prop a, Prop b) { return string.Compare(Names.Show(a.Key), Names.Show(b.Key), StringComparison.OrdinalIgnoreCase); });
            if (free.Count == 0) { Say("This state already overrides every property of the file."); return; }
            List<string> labels = new List<string>();
            foreach (Prop p in free) labels.Add(Names.Show(p.Key) + "   (now " + p.Value.Summary + ")");
            int pick = Ask.Choice(this, "Override a property", "Property that changes while this state is active", labels);
            if (pick < 0) return;
            Structural(null, delegate
            {
                Prop p = new Prop();
                p.Key = free[pick].Key;
                p.Value = file.Clone(free[pick].Value);
                if (p.Value.Data is bool) p.Value.Data = !(bool)p.Value.Data; // the only other value it can have
                state.Insert(p);
            });
        }

        /// <summary>The tree node of the state that contains the selected item, or null when the selection is not inside a state.</summary>
        TreeNode StateNode()
        {
            TreeNode t = tree.SelectedNode;
            while (t != null && !IsState((NodeInfo)t.Tag)) t = t.Parent;
            return t;
        }

        void AddTexture()
        {
            if (file == null || !Commit()) return;
            const string type = "Handle<T3Texture>";
            TreeNode at = StateNode();
            List<string> names = new List<string>(), slots = new List<string>();
            List<PropSet> sets = new List<PropSet>();
            int current = 0;
            names.Add("Always (not in a state)");
            sets.Add(file.Root);
            if (States != null)
                foreach (Val[] e in States.Entries)
                {
                    if (at != null && ((NodeInfo)at.Tag).Value == e[1]) current = names.Count;
                    names.Add(e[0].Text);
                    sets.Add(e[1].Set);
                }
            foreach (PropSet x in sets)
                foreach (Group g in x.Groups)
                    if (g.Type.Name == type)
                        foreach (Prop p in g.Props) if (!slots.Contains(Names.Show(p.Key))) slots.Add(Names.Show(p.Key));
            // After the ones in use: guesses, because a material usually has the name of its mesh.
            Prop meshes = file.Root.Find(Crc64.Of("D3D Mesh List"));
            if (meshes != null && meshes.Value.Type.Kind == Kind.List)
                foreach (Val m in meshes.Value.Items)
                {
                    string name = m.IsLeaf ? m.Text : "";
                    if (!name.EndsWith(".d3dmesh", StringComparison.OrdinalIgnoreCase)) continue;
                    name = name.Substring(0, name.Length - 8) + " - Diffuse Texture";
                    if (!slots.Contains(name)) slots.Add(name);
                }
            PropSet state = null;
            ulong slot = 0, texture = 0;
            if (!Ask.Texture(this, names, current, slots, delegate(int index, string a, string b)
            {
                if (a.Trim().Length == 0) throw new FormatException("Enter or choose the texture property to change.");
                if (b.Trim().Length == 0) throw new FormatException("Enter the file name of the texture.");
                b = b.Trim();
                if (b.IndexOf('.') < 0 && !b.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) b += ".d3dtx";
                state = sets[index];
                if (state.Opaque.Length > 0) throw new FormatException("This part of the file has data the editor cannot decode, so nothing can be added to it.");
                slot = Names.Parse(a);
                texture = Names.Parse(b);
                if (state.Find(slot) != null)
                    throw new FormatException((index == 0 ? "The file" : "\"" + names[index] + "\"") + " already sets this property, and it can only have one texture. Edit its value, or choose another property.");
            })) return;
            filter.Text = "";
            Val added = null;
            Structural(null, delegate { added = state.Add(slot, Types.ByName(type), file).Value; added.Data = texture; });
            SelectWhere(delegate(NodeInfo x) { return added != null && x.Value == added; });
            Say("Added " + Names.Show(texture) + ".");
        }

        void StateRows(PropSet s)
        {
            foreach (Group g in s.Groups) GroupRows(g);
            if (s.Opaque.Length > 0) Note("This state also has data the editor cannot decode. It is kept unchanged.");
        }

        void GroupRows(Group g)
        {
            foreach (Prop p in g.Props)
            {
                if (rows.Count >= MaxRows) { Note("Only the first " + MaxRows + " values are shown here. The others are in the tree."); return; }
                string name = Names.Show(p.Key);
                if (p.Value.IsLeaf) LeafRow(name, p.Value);
                else if (p.Value.Type.Kind == Kind.Class) Rows(p.Value, name + ": ");
                else AddRow(name, Plain(p.Value.Summary + "  (edit it in the tree)"));
            }
        }

        void Heading(string text)
        {
            Label l = Plain(text);
            l.ForeColor = Color.RoyalBlue;
            l.Margin = new Padding(3, 12, 3, 3);
            int r = editor.RowCount++;
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.Controls.Add(l, 0, r);
            editor.SetColumnSpan(l, 2);
        }

        static int Compare(Val a, Val b)
        {
            if (a.Data is string) return string.CompareOrdinal((string)a.Data, (string)b.Data);
            return ((IComparable)a.Data).CompareTo(b.Data);
        }

        /// <summary>One row per simple value inside a class or list; bigger parts are edited on their own tree node.</summary>
        void Rows(Val v, string prefix)
        {
            for (int k = 0; k < v.Items.Count && rows.Count < MaxRows; k++)
            {
                Val x = v.Items[k];
                string name = prefix + (v.Type.Kind == Kind.Class ? v.Type.Members[k].Name : "[" + k + "]");
                if (x.IsLeaf) LeafRow(name, x);
                else if (x.Type.Kind == Kind.Class && prefix.Length < 160) Rows(x, name + ".");
                else AddRow(name, Plain(x.Summary + "  (edit it in the tree)"));
            }
            if (v.Items.Count == 0) Note("This list is empty.");
            if (rows.Count >= MaxRows) Note("Only the first " + MaxRows + " values are shown here. The others are in the tree.");
        }

        void ColorButton(Val v)
        {
            Button b = Action("Pick color...", null);
            Panel sw = new Panel();
            sw.Size = new Size(48, b.Height > 0 ? b.Height : 25);
            sw.BorderStyle = BorderStyle.FixedSingle;
            sw.Margin = new Padding(6, 3, 3, 3);
            sw.BackColor = ToColor(v);
            actions.Controls.Add(sw);
            b.Click += delegate
            {
                if (!Commit()) return;
                using (ColorDialog d = new ColorDialog())
                {
                    d.FullOpen = true;
                    d.Color = ToColor(v);
                    if (d.ShowDialog(this) != DialogResult.OK) return;
                    Structural(null, delegate
                    {
                        v.Items[0].Data = d.Color.R / 255f;
                        v.Items[1].Data = d.Color.G / 255f;
                        v.Items[2].Data = d.Color.B / 255f;
                    });
                }
            };
        }

        static Color ToColor(Val v)
        {
            int[] c = new int[3];
            for (int i = 0; i < 3; i++)
            {
                float f = (float)v.Items[i].Data;
                c[i] = f >= 1 ? 255 : f > 0 ? (int)Math.Round(f * 255) : 0;
            }
            return Color.FromArgb(c[0], c[1], c[2]);
        }

        Button Action(string text, Action run)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = true;
            if (run != null) b.Click += delegate { run(); };
            actions.Controls.Add(b);
            return b;
        }

        void AddRow(string label, Control c)
        {
            Label l = new Label();
            l.Text = label;
            l.AutoSize = true;
            l.UseMnemonic = false;
            l.MaximumSize = new Size(260, 0);
            l.Margin = new Padding(3, 7, 8, 3);
            int r = editor.RowCount++;
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.Controls.Add(l, 0, r);
            editor.Controls.Add(c, 1, r);
        }

        void Note(string text)
        {
            Label l = Plain(text);
            int r = editor.RowCount++;
            editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            editor.Controls.Add(l, 0, r);
            editor.SetColumnSpan(l, 2);
        }

        static Label Plain(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.UseMnemonic = false;
            l.MaximumSize = new Size(480, 0);
            l.Margin = new Padding(3, 7, 3, 3);
            l.ForeColor = SystemColors.GrayText;
            return l;
        }

        void LeafRow(string label, Val v)
        {
            if (v.Data is bool)
            {
                CheckBox c = new CheckBox();
                c.Checked = (bool)v.Data;
                c.AutoSize = true;
                c.Margin = new Padding(3, 7, 3, 3);
                Row r = new Row();
                r.Box = c;
                r.Shown = v.Text;
                r.Read = delegate { return c.Checked ? "true" : "false"; };
                r.Apply = v.SetText;
                c.CheckedChanged += delegate { if (rows.Contains(r)) CommitRow(r); };
                rows.Add(r);
                c.Text = label;
                c.UseMnemonic = false;
                int at = editor.RowCount++;
                editor.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                editor.Controls.Add(c, 0, at);
                editor.SetColumnSpan(c, 2);
                return;
            }
            AddRow(label, TextRow(v.Text, v.Type, v.SetText));
        }

        static string ExtensionFor(TypeDef t)
        {
            switch (t.Name)
            {
                case "Handle<D3DMesh>": return ".d3dmesh";
                case "Handle<T3Texture>": return ".d3dtx";
                case "Handle<Skeleton>": return ".skl";
                case "Handle<PhonemeTable>": return ".ptable";
                case "Handle<PropertySet>": return ".prop";
                case "Handle<Chore>": return ".chore";
                case "Handle<Animation>": return ".anm";
                case "Handle<Scene>": return ".scene";
                default: return "";
            }
        }

        /// <param name="type">Type of the value, or null for a property name.</param>
        TextBox TextRow(string text, TypeDef type, Action<string> apply)
        {
            TextBox b = new TextBox();
            b.Dock = DockStyle.Fill;
            bool isString = type != null && type.Kind == Kind.String;
            if (isString && text.IndexOf('\n') >= 0)
            {
                // The box shows Windows line ends; the file keeps the ones it had.
                bool crlf = text.IndexOf("\r\n", StringComparison.Ordinal) >= 0;
                b.Multiline = true;
                b.AcceptsReturn = true;
                b.Height = 110;
                b.ScrollBars = ScrollBars.Vertical;
                Action<string> inner = apply;
                if (!crlf)
                {
                    text = text.Replace("\n", "\r\n");
                    apply = delegate(string t) { inner(t.Replace("\r\n", "\n")); };
                }
            }
            b.Text = text;
            Row r = new Row();
            r.Box = b;
            r.Shown = b.Text;
            r.Read = delegate { return b.Text; };
            r.Apply = apply;
            rows.Add(r);
            b.Leave += delegate { if (rows.Contains(r)) BeginInvoke(new Action(delegate { if (rows.Contains(r) && !b.Focused) CommitRow(r); })); };
            b.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && !b.Multiline) { CommitRow(r); e.Handled = e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Escape) { b.Text = r.Shown; b.BackColor = SystemColors.Window; Say(""); e.Handled = e.SuppressKeyPress = true; }
            };
            if (type == null || type.Kind == Kind.Handle || type.Kind == Kind.Symbol)
            {
                tips.SetToolTip(b, "Type a name, or a raw hash as 0x followed by 16 hex digits.");
                b.Enter += delegate { if (b.AutoCompleteSource != AutoCompleteSource.CustomSource) Ask.Suggest(b, type == null ? null : ExtensionFor(type)); };
            }
            return b;
        }

        void ShowHex()
        {
            NodeInfo n = Selected;
            byte[] d = null;
            if (n != null)
            {
                if (n.Value != null) d = PropFile.ValueBytes(n.Value);
                else if (n.Kind == NodeKind.Undecoded) d = n.Set.Opaque;
                else if (n.Kind == NodeKind.Parent) d = BitConverter.GetBytes(n.Set.Parents[n.Index]);
                else if (n.Kind == NodeKind.Set) d = n.Set == file.Root ? file.Save() : PropFile.SetBytes(n.Set);
            }
            StringBuilder b = new StringBuilder();
            for (int i = 0; d != null && i < d.Length && i < MaxHex; i += 16)
            {
                b.Append(i.ToString("X4")).Append("  ");
                for (int k = 0; k < 16; k++) b.Append(i + k < d.Length ? d[i + k].ToString("X2") + " " : "   ");
                b.Append(' ');
                for (int k = 0; k < 16 && i + k < d.Length; k++) b.Append(d[i + k] >= 32 && d[i + k] < 127 ? (char)d[i + k] : '.');
                b.AppendLine();
            }
            if (d != null && d.Length > MaxHex) b.AppendLine("... " + (d.Length - MaxHex).ToString("N0") + " more bytes");
            hex.Text = b.ToString();
            hex.Select(0, 0);
        }
    }
}
