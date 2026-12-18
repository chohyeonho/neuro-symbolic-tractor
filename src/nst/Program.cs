// install starts the nst it built as a probe, which loads what recall loads once its exe is moved away, and does nothing else.
if (Environment.GetEnvironmentVariable(Nst.NstInstall.ProbeVariable) is not null) return Nst.NstInstall.Probe(Console.In, Console.Out);
// An install run by the installed nst could not delete that nst, so each start deletes what an earlier one left.
Nst.NstInstall.Sweep(Environment.ProcessPath);
// skim-deploy starts nst detached as the run of one record, which goes on past the call that started it.
if (Environment.GetEnvironmentVariable(Nst.SkimDeployRun.Variable) is { Length: > 0 } skimRun) return Nst.SkimDeploy.Background(skimRun);
// web-ask starts nst detached as the waiter of one answer file, which tells the session that asked once the answer is written.
if (args.Length > 0 && args[0] == Nst.WebAsk.WaitFlag) return Nst.WebAsk.Background(args);
// An Orca review round's batch runs nst with the finish flag once its reviewer ended, which starts nst detached as its clean-up.
if (args.Length > 0 && args[0] is Nst.PrActions.FinishFlag or Nst.PrActions.CleanFlag) return Nst.PrActions.Background(args);
// A pipe gets nst's text as UTF-8, as the agents and programs that read it decode it, so Korean survives a console code page
// that cannot hold it.
var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
if (Console.IsErrorRedirected) Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
// A console reads and writes UTF-8 too, whatever the machine's code page (949 on his) or a shell profile set: the console's code
// pages turn to UTF-8 before nst takes its writer, so every command writes and reads Korean as Korean, and turn back when nst ends,
// so the shell that ran it goes on as it was. A writer taken before the turn kept the old code page and wrote its bytes into a
// UTF-8 console, which showed every Korean character as a replacement mark.
var (inCode, outCode) = (ConsoleCode(() => Console.InputEncoding), ConsoleCode(() => Console.OutputEncoding));
SetCode(() => Console.InputEncoding = utf8);
SetCode(() => Console.OutputEncoding = utf8);
try
{
    var output = Console.IsOutputRedirected ? new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true } : Console.Out;
    return Nst.Actions.Run(args, output);
}
finally
{
    if (inCode is not null) SetCode(() => Console.InputEncoding = inCode);
    if (outCode is not null) SetCode(() => Console.OutputEncoding = outCode);
}

// A process with no console has no code page to read or set, and goes on with its pipes.
static System.Text.Encoding? ConsoleCode(Func<System.Text.Encoding> read)
{
    try { return read(); } catch (IOException) { return null; }
}

static void SetCode(Action set)
{
    try { set(); } catch (IOException) { }
}
