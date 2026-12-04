using Nst;

// One row per action: its name, what it does, and what runs it. Usage is printed from the same rows.
(string Name, string Help, Func<string[], int> Run)[] actions =
[
    ("herdr-install", "install the pinned Herdr release, refusing bytes whose SHA-256 is not the pinned one", _ => Herdr.Install(Console.Out)),
    ("herdr-session", "open a Herdr session, print what its pane shows, and close it", _ => Herdr.Probe(Console.Out)),
];

var action = actions.FirstOrDefault(a => args.Length == 1 && a.Name == args[0]);
if (action.Run is not null) return action.Run(args[1..]);
Console.WriteLine("usage:");
foreach (var a in actions) Console.WriteLine($"  nst {a.Name,-14}{a.Help}");
return 1;
