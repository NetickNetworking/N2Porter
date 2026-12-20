using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace N2Porter;

/// <summary>One of the game's scripts: its text, kept in the encoding it was read in.</summary>
sealed class SourceFile
{
    public string     Path, Text, NewText;
    public bool       Bom, Latin1;
    public SyntaxTree Tree;

    public static SourceFile Read(string path, CSharpParseOptions options)
    {
        byte[] b   = File.ReadAllBytes(path);
        bool   bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
        string text;
        bool   latin1 = false;
        try
        { text = new UTF8Encoding(false, true).GetString(b, bom ? 3 : 0, b.Length - (bom ? 3 : 0)); }
        catch (DecoderFallbackException) { text                                        = Encoding.Latin1.GetString(b); latin1 = true; }   // keeps every byte as it was

        var f = new SourceFile { Path = path, Text = text, Bom = bom, Latin1 = latin1 };
        f.Tree = CSharpSyntaxTree.ParseText(text, options, path);
        return f;
    }

    public byte[] Encode(string text)
    {
        if (Latin1)
            return Encoding.Latin1.GetBytes(text);
        byte[] body = new UTF8Encoding(false).GetBytes(text);
        return Bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }
}

/// <summary>A Unity project's scripts and what they compile against, read from the C# projects Unity generates,
/// else from the Unity install the project names.</summary>
sealed class UnityProject
{
    public string             Root, Netick2;
    public List<SourceFile>   Files        = new();
    public List<SyntaxTree>   Context      = new();   // scripts the game compiles with but the porter leaves alone
    public List<string>       References   = new();
    public HashSet<string>    N2Assemblies = new(StringComparer.OrdinalIgnoreCase) { "Netick", "Netick.Unity", "Netick.Unity.Pro" };
    public CSharpParseOptions Parse;

    sealed class CsProj
    {
        public string       Name, Path;
        public List<string> Compile = new(), Hints = new(), ProjectRefs = new();
        public string[]     Defines = [];
        public string       Lang;
    }

    public static UnityProject Load(Options o, Report report)
    {
        var p = new UnityProject { Root = System.IO.Path.GetFullPath(o.Project).TrimEnd('\\', '/') };
        if (!Directory.Exists(System.IO.Path.Combine(p.Root, "Assets")))
        {
            Console.Error.WriteLine($"{p.Root} is not a Unity project: it has no Assets folder.");
            return null;
        }

        var projs = Directory.GetFiles(p.Root, "*.csproj").Select(Read).ToList();
        p.Netick2 = o.Netick2 != null ? System.IO.Path.GetFullPath(o.Netick2) : FindNetick2(p.Root, projs);
        if (p.Netick2 == null)
        {
            Console.Error.WriteLine("Netick 2 was not found: pass its package folder with --netick2.");
            return null;
        }

        p.Netick2 = p.Netick2.TrimEnd('\\', '/');
        string assets = System.IO.Path.Combine(p.Root, "Assets") + System.IO.Path.DirectorySeparatorChar;
        bool Ours(string f) => f.StartsWith(assets, StringComparison.OrdinalIgnoreCase) && !InNetick2(p, f) && File.Exists(f);   // Unity's projects can list deleted files
        string scripts = System.IO.Path.Combine(p.Root, "Library", "ScriptAssemblies");
        if (projs.Count > 0)
        {
            var game = projs.Where(c => c.Compile.Any(Ours)).ToList();
            foreach (var c in projs.Where(c => c.Compile.Count > 0 && c.Compile.All(f => InNetick2(p, f))))
                p.N2Assemblies.Add(c.Name);
            var main = game.FirstOrDefault(c => c.Name == "Assembly-CSharp") ?? game.FirstOrDefault() ?? projs[0];
            p.Parse = ParseOptions(main.Defines, main.Lang);
            var refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in game)
            {
                foreach (string h in c.Hints)
                    refs.TryAdd(System.IO.Path.GetFileName(h), h);
                foreach (string r in c.ProjectRefs)
                {
                    if (game.Any(g => g.Name == r))
                        continue;
                    string dll = System.IO.Path.Combine(scripts, r + ".dll");
                    if (File.Exists(dll))
                        refs.TryAdd(r + ".dll", dll);
                    else if (projs.FirstOrDefault(x => x.Name == r) is { } src)
                        p.Context.AddRange(src.Compile.Where(File.Exists).Select(f => SourceFile.Read(f, p.Parse).Tree));
                }
            }

            p.References.AddRange(refs.Values.Where(File.Exists));
            foreach (string f in game.SelectMany(c => c.Compile).Where(Ours).Distinct(StringComparer.OrdinalIgnoreCase))
                p.Files.Add(SourceFile.Read(f, p.Parse));
        }
        else if (!FromInstall(p, report))
            return null;

