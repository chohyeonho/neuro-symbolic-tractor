// An install run by the installed nst could not delete that nst, so each start deletes what an earlier one left.
Nst.NstInstall.Sweep(Environment.ProcessPath);
// A pipe gets nst's text as UTF-8, as the agents and programs that read it decode it, so Korean survives a console code page
// that cannot hold it; a console window still gets it as the console shows text.
var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
if (Console.IsErrorRedirected) Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
var output = Console.IsOutputRedirected ? new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true } : Console.Out;
return Nst.Actions.Run(args, output);
