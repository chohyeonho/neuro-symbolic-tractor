namespace Nst;

/// <summary>Keeps the owner's decision list his to answer: an entry leaves it only by his own tick, so an agent session that is not
/// the producer, a consumer, a consumer main or a worker, never ticks, unticks, settles or withdraws there; it only puts entries up,
/// with decide, ask or draft-request.</summary>
/// <remarks>nst agent sets the role variable for its own process, so every process under it, each nst action the harness runs, the
/// Claude Code engine and any shell or nst.exe that starts beneath them, inherits it; an in-process worker's actions get the worker
/// role through Acting. A copy, such as a test home's, and any other list given work for every role, as before.</remarks>
public static class OwnHand
{
    /// <summary>The variable that names the role of the nst agent session a process runs under.</summary>
    public const string RoleVariable = "NST_AGENT_ROLE";

    /// <summary>The roles that may not change his list.</summary>
    static readonly string[] Agents = [AgentPanes.ConsumerTab, AgentPanes.ConsumerMainRole, AgentPanes.WorkerRole];

    /// <summary>The role the actions run in this flow of work get instead of the session's, as an in-process worker's do.</summary>
    public static readonly AsyncLocal<string?> Acting = new();

    /// <summary>The role of the agent session this process runs under, or null when none does, as for the owner's own call.</summary>
    public static string? Role() => Environment.GetEnvironmentVariable(RoleVariable) is { Length: > 0 } role ? role : null;

    /// <summary>Whether role is one that may not change his list.</summary>
    public static bool Guarded(string? role) => role is not null && Agents.Contains(role);

    /// <summary>Gives this process, and every process it starts, the role of the agent session it runs, unless it already runs under
    /// a session of a guarded role, so a session started beneath a consumer stays held as one.</summary>
    public static void Take(string role)
    {
        if (role.Length == 0 || Guarded(Role())) return;
        Environment.SetEnvironmentVariable(RoleVariable, role);
    }

    /// <summary>The role variable's value for an nst action this flow of work starts, or null to leave it as inherited.</summary>
    public static string? ForChild() => Acting.Value is { } acting && !Guarded(Role()) ? acting : null;

    /// <summary>His own decision list: the one his machine file names under his own home, read past any test home, so a list given
    /// by its full path is known as his even in a test home.</summary>
    public static string OwnList()
    {
        var named = Settings.Value("MachineFile");
        var file = named.StartsWith('~') ? Path.GetFullPath(Path.Combine(Settings.OwnHome, named.TrimStart('~', '/', '\\'))) : Path.GetFullPath(named);
        var machine = Settings.Machine(file);
        var home = machine.TryGetValue(MachineSetup.HomeKey, out var folder) && folder.Count == 1
            ? folder[0].StartsWith('~') ? Path.Combine(Settings.OwnHome, folder[0].TrimStart('~', '/', '\\')) : folder[0]
            : Environment.CurrentDirectory;
        return Path.GetFullPath(Path.Combine(home, Settings.Value("HomeWiki"), Settings.Value("DecisionList")));
    }

    /// <summary>Whether list, a full path, is his own decision list.</summary>
    public static bool His(string list)
    {
        if (Same(list, OwnList())) return true;
        return Environment.GetEnvironmentVariable(Settings.TestHomeVariable) is not { Length: > 0 } && Same(list, Recall.DecisionList());
    }

    /// <summary>The one line action refuses with when this session's role may not change list and list is his own, else null.</summary>
    public static string? Refusal(string action, string list)
    {
        var role = Role();
        if (!Guarded(role) || !His(list)) return null;
        return $"nst: {action} refused, nothing was changed: this session is a {role} agent ({RoleVariable}={role}), and {list} is 현호님's own decision list, where an entry leaves only by his own tick; a consumer only puts entries up there, with decide, ask or draft-request";
    }

    /// <summary>The one line a say or a wait of this session writes instead of settling his ticks in list, when its role may not
    /// change list and list is his own, else null.</summary>
    public static string? Left(string list)
    {
        var role = Role();
        if (!Guarded(role) || !His(list)) return null;
        return $"nst: his ticks in {list} were left for the producer's say or wait to settle, since this session is a {role} agent ({RoleVariable}={role}) and an entry leaves his list only by his own tick";
    }

    /// <summary>What the help of tick, untick, settle, settle-ticked and withdraw says of who may change his list.</summary>
    public const string Help = "; called from a consumer, consumer main or worker session, or anything such a session starts, such as nst.exe through a shell, it refuses on his own list, the machine file's, given or not, and changes nothing, since an entry leaves his list only by his own tick and a consumer only puts entries up there with decide, ask or draft-request; a test home's copy or any other list given works for every role, and the producer's and his own calls work on his list";

    static bool Same(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
}
