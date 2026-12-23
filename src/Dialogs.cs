using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace TelltalePropEditor
{
    /// <summary>Small fixed-size dialog with labelled rows and OK/Cancel. OK stays open when the check reports a problem.</summary>
    class RowDialog : Form
    {
        readonly TableLayoutPanel table = new TableLayoutPanel();
        readonly Label error = new Label();
        public Action OnAccept;

        public RowDialog(string title)
        {
            Text = title;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnCount = 1;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.Padding = new Padding(12);
            Controls.Add(table);
        }

        public T Row<T>(string label, T control) where T : Control
        {
            if (label != null)
            {
                Label l = new Label();
                l.Text = label;
                l.AutoSize = true;
                l.Margin = new Padding(3, 6, 3, 3);
                table.Controls.Add(l);
            }
            control.Width = 460;
            table.Controls.Add(control);
            return control;
        }

        public void Finish(string okText)
        {
            error.AutoSize = true;
            error.MaximumSize = new Size(460, 0);
            error.ForeColor = Color.Firebrick;
            table.Controls.Add(error);
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.AutoSize = true;
            buttons.Anchor = AnchorStyles.Right;
            Button cancel = new Button(), ok = new Button();
            cancel.Text = "Cancel";
            cancel.AutoSize = ok.AutoSize = true;
            cancel.DialogResult = DialogResult.Cancel;
            ok.Text = okText;
            ok.Click += delegate
            {
                try { if (OnAccept != null) OnAccept(); DialogResult = DialogResult.OK; }
                catch (FormatException e)
                {
                    error.Text = e.Message;
                    foreach (Control c in table.Controls)
                    {
                        TextBox box = c as TextBox;
                        if (box == null) continue;
                        box.Focus();
                        box.SelectAll();
                        break;
                    }
                }
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            table.Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
        }
    }

    static class Ask
    {
        public static AutoCompleteStringCollection Suggestions(string ext)
        {
            AutoCompleteStringCollection c = new AutoCompleteStringCollection();
            List<string> l = new List<string>();
            foreach (string n in Names.All)
                if (ext == null ? n.IndexOf('.') < 0 : ext.Length == 0 || n.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) l.Add(n);
            c.AddRange(l.ToArray());
            return c;
        }

        public static void Suggest(TextBox box, string ext)
        {
            // Auto-complete needs the Windows shell.
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;
            box.AutoCompleteCustomSource = Suggestions(ext);
            box.AutoCompleteSource = AutoCompleteSource.CustomSource;
            box.AutoCompleteMode = AutoCompleteMode.SuggestAppend;
        }

        /// <summary>Asks for one line of text. The check may throw FormatException to keep the dialog open.</summary>
        public static bool Line(IWin32Window owner, string title, string label, string ok, string ext, Action<string> accept)
        {
            using (RowDialog d = new RowDialog(title))
            {
                TextBox box = d.Row(label, new TextBox());
                Suggest(box, ext);
                d.OnAccept = delegate { accept(box.Text); };
                d.Finish(ok);
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        public static bool Property(IWin32Window owner, Action<string, TypeDef> accept)
        {
            using (RowDialog d = new RowDialog("Add property"))
            {
                TextBox name = d.Row("Property name (or a raw hash as 0x + 16 hex digits)", new TextBox());
                Suggest(name, null);
                ComboBox type = d.Row("Type", new ComboBox());
                type.DropDownStyle = ComboBoxStyle.DropDownList;
                type.MaxDropDownItems = 20;
                foreach (string t in Types.Common) type.Items.Add(Types.ByName(t));
                List<string> rest = new List<string>();
                foreach (TypeDef t in Types.All) if (Array.IndexOf(Types.Common, t.Name) < 0) rest.Add(t.Name);
                rest.Sort(StringComparer.OrdinalIgnoreCase);
                foreach (string t in rest) type.Items.Add(Types.ByName(t));
                type.SelectedIndex = 0;
                d.OnAccept = delegate { accept(name.Text, (TypeDef)type.SelectedItem); };
                d.Finish("Add");
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        /// <summary>Asks for a new state's name and, optionally, an existing state to copy.</summary>
        public static bool State(IWin32Window owner, List<string> states, string copy, Action<string, string> accept)
        {
            using (RowDialog d = new RowDialog(copy == null ? "Add state" : "Duplicate state"))
            {
                TextBox name = d.Row("State name", new TextBox());
                ComboBox from = d.Row("Start with", new ComboBox());
                from.DropDownStyle = ComboBoxStyle.DropDownList;
                from.Items.Add("An empty state");
                foreach (string s in states) from.Items.Add("A copy of " + s);
                from.SelectedIndex = copy == null ? 0 : states.IndexOf(copy) + 1;
                d.OnAccept = delegate { accept(name.Text, from.SelectedIndex < 1 ? null : states[from.SelectedIndex - 1]); };
                d.Finish("Add");
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        /// <summary>Returns the index of the chosen item, or -1 when cancelled.</summary>
        public static int Choice(IWin32Window owner, string title, string label, List<string> items)
        {
            using (RowDialog d = new RowDialog(title))
            {
                ComboBox box = d.Row(label, new ComboBox());
                box.DropDownStyle = ComboBoxStyle.DropDownList;
                box.MaxDropDownItems = 20;
                box.DropDownWidth = 640;
                box.Items.AddRange(items.ToArray());
                box.SelectedIndex = 0;
                d.Finish("Add");
                return d.ShowDialog(owner) == DialogResult.OK ? box.SelectedIndex : -1;
            }
        }

        public static bool Texture(IWin32Window owner, List<string> states, int current, List<string> slots, Action<int, string, string> accept)
        {
            using (RowDialog d = new RowDialog("Add texture"))
            {
                ComboBox state = d.Row("When it applies: always, or only in a state", new ComboBox());
                state.DropDownStyle = ComboBoxStyle.DropDownList;
                state.Items.AddRange(states.ToArray());
                state.SelectedIndex = current;
                ComboBox slot = d.Row("Texture to replace (first those used by this file's states, then guesses from its meshes)", new ComboBox());
                slot.DropDownWidth = 640;
                slot.Items.AddRange(slots.ToArray());
                if (slots.Count > 0) slot.SelectedIndex = 0;
                TextBox file = d.Row("New texture file, for example sk54_kenny203_bodyGuts.d3dtx", new TextBox());
                Suggest(file, ".d3dtx");
                d.OnAccept = delegate { accept(state.SelectedIndex, slot.Text, file.Text); };
                d.Finish("Add");
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        /// <summary>Asks for the name of a copy and, when value is not null, for its value.</summary>
        public static bool Duplicate(IWin32Window owner, string label, string name, string nameExt, string value, string valueExt, Action<string, string> accept)
        {
            using (RowDialog d = new RowDialog("Duplicate"))
            {
                TextBox box = d.Row(label, new TextBox());
                box.Text = name;
                Suggest(box, nameExt);
                TextBox val = null;
                if (value != null)
                {
                    val = d.Row("Value", new TextBox());
                    if (value.IndexOf('\n') >= 0) { val.Multiline = val.ReadOnly = true; val.Height = 80; }
                    val.Text = value;
                    if (!string.IsNullOrEmpty(valueExt)) Suggest(val, valueExt);
                }
                d.OnAccept = delegate { accept(box.Text, val == null || val.ReadOnly ? null : val.Text); };
                d.Finish("Duplicate");
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        public static void Hash(IWin32Window owner)
        {
            using (RowDialog d = new RowDialog("Hash calculator"))
            {
                TextBox name = d.Row("Name", new TextBox());
                TextBox hash = d.Row("CRC64 (as used by the editor)", new TextBox());
                TextBox bytes = d.Row("Bytes in the file", new TextBox());
                hash.ReadOnly = bytes.ReadOnly = true;
                name.TextChanged += delegate
                {
                    ulong h = Crc64.Of(name.Text.Trim());
                    hash.Text = Names.Hex(h);
                    bytes.Text = BitConverter.ToString(BitConverter.GetBytes(h)).Replace('-', ' ');
                };
                d.Finish("Close");
                d.ShowDialog(owner);
            }
        }

        public static void Report(IWin32Window owner, string title, string text)
        {
            using (Form f = new Form())
            {
                f.Text = title;
                f.Font = SystemFonts.MessageBoxFont;
                f.Size = new Size(820, 460);
                f.StartPosition = FormStartPosition.CenterParent;
                TextBox t = new TextBox();
                t.Multiline = t.ReadOnly = true;
                t.ScrollBars = ScrollBars.Both;
                t.WordWrap = false;
                t.Dock = DockStyle.Fill;
                t.Text = text;
                t.Select(0, 0);
                f.Controls.Add(t);
                f.ShowDialog(owner);
            }
        }
    }
}
