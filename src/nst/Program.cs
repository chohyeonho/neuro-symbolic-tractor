// An install run by the installed nst could not delete that nst, so each start deletes what an earlier one left.
Nst.NstInstall.Sweep(Environment.ProcessPath);
return Nst.Actions.Run(args, Console.Out);
