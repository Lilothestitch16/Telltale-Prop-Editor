using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TelltalePropEditor
{
    /// <summary>One value of any engine type.</summary>
    /// <remarks>
    /// Data holds: a boxed number/bool, a string, a ulong hash (Symbol and Handle), a PropSet,
    /// a List of Val (class members, list and array elements) or a List of Val[2] (map entries).
    /// </remarks>
    public sealed class Val
    {
        public TypeDef Type;
        public object Data;
        /// <summary>Text that is not valid UTF-8 is kept as Latin-1 so it is written back unchanged.</summary>
        public bool Latin1;

        public List<Val> Items { get { return Data as List<Val>; } }
        public List<Val[]> Entries { get { return Data as List<Val[]>; } }
        public PropSet Set { get { return Data as PropSet; } }

        public bool IsLeaf
        {
            get { return Type.Kind == Kind.Primitive || Type.Kind == Kind.String || Type.Kind == Kind.Symbol || Type.Kind == Kind.Handle; }
        }

        /// <summary>A zero/empty value, laid out the way the given file's game expects.</summary>
        public static Val Default(TypeDef t, PropFile file)
        {
            if (t.Kind == Kind.Class) t = file.Layout(t);
            Val v = new Val();
            v.Type = t;
            switch (t.Kind)
            {
                case Kind.Primitive: v.Data = Primitive.Parse(t.Name, "0"); break;
                case Kind.String: v.Data = ""; break;
                case Kind.Symbol:
                case Kind.Handle: v.Data = 0UL; break;
                case Kind.PropertySet: v.Data = new PropSet(); break;
                case Kind.Map: v.Data = new List<Val[]>(); break;
                case Kind.List: v.Data = new List<Val>(); break;
                case Kind.Array:
                    List<Val> a = new List<Val>();
                    for (int i = 0; i < t.Length; i++) a.Add(Default(t.Element, file));
                    v.Data = a;
                    break;
                case Kind.Class:
                    List<Val> c = new List<Val>();
                    foreach (Member m in t.Members) c.Add(Default(m.Type, file));
                    v.Data = c;
                    if (t.Name == "Color" || t.Name == "Quaternion") c[3].Data = 1f;
                    break;
            }
            return v;
        }

        public string Text
        {
            get
            {
                if (Type.Kind == Kind.Primitive) return Primitive.Show(Data);
                if (Type.Kind == Kind.String) return (string)Data;
                return Names.Show((ulong)Data);
            }
        }

        /// <summary>Sets a leaf value from text. Throws FormatException with a readable message if the text does not fit the type.</summary>
        public void SetText(string s)
        {
            if (Type.Kind == Kind.Primitive) Data = Primitive.Parse(Type.Name, s);
            else if (Type.Kind == Kind.String)
            {
                Data = s;
                if (Latin1) foreach (char ch in s) if (ch > 255) { Latin1 = false; break; }
            }
            else Data = Names.Parse(s);
        }

        /// <summary>One-line preview used in the tree and the text export.</summary>
        public string Summary
        {
            get
            {
                switch (Type.Kind)
                {
                    case Kind.String: return "\"" + ((string)Data).Replace("\r", "").Replace("\n", "\\n") + "\"";
                    case Kind.Primitive: return Text;
                    case Kind.Symbol:
                    case Kind.Handle: return Text.Length == 0 ? "(none)" : Text;
                    case Kind.PropertySet: return Set.CountText;
                    case Kind.Map: return Entries.Count + (Entries.Count == 1 ? " entry" : " entries");
                    case Kind.List: return Items.Count + (Items.Count == 1 ? " item" : " items");
                    default:
                        List<string> parts = new List<string>();
                        foreach (Val v in Items)
                        {
                            if ((v.Type.Kind == Kind.Handle || v.Type.Kind == Kind.Symbol) && (ulong)v.Data == 0) continue;
                            parts.Add(v.IsLeaf ? v.Summary : "(" + v.Summary + ")");
                            if (parts.Count == 6) { parts.Add("..."); break; }
                        }
                        return parts.Count == 0 ? "(none)" : string.Join(", ", parts.ToArray());
                }
            }
        }
    }

    public static class Primitive
    {
        public static string Show(object o)
        {
            if (o is bool) return (bool)o ? "true" : "false";
            if (o is float) return ((float)o).ToString("R", CultureInfo.InvariantCulture);
            if (o is double) return ((double)o).ToString("R", CultureInfo.InvariantCulture);
            return Convert.ToString(o, CultureInfo.InvariantCulture);
        }

        public static object Parse(string type, string s)
        {
            s = s.Trim();
            CultureInfo ci = CultureInfo.InvariantCulture;
            try
            {
                switch (type)
                {
                    case "bool":
                        if (s == "1" || s.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
                        if (s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
                        throw new FormatException();
                    case "float":
                    case "double":
                        if (s.IndexOf('.') < 0) s = s.Replace(',', '.');
                        double d = double.Parse(s, NumberStyles.Float, ci);
                        if (type == "double") return d;
                        float f = float.Parse(s, NumberStyles.Float, ci);
                        if (float.IsInfinity(f) && !double.IsInfinity(d)) throw new OverflowException();
                        return f;
                    case "int8": case "char": return sbyte.Parse(s, ci);
                    case "uint8": case "unsignedchar": return byte.Parse(s, ci);
                    case "int16": case "short": return short.Parse(s, ci);
                    case "uint16": case "unsignedshort": return ushort.Parse(s, ci);
                    case "int32": case "int": case "long": return int.Parse(s, ci);
                    case "uint32": case "unsignedint": case "unsignedlong": return uint.Parse(s, ci);
                    case "int64": case "__int64": return long.Parse(s, ci);
                    default: return ulong.Parse(s, ci);
                }
            }
            catch (FormatException) { throw new FormatException("\"" + s + "\" is not a valid " + type + " value."); }
            catch (OverflowException) { throw new FormatException("\"" + s + "\" is out of range for " + type + "."); }
        }

        public static object Read(ByteReader r, string type)
        {
            switch (type)
            {
                case "bool": // stored as the ASCII character '0' or '1'
                    byte b = r.U8();
                    if (b != '0' && b != '1') throw new FormatException("Invalid boolean byte 0x" + b.ToString("X2"));
                    return b == '1';
                case "float": return BitConverter.ToSingle(r.Bytes(4), 0);
                case "double": return BitConverter.ToDouble(r.Bytes(8), 0);
                case "int8": case "char": return (sbyte)r.U8();
                case "uint8": case "unsignedchar": return r.U8();
                case "int16": case "short": return BitConverter.ToInt16(r.Bytes(2), 0);
                case "uint16": case "unsignedshort": return BitConverter.ToUInt16(r.Bytes(2), 0);
                case "int32": case "int": case "long": return (int)r.U32();
                case "uint32": case "unsignedint": case "unsignedlong": return r.U32();
                case "int64": case "__int64": return (long)r.U64();
                default: return r.U64();
            }
        }

        public static void Write(BinaryWriter w, object o)
        {
            if (o is bool) w.Write((byte)((bool)o ? '1' : '0'));
            else if (o is float) w.Write((float)o);
            else if (o is double) w.Write((double)o);
            else if (o is sbyte) w.Write((sbyte)o);
            else if (o is byte) w.Write((byte)o);
            else if (o is short) w.Write((short)o);
            else if (o is ushort) w.Write((ushort)o);
            else if (o is int) w.Write((int)o);
            else if (o is uint) w.Write((uint)o);
            else if (o is long) w.Write((long)o);
            else w.Write((ulong)o);
        }
    }

    public sealed class Prop
    {
        public ulong Key;
        public Val Value;
    }

    /// <summary>All properties of one type. The file stores properties grouped this way.</summary>
    public sealed class Group
    {
        public TypeDef Type;
        public List<Prop> Props = new List<Prop>();
    }

    public sealed class PropSet
    {
        public const uint FlagEmbeddedParent = 0x400, FlagEmptyBody = 0x4000000;

        public int Version = 2;
        public uint Flags;
        public List<ulong> Parents = new List<ulong>();
        public List<Group> Groups = new List<Group>();
        public PropSet EmbeddedParent;

        /// <summary>Everything from the first type group this editor could not decode. Written back untouched.</summary>
        public byte[] Opaque = new byte[0];
        public int OpaqueGroups;
        public string OpaqueReason;

        public int Count { get { int n = 0; foreach (Group g in Groups) n += g.Props.Count; return n; } }
        public string CountText { get { return Count + (Count == 1 ? " property" : " properties"); } }

        public Prop Find(ulong key)
        {
            foreach (Group g in Groups) foreach (Prop p in g.Props) if (p.Key == key) return p;
            return null;
        }

        public Prop Add(ulong key, TypeDef type, PropFile file)
        {
            if (key == 0) throw new FormatException("A property needs a name.");
            if (Find(key) != null) throw new FormatException("This property set already contains \"" + Names.Show(key) + "\".");
            Prop p = new Prop();
            p.Key = key;
            p.Value = Val.Default(type, file);
            Insert(p);
            return p;
        }

        /// <summary>The game keeps keys sorted by hash inside each group, so new keys go to their sorted position.
        /// In a group the user has reordered they go to the end.</summary>
        public void Insert(Prop p)
        {
            Group g = null;
            foreach (Group x in Groups) if (x.Type.Hash == p.Value.Type.Hash) g = x;
            if (g == null)
            {
                g = new Group();
                g.Type = Types.ByHash(p.Value.Type.Hash);
                Groups.Add(g);
            }
            int i = IsSorted(g) ? 0 : g.Props.Count;
            while (i < g.Props.Count && g.Props[i].Key < p.Key) i++;
            g.Props.Insert(i, p);
        }

        static bool IsSorted(Group g)
        {
            for (int i = 1; i < g.Props.Count; i++) if (g.Props[i - 1].Key > g.Props[i].Key) return false;
            return true;
        }

        public void Remove(Prop p)
        {
            for (int i = Groups.Count - 1; i >= 0; i--)
                if (Groups[i].Props.Remove(p) && Groups[i].Props.Count == 0) Groups.RemoveAt(i);
        }

        public void Rename(Prop p, ulong key)
        {
            if (key == p.Key) return;
            if (key == 0) throw new FormatException("A property needs a name.");
            if (Find(key) != null) throw new FormatException("This property set already contains \"" + Names.Show(key) + "\".");
            foreach (Group g in Groups)
                if (g.Props.Contains(p))
                {
                    int i = g.Props.IndexOf(p);
                    bool sorted = IsSorted(g);
                    p.Key = key;
                    if (!sorted) return; // keep the order the user chose
                    g.Props.RemoveAt(i);
                    i = 0;
                    while (i < g.Props.Count && g.Props[i].Key < key) i++;
                    g.Props.Insert(i, p);
                    return;
                }
        }
    }

    public sealed class ByteReader
    {
        readonly byte[] data;
        public int Pos;
        public int End;

        public ByteReader(byte[] d) { data = d; End = d.Length; }

        void Need(int n)
        {
            if (n < 0 || n > End - Pos) throw new FormatException("Data ends too early at offset 0x" + Pos.ToString("X") + ".");
        }

        public byte U8() { Need(1); return data[Pos++]; }
        public uint U32() { Need(4); uint v = BitConverter.ToUInt32(data, Pos); Pos += 4; return v; }
        public ulong U64() { Need(8); ulong v = BitConverter.ToUInt64(data, Pos); Pos += 8; return v; }

        public byte[] Bytes(int n)
        {
            Need(n);
            byte[] b = new byte[n];
            Buffer.BlockCopy(data, Pos, b, 0, n);
            Pos += n;
            return b;
        }

        /// <summary>Reads an element count and rejects impossible ones before anything is allocated.</summary>
        public int Count(int minElementSize)
        {
            uint n = U32();
            if ((long)n * minElementSize > End - Pos) throw new FormatException("Impossible element count " + n + " at offset 0x" + (Pos - 4).ToString("X") + ".");
            return (int)n;
        }

        /// <summary>Block sizes include their own four bytes.</summary>
        public int BlockEnd()
        {
            int start = Pos;
            uint size = U32();
            if (size < 4 || size > End - start) throw new FormatException("Invalid block size " + size + " at offset 0x" + start.ToString("X") + ".");
            return start + (int)size;
        }
    }

    /// <summary>A complete .prop file: MSV5/MSV6 meta stream header plus the root PropertySet.</summary>
    public sealed class PropFile
    {
        const int MaxDepth = 64;

        public string Magic = "MSV6";
        public List<KeyValuePair<ulong, uint>> Versions = new List<KeyValuePair<ulong, uint>>();
        public PropSet Root = new PropSet();
        byte[] defaultTail = new byte[0], otherSections = new byte[0];
        uint debugSize, asyncSize;

        // ---------------------------------------------------------------- reading

        public static PropFile Load(byte[] d)
        {
            PropFile f = new PropFile();
            ByteReader r = new ByteReader(d);
            if (d.Length < 20) throw new FormatException("This file is too small to be a Telltale .prop file.");
            byte[] m = r.Bytes(4);
            Array.Reverse(m); // stored little-endian: "6VSM"
            f.Magic = Encoding.ASCII.GetString(m);
            if (f.Magic != "MSV6" && f.Magic != "MSV5")
            {
                if (f.Magic == "MTRE" || f.Magic == "MBIN")
                    throw new FormatException("This is an older " + f.Magic + " file. The editor supports MSV5 and MSV6 files (2013 and later games).");
                throw new FormatException("This is not a Telltale meta stream (no MSV5/MSV6 signature). Extract it from its .ttarch2 archive first.");
            }
            uint size = r.U32();
            f.debugSize = r.U32();
            f.asyncSize = r.U32();
            if (((size | f.debugSize | f.asyncSize) & 0x80000000) != 0)
                throw new FormatException("This file uses compressed sections, which the editor does not support.");
            int n = r.Count(12);
            for (int i = 0; i < n; i++)
            {
                ulong h = r.U64();
                f.Versions.Add(new KeyValuePair<ulong, uint>(h, r.U32()));
            }
            if (size > d.Length - r.Pos) throw new FormatException("The file is truncated.");
            int end = r.Pos + (int)size;
            r.End = end;
            f.Root = f.ReadSet(r, 0);
            f.defaultTail = r.Bytes(end - r.Pos);
            r.End = d.Length;
            f.otherSections = r.Bytes(d.Length - end);
            return f;
        }

        uint VersionOf(ulong hash)
        {
            foreach (KeyValuePair<ulong, uint> v in Versions) if (v.Key == hash) return v.Value;
            return 0;
        }

        public TypeDef Layout(TypeDef t)
        {
            uint v = VersionOf(t.Hash);
            if (v == 0 || v == t.Version) return t;
            if (t.Variants != null) foreach (TypeDef x in t.Variants) if (x.Version == v) return x;
            throw new FormatException("This game uses a different layout of " + t.Name + " (version " + v.ToString("X8") + ").");
        }

        PropSet ReadSet(ByteReader r, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("Data is nested too deeply.");
            PropSet s = new PropSet();
            s.Version = (int)r.U32();
            s.Flags = r.U32();
            if (s.Version != 2) throw new FormatException("Unsupported property set version " + s.Version + ".");
            int outer = r.End;
            int end = r.BlockEnd();
            r.End = end;
            if ((s.Flags & PropSet.FlagEmptyBody) != 0)
            {
                s.Opaque = r.Bytes(end - r.Pos);
                s.OpaqueGroups = -1;
                if (s.Opaque.Length > 0) s.OpaqueReason = "Set is flagged as having no body, but data was found.";
                r.End = outer;
                return s;
            }
            int parents = r.Count(8);
            for (int i = 0; i < parents; i++) s.Parents.Add(r.U64());
            int groups = r.Count(12);
            for (int i = 0; i < groups; i++)
            {
                int start = r.Pos;
                try
                {
                    ulong h = r.U64();
                    TypeDef t = Types.ByHash(h);
                    if (t == null) throw new FormatException("Unknown property type " + Names.Hex(h) + ".");
                    Group g = new Group();
                    g.Type = t;
                    int count = r.Count(8);
                    for (int k = 0; k < count; k++)
                    {
                        Prop p = new Prop();
                        p.Key = r.U64();
                        p.Value = ReadVal(r, t, depth + 1);
                        g.Props.Add(p);
                    }
                    s.Groups.Add(g);
                }
                catch (FormatException e)
                {
                    // A type's size is not stored, so nothing after an unknown one can be located: keep it all as raw bytes.
                    r.End = end;
                    r.Pos = start;
                    s.Opaque = r.Bytes(end - start);
                    s.OpaqueGroups = groups - i;
                    s.OpaqueReason = e.Message;
                    r.End = outer;
                    return s;
                }
            }
            if ((s.Flags & PropSet.FlagEmbeddedParent) != 0) s.EmbeddedParent = ReadSet(r, depth + 1);
            if (r.Pos < end)
            {
                s.OpaqueReason = "Extra data after the last property.";
                s.Opaque = r.Bytes(end - r.Pos);
            }
            r.End = outer;
            return s;
        }

        /// <summary>An independent copy of a value.</summary>
        public Val Clone(Val v) { return ReadVal(new ByteReader(ValueBytes(v)), Types.ByHash(v.Type.Hash), 0); }

        Val ReadVal(ByteReader r, TypeDef t, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("Data is nested too deeply.");
            Val v = new Val();
            v.Type = t;
            switch (t.Kind)
            {
                case Kind.Primitive: v.Data = Primitive.Read(r, t.Name); break;
                case Kind.String:
                    byte[] raw = r.Bytes(r.Count(1));
                    string s = Encoding.UTF8.GetString(raw);
                    if (!Same(Encoding.UTF8.GetBytes(s), raw)) { v.Latin1 = true; s = Encoding.GetEncoding(28591).GetString(raw); }
                    v.Data = s;
                    break;
                case Kind.Symbol:
                case Kind.Handle: v.Data = r.U64(); break;
                case Kind.PropertySet: v.Data = ReadSet(r, depth + 1); break;
                case Kind.Class:
                    v.Type = t = Layout(t);
                    List<Val> fields = new List<Val>();
                    foreach (Member m in t.Members)
                    {
                        TypeDef mt = m.Type;
                        if (!mt.Blocked) { fields.Add(ReadVal(r, mt, depth + 1)); continue; }
                        int outer = r.End, end = r.BlockEnd();
                        r.End = end;
                        fields.Add(ReadVal(r, mt, depth + 1));
                        if (r.Pos != end) throw new FormatException("Unexpected size of " + t.Name + "." + m.Name + ".");
                        r.End = outer;
                    }
                    v.Data = fields;
                    break;
                case Kind.List:
                case Kind.Array:
                    int n = t.Kind == Kind.Array ? t.Length : r.Count(1);
                    List<Val> items = new List<Val>();
                    for (int i = 0; i < n; i++) items.Add(ReadVal(r, t.Element, depth + 1));
                    v.Data = items;
                    break;
                case Kind.Map:
                    int c = r.Count(2);
                    List<Val[]> entries = new List<Val[]>();
                    for (int i = 0; i < c; i++)
                    {
                        Val key = ReadVal(r, t.Key, depth + 1);
                        entries.Add(new Val[] { key, ReadVal(r, t.Element, depth + 1) });
                    }
                    v.Data = entries;
                    break;
            }
            return v;
        }

        // ---------------------------------------------------------------- writing

        public byte[] Save()
        {
            List<KeyValuePair<ulong, uint>> versions = new List<KeyValuePair<ulong, uint>>(Versions);
            Collect(Root, versions);
            byte[] body = Bytes(delegate(BinaryWriter w) { WriteSet(w, Root); w.Write(defaultTail); });
            return Bytes(delegate(BinaryWriter w)
            {
                byte[] m = Encoding.ASCII.GetBytes(Magic);
                Array.Reverse(m);
                w.Write(m);
                w.Write((uint)body.Length);
                w.Write(debugSize);
                w.Write(asyncSize);
                w.Write((uint)versions.Count);
                foreach (KeyValuePair<ulong, uint> v in versions) { w.Write(v.Key); w.Write(v.Value); }
                w.Write(body);
                w.Write(otherSections);
            });
        }

        delegate void Writer(BinaryWriter w);

        static byte[] Bytes(Writer write)
        {
            MemoryStream ms = new MemoryStream();
            BinaryWriter w = new BinaryWriter(ms);
            write(w);
            w.Flush();
            return ms.ToArray();
        }

        public static byte[] ValueBytes(Val v) { return Bytes(delegate(BinaryWriter w) { WriteVal(w, v); }); }
        public static byte[] SetBytes(PropSet s) { return Bytes(delegate(BinaryWriter w) { WriteSet(w, s); }); }

        /// <summary>Adds class versions the header is missing; entries that are already there are kept as they are.</summary>
        void Collect(PropSet s, List<KeyValuePair<ulong, uint>> list)
        {
            Need(list, "PropertySet", Types.PropertySetHash, Types.PropertySetVersion);
            Need(list, "Flags", Types.FlagsHash, Types.FlagsVersion);
            if (s.Parents.Count > 0 || s.Groups.Count > 0) Need(list, "Symbol", Types.SymbolHash, Types.SymbolVersion);
            foreach (Group g in s.Groups) foreach (Prop p in g.Props) Collect(p.Value, list);
            if (s.EmbeddedParent != null) Collect(s.EmbeddedParent, list);
        }

        void Collect(Val v, List<KeyValuePair<ulong, uint>> list)
        {
            if (v.Type.Kind == Kind.Symbol || v.Type.Kind == Kind.Handle) Need(list, "Symbol", Types.SymbolHash, Types.SymbolVersion);
            if (v.Set != null) Collect(v.Set, list);
            if (v.Type.ListedInHeader) Need(list, v.Type.Name, v.Type.Hash, v.Type.Version);
            if (v.Items != null) foreach (Val x in v.Items) Collect(x, list);
            if (v.Entries != null) foreach (Val[] e in v.Entries) { Collect(e[0], list); Collect(e[1], list); }
        }

        void Need(List<KeyValuePair<ulong, uint>> list, string name, ulong hash, uint version)
        {
            foreach (KeyValuePair<ulong, uint> v in list) if (v.Key == hash) return;
            if (Magic != "MSV6")
                throw new FormatException("This " + Magic + " file does not use the type " + name + " yet, and its " + Magic +
                                          " version number is not known. Use a type that is already in the file.");
            list.Add(new KeyValuePair<ulong, uint>(hash, version));
        }

        static void WriteBlock(BinaryWriter w, Writer body)
        {
            byte[] b = Bytes(body);
            w.Write((uint)(b.Length + 4));
            w.Write(b);
        }

        static void WriteSet(BinaryWriter w, PropSet s)
        {
            w.Write(s.Version);
            w.Write(s.Flags);
            WriteBlock(w, delegate(BinaryWriter b)
            {
                if (s.OpaqueGroups >= 0)
                {
                    b.Write((uint)s.Parents.Count);
                    foreach (ulong p in s.Parents) b.Write(p);
                    b.Write((uint)(s.Groups.Count + s.OpaqueGroups));
                    foreach (Group g in s.Groups)
                    {
                        b.Write(g.Type.Hash);
                        b.Write((uint)g.Props.Count);
                        foreach (Prop p in g.Props) { b.Write(p.Key); WriteVal(b, p.Value); }
                    }
                    if (s.EmbeddedParent != null) WriteSet(b, s.EmbeddedParent);
                }
                b.Write(s.Opaque);
            });
        }

        static void WriteVal(BinaryWriter w, Val v)
        {
            switch (v.Type.Kind)
            {
                case Kind.Primitive: Primitive.Write(w, v.Data); break;
                case Kind.String:
                    byte[] raw = (v.Latin1 ? Encoding.GetEncoding(28591) : Encoding.UTF8).GetBytes((string)v.Data);
                    w.Write((uint)raw.Length);
                    w.Write(raw);
                    break;
                case Kind.Symbol:
                case Kind.Handle: w.Write((ulong)v.Data); break;
                case Kind.PropertySet: WriteSet(w, v.Set); break;
                case Kind.Class:
                    foreach (Val x in v.Items)
                    {
                        if (x.Type.Blocked) WriteBlock(w, delegate(BinaryWriter b) { WriteVal(b, x); });
                        else WriteVal(w, x);
                    }
                    break;
                case Kind.List:
                case Kind.Array:
                    if (v.Type.Kind == Kind.List) w.Write((uint)v.Items.Count);
                    foreach (Val x in v.Items) WriteVal(w, x);
                    break;
                case Kind.Map:
                    w.Write((uint)v.Entries.Count);
                    foreach (Val[] e in v.Entries) { WriteVal(w, e[0]); WriteVal(w, e[1]); }
                    break;
            }
        }

        public static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // ---------------------------------------------------------------- text export

        public string Dump()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Format: " + Magic);
            sb.AppendLine("Class versions:");
            foreach (KeyValuePair<ulong, uint> v in Versions)
            {
                TypeDef t = Types.ByHash(v.Key);
                sb.AppendLine("  " + (t != null ? t.Name : Names.Hex(v.Key)) + " " + v.Value.ToString("X8"));
            }
            sb.AppendLine();
            Dump(sb, Root, "");
            return sb.ToString();
        }

        static void Dump(StringBuilder sb, PropSet s, string pad)
        {
            sb.AppendLine(pad + "PropertySet (flags 0x" + s.Flags.ToString("X") + ")");
            foreach (ulong p in s.Parents) sb.AppendLine(pad + "  parent: " + Names.Show(p));
            foreach (Group g in s.Groups)
            {
                sb.AppendLine(pad + "  [" + g.Type.Name + "]");
                foreach (Prop p in g.Props) Dump(sb, Names.Show(p.Key), p.Value, pad + "    ");
            }
            if (s.EmbeddedParent != null) { sb.AppendLine(pad + "  embedded parent:"); Dump(sb, s.EmbeddedParent, pad + "    "); }
            if (s.Opaque.Length > 0) sb.AppendLine(pad + "  undecoded: " + s.Opaque.Length + " bytes. " + s.OpaqueReason);
        }

        static void Dump(StringBuilder sb, string name, Val v, string pad)
        {
            sb.AppendLine(pad + name + " = " + v.Summary);
            if (v.Set != null) Dump(sb, v.Set, pad + "  ");
            if (v.Entries != null) foreach (Val[] e in v.Entries) Dump(sb, e[0].Summary, e[1], pad + "  ");
            if (v.Items == null) return;
            for (int i = 0; i < v.Items.Count; i++)
                Dump(sb, v.Type.Kind == Kind.Class ? v.Type.Members[i].Name : "[" + i + "]", v.Items[i], pad + "  ");
        }
    }
}
