namespace N2Porter;

sealed class Options
{
    public string Project, Netick2, Check, Package, ReportPath;
    public bool   Dry, CodeOnly, AssetsOnly;

    public const string GitUrl = "https://github.com/NetickNetworking/NetickForGameObjects.git";

    public const string Usage =
        "N2Porter <Unity project> [options]\n" +
        "  --netick2 <folder>   Netick 2's package folder (found from the project's C# projects or manifest)\n" +
        "  --package <spec>     manifest entry for Netick for GameObjects (default: its git URL)\n" +
        "  --check <folder>     compile the ported scripts against the Netick 3 assemblies in this folder\n" +
        "                       (a project's Library/ScriptAssemblies with Netick 3 in it) and list the errors\n" +
        "  --report <file>      write the report there instead (default: <project>/N2PorterReport.md)\n" +
        "  --dry                change nothing; report what would change\n" +
        "  --code-only, --assets-only\n" +
        "  --version";

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
            switch (a)
            {
                case "--netick2":
                    o.Netick2 = Next();
                    break;
                case "--check":
                    o.Check = Next();
                    break;
                case "--package":
                    o.Package = Next();
                    break;
                case "--report":
                    o.ReportPath = Next();
                    break;
                case "--dry":
                    o.Dry = true;
                    break;
                case "--code-only":
                    o.CodeOnly = true;
                    break;
                case "--assets-only":
                    o.AssetsOnly = true;
                    break;
                default:
                    if (a.StartsWith("--") || o.Project != null)
                        return null;
                    o.Project = a;
                    break;
            }
        }

        return o.Project == null ? null : o;
    }
}

/// <summary>What the porter changed and what is left to do by hand, by file and line.</summary>
sealed class Report
{
    public readonly List<(string File, int Pos, string Text)>  Manual  = new();   // Pos: in the file as it was; -1 for none
    public readonly Dictionary<string, Func<int, int>>         Lines   = new();   // a script's line, after the port, of a position before it
    public readonly List<string>                               Notes   = new();
    public readonly SortedDictionary<string, int>              Changes = new();
    public readonly List<(string File, int Line, string Text)> Errors  = new();
    public bool                                                LagCompensation;   // the project uses Netick 2 Pro's lag compensation

    public void Change(string what) => Changes[what] = Changes.TryGetValue(what, out int n) ? n + 1 : 1;

    public void Todo(string file, int pos, string text)
    {
        if (!Manual.Contains((file, pos, text)))
            Manual.Add((file, pos, text));
    }

    int Line(string file, int pos)
    {
        if (Lines.TryGetValue(file, out var map))
            return map(pos);
        string text = File.ReadAllText(file);
        return text.Take(Math.Min(pos, text.Length)).Count(c => c == '\n') + 1;
    }

    public string Render(string root)
    {
        var sb = new System.Text.StringBuilder();
        string Rel(string f) => f.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? f[(root.Length + 1)..].Replace('\\', '/') : f;
        sb.AppendLine("# Netick 2 to Netick 3 port\n");
        sb.AppendLine("## Ported\n");
        foreach (var (what, n) in Changes)
            sb.AppendLine($"- {what}: {n}");
        if (Notes.Count > 0)
        {
            sb.AppendLine("\n## Notes\n");
            foreach (string n in Notes)
                sb.AppendLine($"- {n}");
        }

        sb.AppendLine($"\n## To do by hand ({Manual.Count})\n");
        foreach (var (f, pos, t) in Manual.OrderBy(m => m.File).ThenBy(m => m.Pos))
            sb.AppendLine(pos < 0 ? $"- `{Rel(f)}` {t}" : $"- `{Rel(f)}:{Line(f, pos)}` {t}");
        if (Errors.Count > 0)
        {
            sb.AppendLine($"\n## Compile errors against Netick 3 ({Errors.Count})\n");
            foreach (var (f, l, t) in Errors.OrderBy(m => m.File).ThenBy(m => m.Line))
                sb.AppendLine($"- `{Rel(f)}:{l}` {t}");
        }

        return sb.ToString();
    }
}

/// <summary>Ports a Unity project from Netick 2 to Netick 3: its scripts, by what each name binds to in Netick 2, and
/// its scenes, prefabs, assets, assembly definitions and package manifest. What it cannot port is listed in a
/// report.</summary>
static class Program
{
    static int Main(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine(typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                                  .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().First().InformationalVersion);
            return 0;
        }

        Options o;
        try
        { o = Options.Parse(args); }
        catch (ArgumentException e) { Console.Error.WriteLine(e.Message); o = null; }

        if (o == null)
        {
            Console.Error.WriteLine(Options.Usage);
            return 2;
        }

        var report  = new Report();
        var project = UnityProject.Load(o, report);
        if (project == null)
            return 1;
        if (!o.AssetsOnly)
        {
            CodePass.Run(project, report);
            if (o.Check != null)
                CodeCheck.Run(project, o.Check, report);
            if (!o.Dry)
                foreach (var f in project.Files.Where(f => f.NewText != null))
                    File.WriteAllBytes(f.Path, f.Encode(f.NewText));
        }

        if (!o.CodeOnly)
            AssetPass.Run(project, o, report);
        if (report.LagCompensation)
            report.Todo(Path.Combine(project.Root, "Packages", "manifest.json"), -1,
                        "Install Lag Compensation for GameObjects (`com.karrar.netick.gameobjects.lagcompensation`): the project uses Netick 2 Pro's lag compensation.");
        string text = report.Render(project.Root);
        string path = o.ReportPath ?? Path.Combine(project.Root, "N2PorterReport.md");
        File.WriteAllText(path, text);
        Console.WriteLine(text);
        Console.WriteLine($"Report: {path}");
        return 0;
    }
}