        report.Notes.Add($"Netick 2 from {p.Netick2}; {p.Files.Count} script(s), {p.References.Count} reference(s).");
        return p;
    }

    static bool InNetick2(UnityProject p, string f) => f.StartsWith(p.Netick2 + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static CsProj Read(string path)
    {
        var x   = XDocument.Load(path);
        var dir = System.IO.Path.GetDirectoryName(path);
        var c   = new CsProj { Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path) };
        string Full(string f) => System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(f) ? f : System.IO.Path.Combine(dir, f));
        foreach (var e in x.Descendants())
        {
            switch (e.Name.LocalName)
            {
                case "AssemblyName":
                    c.Name = e.Value.Trim();
                    break;
                case "DefineConstants":
                    c.Defines = e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    break;
                case "LangVersion":
                    c.Lang = e.Value.Trim();
                    break;
                case "HintPath":
                    c.Hints.Add(Full(e.Value.Trim()));
                    break;
                case "Compile":
                    if (e.Attribute("Include") is { } i && i.Value.EndsWith(".cs"))
                        c.Compile.Add(Full(i.Value));
                    break;
                case "ProjectReference":
                    string n = e.Elements().FirstOrDefault(n => n.Name.LocalName == "Name")?.Value;
                    c.ProjectRefs.Add(n ?? System.IO.Path.GetFileNameWithoutExtension(e.Attribute("Include")?.Value ?? ""));
                    break;
            }
        }

        return c;
    }

    static CSharpParseOptions ParseOptions(IEnumerable<string> defines, string lang)
    {
        var v = LanguageVersion.Latest;
        if (lang != null)
            LanguageVersionFacts.TryParse(lang, out v);
        return new CSharpParseOptions(v, preprocessorSymbols: defines);
    }

    // The folder of the com.karrar.netick package: from a C# project's reference to Netick.Unity.dll, else the manifest.
    static string FindNetick2(string root, List<CsProj> projs)
    {
        foreach (string h in projs.SelectMany(c => c.Hints).Where(h => h.EndsWith("Netick.Unity.dll", StringComparison.OrdinalIgnoreCase)))
        {
            for (var d = new DirectoryInfo(System.IO.Path.GetDirectoryName(h)); d != null; d = d.Parent)
                if (File.Exists(System.IO.Path.Combine(d.FullName, "package.json")) &&
                    File.ReadAllText(System.IO.Path.Combine(d.FullName, "package.json")).Contains("\"com.karrar.netick\""))
                    return d.FullName;
            return System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(h), "..", ".."));
        }

        string manifest = System.IO.Path.Combine(root, "Packages", "manifest.json");
        if (File.Exists(manifest))
        {
            var m = Regex.Match(File.ReadAllText(manifest), "\"com\\.karrar\\.netick\"\\s*:\\s*\"file:([^\"]+)\"");
            if (m.Success)
                return System.IO.Path.GetFullPath(System.IO.Path.Combine(root, "Packages", m.Groups[1].Value));
            var cached = Directory.Exists(System.IO.Path.Combine(root, "Library", "PackageCache"))
                ? Directory.GetDirectories(System.IO.Path.Combine(root, "Library", "PackageCache"), "com.karrar.netick@*").FirstOrDefault()
                : null;
            if (cached != null)
                return cached;
        }

        string inAssets = System.IO.Path.Combine(root, "Assets", "Netick");
        return Directory.Exists(inAssets) ? inAssets : null;
    }

    // Without generated C# projects: every script under Assets, against the Unity install the project names.
    static bool FromInstall(UnityProject p, Report report)
    {
        string version = File.ReadAllLines(System.IO.Path.Combine(p.Root, "ProjectSettings", "ProjectVersion.txt"))
                             .First(l => l.StartsWith("m_EditorVersion:"))["m_EditorVersion:".Length..].Trim();
        string editor  = Editor(version);
        if (!Directory.Exists(editor))
        {
            Console.Error.WriteLine($"Unity {version} was not found at {editor}. Open the project in Unity once so it writes its C# projects.");
            return false;
        }

        var refs = new List<string>();
        refs.AddRange(Directory.GetFiles(System.IO.Path.Combine(editor, "Managed", "UnityEngine"), "*.dll"));
        refs.Add(System.IO.Path.Combine(editor, "NetStandard", "ref", "2.1.0", "netstandard.dll"));
        refs.AddRange(Directory.GetFiles(System.IO.Path.Combine(editor, "NetStandard", "compat", "2.1.0", "shims", "netstandard"), "*.dll"));
        refs.AddRange(Directory.GetFiles(p.Netick2, "*.dll", SearchOption.AllDirectories));
        string scripts = System.IO.Path.Combine(p.Root, "Library", "ScriptAssemblies");
        if (Directory.Exists(scripts))
            refs.AddRange(Directory.GetFiles(scripts, "*.dll").Where(f => !System.IO.Path.GetFileName(f).StartsWith("Assembly-CSharp")));
        p.References.AddRange(refs.GroupBy(System.IO.Path.GetFileName).Select(g => g.First()));
        p.Parse = ParseOptions(["UNITY_EDITOR", "UNITY_STANDALONE", "UNITY_2022_3_OR_NEWER", "NETICK", "ENABLE_MONO", "NET_STANDARD_2_1"], "9.0");
        foreach (string f in Directory.GetFiles(System.IO.Path.Combine(p.Root, "Assets"), "*.cs", SearchOption.AllDirectories).Where(f => !InNetick2(p, f)))
            p.Files.Add(SourceFile.Read(f, p.Parse));
        report.Notes.Add("No C# projects from Unity were found, so scripts were read against the Unity install with a default set of defines.");
        return true;
    }

    // The Data folder of a Unity version Unity Hub installed: in the folder set in the Hub, else in its default one.
    static string Editor(string version)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string hub  = OperatingSystem.IsWindows() ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UnityHub")
                    : OperatingSystem.IsMacOS() ? System.IO.Path.Combine(home, "Library", "Application Support", "UnityHub")
                                                  : System.IO.Path.Combine(home, ".config", "UnityHub");
        string set  = System.IO.Path.Combine(hub, "secondaryInstallPath.json");
        string root = File.Exists(set) ? File.ReadAllText(set).Trim().Trim('"').Replace("\\\\", "\\") : "";
        if (root.Length == 0 || !Directory.Exists(System.IO.Path.Combine(root, version)))
            root = OperatingSystem.IsWindows() ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Unity", "Hub", "Editor")
                 : OperatingSystem.IsMacOS() ? "/Applications/Unity/Hub/Editor"
                                               : System.IO.Path.Combine(home, "Unity", "Hub", "Editor");
        return OperatingSystem.IsMacOS() ? System.IO.Path.Combine(root, version, "Unity.app", "Contents")
                                         : System.IO.Path.Combine(root, version, "Editor", "Data");
    }
}
