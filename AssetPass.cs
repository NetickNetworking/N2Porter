using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

namespace N2Porter;

/// <summary>Points scenes, prefabs and assets at Netick 3's scripts, and moves assembly definitions and the package
/// manifest to Netick 3. A component of a class inside a Netick 2 DLL is referenced by the DLL's GUID and a file id
/// made from its namespace and name; one of a Netick 2 script by the script's GUID.</summary>
static class AssetPass
{
    // Netick 2 classes Netick 3 calls something else.
    static readonly Dictionary<string, string> Classes = new() { ["LiteNetLibTransportProvider"] = "UdpTransportProvider" };

    // Netick 2 assembly definitions -> Netick 3's; "" drops the reference.
    static readonly Dictionary<string, string> Assemblies = new()
    {
        ["Netick.Samples"]              = "Netick.Unity.Samples.Helpers",
        ["Netick.Unity.Samples"]        = "Netick.Unity.Samples.Helpers",
        ["Netick.Unity.Pro"]            = "Netick.Unity.LagCompensation",
        ["Netick.Unity.Pro.Editor"]     = "Netick.Unity.LagCompensation.Editor",
        ["LiteNetLib"]                  = "",
        ["Unity.Netick.Helper.CodeGen"] = "",
    };

    // Lag Compensation for GameObjects keeps Netick 2 Pro's GUIDs for its scripts and assembly definitions.
    static readonly Dictionary<string, string> LagCompensation = new()
    {
        ["HitShape"]                            = "82afec89e60ce0b48be2027f374c4c38",
        ["HitShapeContainer"]                   = "cb6037096fa98ca419b8ac66b2ee212e",
        ["Netick.Unity.LagCompensation"]        = "7bb049f2b45c64548bd9dc2d90ce1b07",
        ["Netick.Unity.LagCompensation.Editor"] = "30e9e28603072e143894cfdc955818db",
    };

    // Netick 2's own assets under the name Netick 3 gives what they hold.
    static readonly Dictionary<string, string> Carried = new() { ["LiteNetLibTransportProvider"] = "UDP Transport" };

    // Fields that held a prefab's GameObject in Netick 2 and hold its NetworkObject in Netick 3, under another name:
    // a former name cannot carry a reference across types, so the pass rewrites them. Class -> (Netick 2, Netick 3).
    static readonly Dictionary<string, (string From, string To)> PrefabFields = new() { ["PlayerSpawner"] = ("PlayerPrefab", "_playerPrefab") };

