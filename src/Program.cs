using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("Telltale Prop Editor")]
[assembly: AssemblyProduct("Telltale Prop Editor")]
[assembly: AssemblyDescription("Editor for Telltale Tool PropertySet (.prop) files")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace TelltalePropEditor
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ModPackage.LoadLibrary;
            Types.Init();
            Names.Init();
            if (args.Length == 3 && args[0] == "--dump") return Run(args[2], delegate
            {
                Names.GuessFrom(args[1]);
                return PropFile.Load(File.ReadAllBytes(args[1])).Dump();
            });
            if (args.Length == 3 && args[0] == "--checkmod") return Run(args[2], delegate { return ModCheck.Report(args[1]); });
            if (args.Length == 3 && args[0] == "--verify") return Run(args[2], delegate { return Verifier.Folder(args[1]); });

            try { if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetProcessDPIAware(); }
            catch (EntryPointNotFoundException) { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
            return 0;
        }

        static int Run(string output, Func<string> job)
        {
            try { File.WriteAllText(output, job()); return 0; }
            catch (Exception e)
            {
                try { File.WriteAllText(output, "ERROR: " + e.Message); } catch (IOException) { }
                return 1;
            }
        }
    }

    /// <summary>Opens .prop files, writes them back in memory and checks that not a single byte changed.</summary>
    public static class Verifier
    {
        public static string Folder(string path)
        {
            string[] files = File.Exists(path) ? new string[] { path } : Directory.GetFiles(path, "*.prop", SearchOption.AllDirectories);
            int ok = 0, partial = 0, failed = 0;
            StringBuilder detail = new StringBuilder();
            foreach (string f in files)
            {
                try
                {
                    byte[] d = File.ReadAllBytes(f);
                    PropFile p = PropFile.Load(d);
                    if (!PropFile.Same(d, p.Save())) { failed++; detail.AppendLine("CHANGED  " + f); continue; }
                    string why = Undecoded(p.Root);
                    if (why == null) ok++;
                    else { partial++; detail.AppendLine("PARTIAL  " + f + "   " + why); }
                }
                catch (Exception e)
                {
                    if (!(e is FormatException || e is IOException || e is UnauthorizedAccessException)) throw;
                    failed++;
                    detail.AppendLine("FAILED   " + f + "   " + e.Message);
                }
            }
            return files.Length + " file(s): " + ok + " fully decoded and byte-identical, " + partial + " partly decoded and byte-identical, " +
                   failed + " failed." + Environment.NewLine + Environment.NewLine + detail;
        }

        /// <summary>The reason some data could not be decoded, or null when everything was.</summary>
        public static string Undecoded(PropSet s)
        {
            if (s.Opaque.Length > 0) return s.OpaqueReason;
            foreach (Group g in s.Groups) foreach (Prop p in g.Props) { string r = Undecoded(p.Value); if (r != null) return r; }
            return s.EmbeddedParent != null ? Undecoded(s.EmbeddedParent) : null;
        }

        static string Undecoded(Val v)
        {
            if (v.Set != null) return Undecoded(v.Set);
            if (v.Items != null) foreach (Val x in v.Items) { string r = Undecoded(x); if (r != null) return r; }
            if (v.Entries != null) foreach (Val[] e in v.Entries) { string r = Undecoded(e[1]); if (r != null) return r; }
            return null;
        }
    }
}
