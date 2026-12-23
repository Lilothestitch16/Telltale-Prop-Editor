using System;
using System.Collections.Generic;
using System.Globalization;

namespace TelltalePropEditor
{
    public enum Kind { Primitive, String, Symbol, Handle, Class, List, Map, Array, PropertySet }

    public sealed class Member
    {
        public string Name;
        public string TypeName;
        public TypeDef Type { get { return Types.ByName(TypeName); } }
    }

    /// <summary>Describes how one engine type is laid out on disk. Loaded from data/types.txt.</summary>
    public sealed class TypeDef
    {
        public Kind Kind;
        public string Name;
        public ulong Hash;
        /// <summary>True when the engine writes a size prefix in front of this type if it is a class member.</summary>
        public bool Blocked;
        /// <summary>CRC32 of the class layout, written in the file header. Classes only.</summary>
        public uint Version;
        public List<Member> Members;
        /// <summary>Other layouts of the same class used by some games, chosen by the version in the file header.</summary>
        public List<TypeDef> Variants;
        public string KeyName, ElementName;
        public int Length;

        public TypeDef Key { get { return Types.ByName(KeyName); } }
        public TypeDef Element { get { return Types.ByName(ElementName); } }

        /// <summary>
        /// Plain vectors never appear in the header's version list, although other classes do
        /// (seen in real files: Color is listed, Vector3 is not).
        /// </summary>
        public bool ListedInHeader
        {
            get { return Kind == Kind.Class && Name != "Vector2" && Name != "Vector3" && Name != "Vector4"; }
        }

        public override string ToString() { return Name; }
    }

    public static class Types
    {
        static readonly Dictionary<string, TypeDef> byName = new Dictionary<string, TypeDef>(StringComparer.Ordinal);
        static readonly Dictionary<ulong, TypeDef> byHash = new Dictionary<ulong, TypeDef>();

        public const uint PropertySetVersion = 0x21F2BCC9, FlagsVersion = 0x0527D6BF, SymbolVersion = 0xB539B0FF;
        public static readonly ulong PropertySetHash = Crc64.Of("PropertySet"), FlagsHash = Crc64.Of("Flags"), SymbolHash = Crc64.Of("Symbol");

        public static readonly string[] Common =
        {
            "bool", "float", "int32", "String", "Symbol", "Color", "Vector2", "Vector3", "Vector4", "Quaternion", "TRange<float>", "AnimOrChore",
            "Handle<D3DMesh>", "DCArray<Handle<D3DMesh>>", "Handle<T3Texture>", "Handle<Skeleton>", "Handle<PhonemeTable>", "Handle<PropertySet>",
            "Handle<Chore>", "Handle<Animation>", "Handle<Scene>", "Handle<SoundData>", "PropertySet", "Map<String,PropertySet,less<String>>", "DCArray<String>"
        };

        public static IEnumerable<TypeDef> All { get { return byName.Values; } }

        public static TypeDef ByName(string n)
        {
            TypeDef t;
            if (n != null && byName.TryGetValue(n, out t)) return t;
            throw new FormatException("Type not known to this editor: " + n);
        }

        public static TypeDef ByHash(ulong h)
        {
            TypeDef t;
            return byHash.TryGetValue(h, out t) ? t : null;
        }

        public static void Init()
        {
            foreach (string line in Resources.Lines("types.txt"))
            {
                if (line[0] == '#') continue;
                string[] f = line.Split('\t');
                TypeDef t = new TypeDef();
                t.Name = f[1];
                t.Hash = Crc64.Of(f[1]);
                t.Blocked = f[2] == "1";
                switch (f[0])
                {
                    case "P": t.Kind = f[1] == "String" ? Kind.String : f[1] == "Symbol" ? Kind.Symbol : Kind.Primitive; break;
                    case "S": t.Kind = Kind.PropertySet; break;
                    case "H": t.Kind = Kind.Handle; break;
                    case "L": t.Kind = Kind.List; t.ElementName = f[3]; break;
                    case "M": t.Kind = Kind.Map; t.KeyName = f[3]; t.ElementName = f[4]; break;
                    case "A": t.Kind = Kind.Array; t.ElementName = f[3]; t.Length = int.Parse(f[4], CultureInfo.InvariantCulture); break;
                    default: // C = class, V = alternative layout of a class
                        t.Kind = Kind.Class;
                        t.Version = uint.Parse(f[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        t.Members = new List<Member>();
                        for (int i = 4; i + 1 < f.Length; i += 2)
                        {
                            Member m = new Member();
                            m.Name = f[i];
                            m.TypeName = f[i + 1];
                            t.Members.Add(m);
                        }
                        break;
                }
                if (f[0] == "V")
                {
                    TypeDef main = byName[t.Name];
                    if (main.Variants == null) main.Variants = new List<TypeDef>();
                    main.Variants.Add(t);
                }
                else
                {
                    byName[t.Name] = t;
                    byHash[t.Hash] = t;
                }
            }
        }
    }
}
