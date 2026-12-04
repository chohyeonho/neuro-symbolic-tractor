using Nst;

// One row per action: its name, what it does, and what runs it. Usage is printed from the same rows.
(string Name, string Help, Func<string[], int> Run)[] actions =
[
    ("session", "[arguments]  start this machine's session program in bypass mode behind nst guard", Launch.Run),
    ("guard", "the PreToolUse hook: reads the call on stdin and refuses destructive ones", _ => Guard.Run(Console.In, Console.Out)),
];

var action = actions.FirstOrDefault(a => args.Length > 0 && a.Name == args[0]);
if (action.Run is not null) return action.Run(args[1..]);
Console.WriteLine("usage:");
foreach (var a in actions) Console.WriteLine($"  nst {a.Name,-7}{a.Help}");
return 1;
