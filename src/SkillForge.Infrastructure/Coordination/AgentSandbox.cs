namespace SkillForge.Infrastructure.Coordination;

public sealed class AgentSandbox : IDisposable
{
    private const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private AgentSandbox(string root)
    {
        Root = root;
        Home = Create(Path.Combine(root, "home"));
        Temp = Create(Path.Combine(root, "tmp"));
        Work = Create(Path.Combine(root, "work"));
    }

    public string Root { get; }

    public string Home { get; }

    public string Temp { get; }

    public string Work { get; }

    public static AgentSandbox Create()
    {
        var parent = Path.Combine(Path.GetTempPath(), "skillforge-agents");
        Create(parent);
        return new AgentSandbox(Create(Path.Combine(parent, Guid.NewGuid().ToString("n"))));
    }

    public Dictionary<string, string> Environment(string? executableDirectory, IReadOnlyDictionary<string, string>? extra = null)
    {
        var path = "/usr/bin:/bin:/usr/sbin:/sbin";
        if (!string.IsNullOrEmpty(executableDirectory))
        {
            path = executableDirectory + ":" + path;
        }

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = path,
            ["HOME"] = Home,
            ["TMPDIR"] = Temp,
            ["LANG"] = "en_US.UTF-8",
            ["NO_COLOR"] = "1",
        };

        if (extra is not null)
        {
            foreach (var (name, value) in extra)
            {
                environment[name] = value;
            }
        }

        return environment;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Create(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, OwnerOnly);
        }

        return path;
    }
}
