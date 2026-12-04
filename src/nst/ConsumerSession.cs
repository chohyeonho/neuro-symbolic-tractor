using System.Text.Json.Nodes;

namespace Nst;

/// <summary>Where a consumer works: a Herdr session the harness opens, with this machine's session program running in its pane.</summary>
public sealed class ConsumerSession(Herdr herdr)
{
    /// <summary>Opens a Herdr session in cwd and starts program in its pane; the session stays open for the consumer.</summary>
    public Herdr.Session Start(string program, string cwd)
    {
        var session = herdr.Open(cwd);
        try { herdr.Run(session, program); }
        catch { herdr.Close(session); throw; }
        return session;
    }

    [NstAction("consumer", "open a Herdr session here with this machine's SessionProgram running in it, and print the session as JSON")]
    public static int Launch(TextWriter output)
    {
        if (!Settings.Machine().TryGetValue("SessionProgram", out var program) || program.Count == 0)
        {
            output.WriteLine($"nst needs SessionProgram in this machine's file ({Settings.Value("MachineFile")}).");
            return 1;
        }
        try
        {
            var session = new ConsumerSession(Herdr.Pinned()).Start(string.Join(' ', program), Environment.CurrentDirectory);
            output.WriteLine(new JsonObject { ["session"] = session.Name, ["pane"] = session.Pane }.ToJsonString());
            return 0;
        }
        catch (InvalidOperationException e)
        {
            output.WriteLine(e.Message);
            return 1;
        }
    }
}