    static readonly Regex ScriptRef = new(@"\{fileID: (-?\d+), guid: (\w+), type: 3\}", RegexOptions.Compiled);
    static readonly Regex AssetRef  = new(@"\{fileID: -?\d+, guid: (\w+), type: 2\}", RegexOptions.Compiled);
    static readonly Regex Doc       = new(@"^--- !u!(\d+) &(-?\d+)[^\n]*\n", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex Script    = new(@"^\s*m_Script: \{fileID: (-?\d+), guid: (\w+), type: 3\}", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex Owner     = new(@"^\s*m_GameObject: \{fileID: (-?\d+)\}", RegexOptions.Multiline | RegexOptions.Compiled);
    static readonly Regex Override  = new(@"^(\s*- target: \{fileID: (-?\d+), guid: (\w+), type: 3\}\r?\n\s*propertyPath: )(\w+)(\r?\n\s*value:[^\r\n]*\r?\n\s*objectReference: )" +
                                          @"\{fileID: (-?\d+)(?:, guid: (\w+),\s+type: 3)?\}", RegexOptions.Multiline | RegexOptions.Compiled);

    public static void Run(UnityProject p, Options o, Report report)
    {
        var scripts = new Dictionary<string, string>(Netick3.Scripts);      // Netick 3 class -> script GUID
        var asmdefs = new Dictionary<string, string>(Netick3.Assemblies);   // Netick 3 assembly definition name -> GUID
        foreach (var (name, guid) in LagCompensation)
            (name.StartsWith("Netick.") ? asmdefs : scripts).TryAdd(name, guid);

        var dlls    = new Dictionary<string, (string Dll, Dictionary<long, string> Types)>();   // DLL GUID -> its classes by file id
        var sources = new Dictionary<string, string>();                                       // script GUID -> class
        var n2Asm   = new Dictionary<string, string>();                                       // asmdef GUID -> name
        foreach (string f in Files(p.Netick2, "*.dll").Where(f => File.Exists(f + ".meta")))
            dlls[Guid(f + ".meta")] = (Path.GetFileName(f), Types(f));
        foreach (string f in Files(p.Netick2, "*.cs").Where(f => File.Exists(f + ".meta")))
            sources[Guid(f + ".meta")] = Path.GetFileNameWithoutExtension(f);
        foreach (string f in Files(p.Netick2, "*.asmdef").Where(f => File.Exists(f + ".meta")))
            n2Asm[Guid(f + ".meta")] = AsmdefName(f);

        var missing = new SortedDictionary<string, int>();
        string To(string n2Class)
        {
            string name = Classes.TryGetValue(n2Class, out string n) ? n : n2Class;
            if (scripts.TryGetValue(name, out string guid))
            {
                report.LagCompensation |= LagCompensation.ContainsKey(name);
                return $"{{fileID: 11500000, guid: {guid}, type: 3}}";
            }

            missing[n2Class] = missing.TryGetValue(n2Class, out int c) ? c + 1 : 1;
            return null;
        }

        int hits = 0;
        string Map(Match m)
        {
            long id = long.Parse(m.Groups[1].Value);
            string guid = m.Groups[2].Value, to = null;
            if (dlls.TryGetValue(guid, out var dll))
                to = dll.Types.TryGetValue(id, out string cls) ? To(cls) : null;
            else if (sources.TryGetValue(guid, out string cls) && id == 11500000)
                to = To(cls);
            if (to == null)
                return m.Value;
            hits++;
            return to;
        }

        // Assets that ship inside Netick 2 (its transport), by GUID: one the project uses is copied into it.
        var n2Assets = new Dictionary<string, string>();
        var used     = new SortedSet<string>();
        foreach (string f in Files(p.Netick2, "*.asset").Where(f => File.Exists(f + ".meta") &&
                                                                    !Path.GetFileName(f).Equals("netickConfig.asset", StringComparison.OrdinalIgnoreCase)))
            n2Assets.TryAdd(Guid(f + ".meta"), f);

        string assets = Path.Combine(p.Root, "Assets");
        var    byGuid = scripts.GroupBy(s => s.Value).ToDictionary(g => g.Key, g => g.First().Key);   // Netick 3 script GUID -> class
        string ClassOf(Match script)
        {
            long   id   = long.Parse(script.Groups[1].Value);
            string guid = script.Groups[2].Value;
            if (dlls.TryGetValue(guid, out var dll))
                return dll.Types.GetValueOrDefault(id);
            return id != 11500000 ? null : sources.TryGetValue(guid, out string cls) ? cls : byGuid.GetValueOrDefault(guid);
        }

        var prefabs = new Dictionary<string, string>();   // prefab GUID -> path
        foreach (string f in Files(assets, "*.prefab").Where(f => File.Exists(f + ".meta")))
            prefabs.TryAdd(Guid(f + ".meta"), f);
        string PrefabText(string guid) => guid != null && prefabs.TryGetValue(guid, out string path) ? File.ReadAllText(path) : null;

        // The NetworkObject on GameObject `go` of a YAML asset, as a reference from `guid`'s asset (null: the same file).
        string NetworkObjectOf(string yaml, long go, string guid)
        {
            if (go == 0)
                return "{fileID: 0}";
            foreach (var (cls, id, _, body) in Docs(yaml ?? ""))
                if (cls == 114 && Owner.Match(body) is { Success: true } o && long.Parse(o.Groups[1].Value) == go && Script.Match(body) is { Success: true } s && ClassOf(s) == "NetworkObject")
                    return guid == null ? $"{{fileID: {id}}}" : $"{{fileID: {id}, guid: {guid}, type: 3}}";
            return null;
        }

        // A prefab-holding field Netick 3 retyped, on a component or in a prefab instance's overrides.
        string Retyped(string text, string file)
        {
            var edits = new List<(int At, int Length, string With)>();
            foreach (var (cls, _, start, body) in Docs(text))
            {
                if (cls != 114 || Script.Match(body) is not { Success: true } s || ClassOf(s) is not { } name || !PrefabFields.TryGetValue(name, out var field))
                    continue;
                var r = Regex.Match(body, $@"^([ \t]+){field.From}: \{{fileID: (-?\d+)(?:, guid: (\w+),\s+type: 3)?\}}", RegexOptions.Multiline);
                if (!r.Success)
                    continue;
                string guid = r.Groups[3].Success ? r.Groups[3].Value : null;
                string to   = NetworkObjectOf(guid == null ? text : PrefabText(guid), long.Parse(r.Groups[2].Value), guid);
                if (to == null)
                    report.Todo(file, -1, $"`{name}`'s `{field.From}` is not a prefab with a NetworkObject at its root: set it again in the inspector.");
                else
                    edits.Add((start + r.Index, r.Length, $"{r.Groups[1].Value}{field.To}: {to}"));
            }

            foreach (Match m in Override.Matches(text))
            {
                string target = PrefabText(m.Groups[3].Value), guid = m.Groups[7].Success ? m.Groups[7].Value : null;
                var owner = Docs(target ?? "").FirstOrDefault(d => d.Id == long.Parse(m.Groups[2].Value));
                if (owner.Body == null || Script.Match(owner.Body) is not { Success: true } s || ClassOf(s) is not { } name ||
                    !PrefabFields.TryGetValue(name, out var field) || field.From != m.Groups[4].Value)
                    continue;
                string to = NetworkObjectOf(guid == null ? text : PrefabText(guid), long.Parse(m.Groups[6].Value), guid);
                if (to == null)
                    report.Todo(file, -1, $"An override of `{name}`'s `{field.From}` is not a prefab with a NetworkObject at its root: set it again in the inspector.");
                else
                    edits.Add((m.Index, m.Length, $"{m.Groups[1].Value}{field.To}{m.Groups[5].Value}{to}"));
            }

            foreach (var (at, length, with) in edits.OrderByDescending(e => e.At))
                text = text[..at] + with + text[(at + length)..];
            if (edits.Count > 0)
                report.Change("Player prefab fields hold the prefab's NetworkObject, as Netick 3 does");
            return text;
        }

        foreach (string f in Files(assets, "*").Where(f => f.EndsWith(".unity") || f.EndsWith(".prefab") || f.EndsWith(".asset") || f.EndsWith(".preset")))
        {
            if (f.StartsWith(p.Netick2 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(f).Equals("netickConfig.asset", StringComparison.OrdinalIgnoreCase))
                continue;
            byte[] raw = File.ReadAllBytes(f);
            if (raw.Length < 5 || Encoding.ASCII.GetString(raw, 0, 5) != "%YAML")
                continue;   // a binary asset references no scripts by text
            string text = Encoding.UTF8.GetString(raw);
            foreach (Match m in AssetRef.Matches(text))
                if (n2Assets.ContainsKey(m.Groups[1].Value))
                    used.Add(m.Groups[1].Value);
            hits = 0;
            string done = ScriptRef.Replace(text, Map);
            if (hits > 0)
                report.Change("Component and asset script references moved to Netick 3");
            done = Retyped(done, f);
            if (done != text && !o.Dry)
                File.WriteAllBytes(f, Encoding.UTF8.GetBytes(done));
        }

        foreach (string guid in used)
            Carry(p, n2Assets[guid], guid, assets, Map, o, report);

        foreach (var (cls, count) in missing)
            report.Todo(assets, -1, $"`{cls}` ({count} reference(s) in scenes, prefabs or assets) has no Netick 3 counterpart: those components show as missing scripts.");
        foreach (string f in Files(assets, "*.asmdef").Where(f => !f.StartsWith(p.Netick2 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            Asmdef(f, n2Asm, asmdefs, o, report);
        Manifest(p, o, report);
        if (p.Netick2.StartsWith(assets + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            report.Todo(p.Netick2, -1, "Delete Netick 2's folder, keeping `Resources/netickConfig.asset` and its `.meta`, before opening the project.");
    }

    // A Netick 2 asset the project uses goes to Assets/Netick with its GUID, so references keep working once Netick 2
    // is gone, and with Netick 3's scripts. Netick 2's copy stays as it is: the project drops it with Netick 2.
    static void Carry(UnityProject p, string file, string guid, string assets, MatchEvaluator map, Options o, Report report)
    {
        bool InN2(string f) => f.StartsWith(p.Netick2 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        if (Files(assets, "*.meta").Any(m => !InN2(m) && Guid(m) == guid))
            return;   // carried already
        string name = Path.GetFileNameWithoutExtension(file), dir = Path.Combine(assets, "Netick");
        name = Carried.TryGetValue(name, out string n) ? n : name;
        string path = Path.Combine(dir, name + ".asset");
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(dir, $"{name} {i}.asset");
        string text = ScriptRef.Replace(File.ReadAllText(file), map);
        text = Regex.Replace(text, @"(?m)^(\s*m_Name: )[^\r\n]*", "${1}" + Path.GetFileNameWithoutExtension(path));
        report.Change("Netick 2's assets the project uses copied into Assets/Netick, on Netick 3's scripts");
        if (o.Dry)
            return;
        Directory.CreateDirectory(dir);
        File.WriteAllText(path, text);
        File.Copy(file + ".meta", path + ".meta");
    }

    // The documents of a YAML asset: class id, file id, where it starts and its text.
    static IEnumerable<(int Cls, long Id, int Start, string Body)> Docs(string yaml)
    {
        var heads = Doc.Matches(yaml);
        for (int i = 0; i < heads.Count; i++)
        {
            int end = i + 1 < heads.Count ? heads[i + 1].Index : yaml.Length;
            yield return (int.Parse(heads[i].Groups[1].Value), long.Parse(heads[i].Groups[2].Value), heads[i].Index, yaml[heads[i].Index..end]);
        }
    }

    static IEnumerable<string> Files(string root, string pattern) =>
        Directory.Exists(root)
            ? Directory.EnumerateFiles(root, pattern, SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}") &&
                                                                                           !f.Split(Path.DirectorySeparatorChar).Any(d => d.EndsWith('~') || d == "Tests"))
            : [];

    static string Guid(string meta)    => Regex.Match(File.ReadAllText(meta), @"^guid: (\w+)", RegexOptions.Multiline).Groups[1].Value;
    static string AsmdefName(string f) => Regex.Match(File.ReadAllText(f), "\"name\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;

    // The classes of a DLL by the file id Unity gives a component of each.
    static Dictionary<long, string> Types(string dll)
    {
        var map = new Dictionary<long, string>();
        try
        {
            using var pe = new PEReader(File.OpenRead(dll));
            var       md = pe.GetMetadataReader();
            foreach (var h in md.TypeDefinitions)
            {
                var t = md.GetTypeDefinition(h);
                if (!t.GetDeclaringType().IsNil)
                    continue;
                string ns = md.GetString(t.Namespace), name = md.GetString(t.Name);
                map.TryAdd(Md4.FileId(ns, name), name);
            }
        }
        catch (Exception e) when (e is BadImageFormatException or InvalidOperationException) { }   // a native plugin

        return map;
    }

    // References by name or GUID to Netick 2's assembly definitions.
    static void Asmdef(string f, Dictionary<string, string> n2Asm, Dictionary<string, string> n3Asm, Options o, Report report)
    {
        string text = File.ReadAllText(f);
        var    refs = Regex.Match(text, "\"references\"\\s*:\\s*\\[([^\\]]*)\\]");
        if (!refs.Success)
            return;
        bool byGuid  = refs.Groups[1].Value.Contains("GUID:");
        var  items   = Regex.Matches(refs.Groups[1].Value, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        var  kept    = new List<string>();
        bool changed = false;
        foreach (string item in items)
        {
            string name = item.StartsWith("GUID:") && n2Asm.TryGetValue(item[5..], out string n) ? n : item;
            if (!Assemblies.TryGetValue(name, out string to))
            {
                kept.Add(item);
                continue;
            }

            changed                = true;
            report.LagCompensation |= LagCompensation.ContainsKey(to);
            if (to.Length > 0)
                kept.Add(byGuid && n3Asm.TryGetValue(to, out string g) ? $"GUID:{g}" : to);
        }

        if (!changed)
            return;
        string indent = Regex.Match(refs.Groups[1].Value, "\n([ \t]*)\"").Groups[1].Value;
        string list   = kept.Count == 0 ? "[]" : indent.Length == 0 ? $"[{string.Join(", ", kept.Select(k => $"\"{k}\""))}]"
                      : $"[\n{string.Join(",\n", kept.Select(k => $"{indent}\"{k}\""))}\n{indent[..Math.Max(0, indent.Length - 4)]}]";
        report.Change("Assembly definition references moved to Netick 3");
        if (!o.Dry)
            File.WriteAllText(f, text[..refs.Index] + $"\"references\": {list}" + text[(refs.Index + refs.Length)..]);
    }

    static void Manifest(UnityProject p, Options o, Report report)
    {
        string path = Path.Combine(p.Root, "Packages", "manifest.json");
        if (!File.Exists(path))
            return;
        string text = File.ReadAllText(path);
        string spec = o.Package ?? Options.GitUrl;
        var    line = Regex.Match(text, "\"com\\.karrar\\.netick\"\\s*:\\s*\"[^\"]*\"");
        string next;
        if (line.Success)
            next = text[..line.Index] + $"\"com.karrar.netick.gameobjects\": \"{spec}\"" + text[(line.Index + line.Length)..];
        else if (!text.Contains("\"com.karrar.netick.gameobjects\""))
            next = Regex.Replace(text, "\"dependencies\"\\s*:\\s*\\{", m => m.Value + $"\n    \"com.karrar.netick.gameobjects\": \"{spec}\",", RegexOptions.None, TimeSpan.FromSeconds(1));
        else
            return;
        report.Change("Package manifest: Netick for GameObjects in place of Netick 2");
        if (!o.Dry)
            File.WriteAllText(path, next);
    }
}

/// <summary>MD4, for the file id Unity gives a class inside a DLL: the first four bytes of MD4("s\0\0\0" + namespace + name).</summary>
static class Md4
{
    public static int FileId(string ns, string name)
    {
        byte[] msg = [.. "s\0\0\0"u8, .. Encoding.UTF8.GetBytes(ns + name)];
        return BitConverter.ToInt32(Hash(msg), 0);
    }

    static uint Rol(uint x, int n) => (x << n) | (x >> (32 - n));

    public static byte[] Hash(byte[] input)
    {
        var m = new List<byte>(input) { 0x80 };
        while (m.Count % 64 != 56)
            m.Add(0);
        m.AddRange(BitConverter.GetBytes((ulong)input.Length * 8));
        uint a = 0x67452301, b = 0xefcdab89, c = 0x98badcfe, d = 0x10325476;
        var x = new uint[16];
        for (int off = 0; off < m.Count; off += 64)
        {
            for (int i = 0; i < 16; i++)
                x[i] = BitConverter.ToUInt32(m.GetRange(off + i * 4, 4).ToArray(), 0);
            uint A = a, B = b, C = c, D = d;
            int[] s1 = [3, 7, 11, 19], s2 = [3, 5, 9, 13], s3 = [3, 9, 11, 15];
            int[] i2 = [0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15], i3 = [0, 8, 4, 12, 2, 10, 6, 14, 1, 9, 5, 13, 3, 11, 7, 15];
            for (int i = 0; i < 16; i++)
                Step(ref A, ref B, ref C, ref D, i, (p, q, r) => (p & q) | (~p & r), x[i], 0, s1);
            for (int i = 0; i < 16; i++)
                Step(ref A, ref B, ref C, ref D, i, (p, q, r) => (p & q) | (p & r) | (q & r), x[i2[i]], 0x5a827999, s2);
            for (int i = 0; i < 16; i++)
                Step(ref A, ref B, ref C, ref D, i, (p, q, r) => p ^ q ^ r, x[i3[i]], 0x6ed9eba1, s3);
            a += A;
            b += B;
            c += C;
            d += D;
        }

        return [.. BitConverter.GetBytes(a), .. BitConverter.GetBytes(b), .. BitConverter.GetBytes(c), .. BitConverter.GetBytes(d)];
    }

    // One round step: the word it updates rotates A, D, C, B.
    static void Step(ref uint A, ref uint B, ref uint C, ref uint D, int i, Func<uint, uint, uint, uint> f, uint xk, uint k, int[] s)
    {
        switch (i % 4)
        {
            case 0:
                A = Rol(A + f(B, C, D) + xk + k, s[0]);
                break;
            case 1:
                D = Rol(D + f(A, B, C) + xk + k, s[1]);
                break;
            case 2:
                C = Rol(C + f(D, A, B) + xk + k, s[2]);
                break;
            default:
                B = Rol(B + f(C, D, A) + xk + k, s[3]);
                break;
        }
    }
}

/// <summary>Compiles the ported scripts against Netick 3's assemblies and reports the errors in the game's files.</summary>
static class CodeCheck
{
    public static void Run(UnityProject p, string folder, Report report)
    {
        var refs = Directory.GetFiles(folder, "*.dll").Where(f => !Path.GetFileName(f).StartsWith("Assembly-CSharp"))
                            .ToDictionary(Path.GetFileName, f => f, StringComparer.OrdinalIgnoreCase);
        foreach (string r in p.References)
            if (!p.N2Assemblies.Contains(Path.GetFileNameWithoutExtension(r)) && !r.StartsWith(p.Netick2 + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                refs.TryAdd(Path.GetFileName(r), r);
        var trees = p.Files.Select(f => f.NewText == null ? f.Tree : Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(f.NewText, p.Parse, f.Path)).ToList();
        var comp  = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
            "N3Game", trees, refs.Values.Select(r => (Microsoft.CodeAnalysis.MetadataReference)Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(r)),
            new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
        foreach (var d in comp.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error))
        {
            var at = d.Location.GetLineSpan();
            report.Errors.Add((at.Path, at.StartLinePosition.Line + 1, $"{d.Id}: {d.GetMessage()}"));
        }
    }
}
