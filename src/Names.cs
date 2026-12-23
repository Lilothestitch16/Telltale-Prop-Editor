using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace TelltalePropEditor
{
    /// <summary>
    /// Telltale never stores names in .prop files, only CRC64 hashes of them.
    /// Polynomial 0x42F0E1EBA9EA3693 (ECMA-182), MSB first, initial value 0, no final XOR, ASCII letters lower-cased.
    /// </summary>
    public static class Crc64
    {
        static readonly ulong[] Table = Build();

        static ulong[] Build()
        {
            ulong[] t = new ulong[256];
            for (int i = 0; i < 256; i++)
            {
                ulong c = (ulong)i << 56;
                for (int k = 0; k < 8; k++)
                    c = (c & 0x8000000000000000UL) != 0 ? (c << 1) ^ 0x42F0E1EBA9EA3693UL : c << 1;
                t[i] = c;
            }
            return t;
        }

        public static ulong Of(string s)
        {
            ulong c = 0;
            foreach (byte raw in Encoding.UTF8.GetBytes(s))
            {
                byte b = raw >= (byte)'A' && raw <= (byte)'Z' ? (byte)(raw + 32) : raw;
                c = Table[(byte)(c >> 56) ^ b] ^ (c << 8);
            }
            return c;
        }
    }

    /// <summary>Maps hashes back to readable names. A hash whose name is not known is shown as 0x................</summary>
    public static class Names
    {
        static readonly Dictionary<ulong, string> map = new Dictionary<ulong, string>();
        static readonly List<string> userNames = new List<string>();
        static readonly string[] Extensions = { ".d3dmesh", ".d3dtx", ".skl", ".ptable", ".prop", ".chore", ".anm", ".scene" };
        static readonly string[] Parts =
        {
            "", "head", "body", "hair", "eyes", "eyesMouth", "eyesTeeth", "mouth", "teeth", "hands", "hat", "cap", "beard", "jacket", "coat",
            "legs", "arms", "torso", "shirt", "pants", "feet", "face", "eyelashes", "backpack", "glasses", "headBandaged", "headNoHat",
            "headNoHatBandaged", "headOrbitDamageA", "headOrbitDamageB", "headOrbitDamageC", "headNoHatOrbitDamageC", "headDamageA",
            "headDamageB", "bandage", "bandageClean", "bodyNoLeftEyeball", "bodyNoLeftEyeballSlashed", "headOrbitDamageD", "headNoHatOrbitDamageD", "bodyGuts", "bodyGutsFaded", "headGuts", "bodyBlood", "headBlood", "bodyCarverBlood", "headCarverBlood", "bodyUpper", "bodyLower", "bodyBloody", "headBloody"
        };

        public static int Count { get { return map.Count; } }
        public static ICollection<string> All { get { return map.Values; } }

        public static string UserFile
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TelltalePropEditor");
                return Path.Combine(dir, "user_names.txt");
            }
        }

        public static void Init()
        {
            foreach (string line in Resources.Lines("names.txt"))
                if (!line.StartsWith("#")) Add(line);
            try
            {
                if (File.Exists(UserFile))
                    foreach (string line in File.ReadAllLines(UserFile)) Add(line);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static bool Add(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            ulong h = Crc64.Of(name);
            if (map.ContainsKey(h)) return false;
            map[h] = name;
            const string mesh = ".d3dmesh";
            if (name.EndsWith(mesh, StringComparison.OrdinalIgnoreCase))
            {
                string stem = name.Substring(0, name.Length - mesh.Length);
                Add("Mesh " + stem + " - Visible");
                Add(stem + " - Diffuse Texture"); // materials are usually named after their mesh
            }
            return true;
        }

        /// <summary>Adds a name and remembers it for the next session.</summary>
        public static bool Learn(string name)
        {
            if (!Add(name)) return false;
            userNames.Add(name);
            return true;
        }

        public static void SaveLearned()
        {
            if (userNames.Count == 0) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(UserFile));
                File.AppendAllText(UserFile, string.Join(Environment.NewLine, userNames.ToArray()) + Environment.NewLine);
                userNames.Clear();
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Guesses related file names from the opened file's own name, e.g. sk54_kenny203 -> sk54_kenny203_head.d3dmesh.</summary>
        public static void GuessFrom(string path)
        {
            string stem = Path.GetFileNameWithoutExtension(path);
            foreach (string part in Parts)
                foreach (string ext in Extensions)
                    Add(stem + (part.Length > 0 ? "_" + part : "") + ext);
            // Models reuse materials of earlier episodes: sk54_kenny203 uses the material sk54_kenny202_body.
            string series = stem.TrimEnd("0123456789".ToCharArray());
            string number = stem.Substring(series.Length);
            if (number.Length == 0) return;
            for (int i = 0; i < 10; i++)
                foreach (string part in Parts)
                    Add(series + number.Substring(0, number.Length - 1) + i + (part.Length > 0 ? "_" + part : "") + " - Diffuse Texture");
        }

        public static string Find(ulong hash)
        {
            string s;
            return map.TryGetValue(hash, out s) ? s : null;
        }

        public static string Show(ulong hash)
        {
            if (hash == 0) return "";
            return Find(hash) ?? Hex(hash);
        }

        public static string Hex(ulong hash) { return "0x" + hash.ToString("X16"); }

        /// <summary>Accepts a name, or a raw hash written as 0x followed by exactly 16 hex digits.</summary>
        public static ulong Parse(string text)
        {
            text = text.Trim();
            if (text.Length == 0) return 0;
            ulong h;
            if (text.Length == 18 && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                ulong.TryParse(text.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out h))
                return h;
            Learn(text);
            return Crc64.Of(text);
        }
    }

    static class Resources
    {
        public static List<string> Lines(string name)
        {
            List<string> lines = new List<string>();
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            using (StreamReader r = new StreamReader(s, Encoding.UTF8))
            {
                string line;
                while ((line = r.ReadLine()) != null) if (line.Length > 0) lines.Add(line);
            }
            return lines;
        }
    }
}
