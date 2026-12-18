namespace Nst;

/// <summary>The one place the form of a document the owner reads and chooses from is laid down: the template of a report
/// (under an output/reports folder) and of an explanation document (under an output/explanations folder, a PR body).</summary>
/// <remarks>The form is given at the writing step, as a file to fill, since a principle in the prompt was not kept: an order
/// that names such a document gets its template beside its result document and a line naming it, draft-request lays the
/// explanation template at a missing body path, and document-form lays either at a path for whoever writes one with no order.</remarks>
public static class DocumentForm
{
    /// <summary>What every hint of a template starts with, so a hint left in a document is found.</summary>
    public const string Hint = "<!-- 틀:";

    /// <summary>What the hint in a template's hidden layer starts with.</summary>
    public const string HiddenHint = "%% 틀:";

    /// <summary>The report template: on top what he must know or choose, then one block per branch with the same cells in the
    /// same order, the sources and limits gathered in one last section, then the ## 문제 section report-check asks for.</summary>
    public static readonly string Report = """
        # <!-- 틀: 제목. 현호님이 찾을 말로 적고 날짜와 번호는 넣지 않습니다 -->

        > <!-- 틀: 현호님이 알아야 할 것 또는 고를 것을 한 문장으로. 이 줄이 안 읽은 문서 목록에 요지로 올라갑니다 -->

        - `키` **갈래 이름**: <!-- 틀: 이 갈래를 고르면 무엇이 되는지 한 줄. 키는 nst option-key가 주는 네 글자입니다 -->
        - `키` **갈래 이름**: <!-- 틀: 한 줄 뜻 -->
        - `키` **갈래 이름**: <!-- 틀: 한 줄 뜻. 갈래 수만큼 줄을 두고, 고를 것이 없는 보고서면 알아야 할 것을 세 줄 안팎으로 적습니다 -->

        ## `키` 갈래 이름

        - **무엇이 보이고 느껴지나**: <!-- 틀: 이 갈래를 고르면 현호님 눈과 손에 무엇이 달라지는지. 링크는 칸마다 하나까지 -->
        - **우리 일에서는**: <!-- 틀: 그것이 우리 일에 무슨 뜻인지. 칸 이름은 저장소의 말로 바꿉니다. 게임이면 '우리 놀이에서는' -->
        - **품**: <!-- 틀: 드는 시간과 손 -->
        - **근거 한 줄**: <!-- 틀: 가장 센 근거 하나. 링크는 하나까지 -->

        <!-- 틀: 갈래마다 위 묶음을 같은 칸, 같은 차례로 되풀이합니다 -->

        ## 출처와 한계

        <!-- 틀: 출처, 확인하지 못한 것, 어림인 것을 여기 한 곳에만 모읍니다. 본문 칸에는 '확인하지 않았다' 같은 말을 적지 않습니다 -->

        ## 문제

        (가) 왜

        1. <!-- 틀: 이 보고서를 읽고 답할 수 있는 물음 -->

        (나) 무엇을

        2. <!-- 틀: 물음 -->

        > [!question]- 답
        > 1. <!-- 틀: 1번 물음의 답 -->
        > 2. <!-- 틀: 2번 물음의 답 -->

        %% 답의 근거: 답마다 어디에서 왔는지 적습니다 %%
        %% 틀: 코드 이름, 커밋, 가지 이름, 주문 번호, 답 파일 이름, 일한 과정은 본문에 쓰지 않고 이 숨은 줄들에 적습니다. 길이는 화면 두세 쪽, 8KB 안팎입니다. 다 채우면 틀 안내를 모두 지웁니다 %%

        """.ReplaceLineEndings("\n");

    /// <summary>The explanation template, which is also a PR body: on top what he opens now and what he then sees, then the
    /// three sections draft-request checks, 확인 being what he opens and sees, with work not done yet as its one last line.</summary>
    public static readonly string Explanation = """
        > <!-- 틀: 지금 무엇을 열면 무엇이 보이는지 한두 문장으로. 예: 게임을 켜고 1층 퍼즐에 들어가면 귀 달린 공 모양 고양이가 나온다 -->

        ## 무엇을
        <!-- 틀: 달라진 것을 현호님이 보거나 쓰는 것으로 한 줄에 하나씩 적습니다. 화면, 손맛, 쓰는 차례 -->

        ## 왜
        <!-- 틀: 왜 바꾸는지 두세 문장으로. 현호님 말에서 나온 일이면 그 말을 적습니다 -->

        ## 확인
        <!-- 틀: 현호님이 지금 무엇을 열고 무엇을 하면 무엇이 보이는지 차례대로 적습니다. 아직 안 한 일은 맨 끝에 '아직: ...' 한 줄로만 적습니다 -->

        %% 틀: 코드 이름, 파일 경로, 커밋, 가지 이름, 주문 번호, 시험 이름과 개수는 본문에 쓰지 않고 이 숨은 줄에 적습니다. 길이는 한 화면입니다. 다 채우면 틀 안내를 모두 지웁니다 %%

        """.ReplaceLineEndings("\n");

    /// <summary>Whether path is an explanation document: a file inside a folder explanations directly under a folder output, at any depth.</summary>
    public static bool IsExplanation(string path)
    {
        var parts = Path.GetFullPath(path).Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 2 < parts.Length; i++)
            if (parts[i].Equals("output", StringComparison.OrdinalIgnoreCase) && parts[i + 1].Equals("explanations", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>The line of an order's task that says it writes a report, and the one that says it writes an explanation document.</summary>
    public const string ReportLine = "Report: ";
    public const string ExplanationLine = "Explanation: ";

    /// <summary>What an order that names a report is told, in place of the whole form in words: the template carries the form.</summary>
    public static readonly string ReportOrdered = ReportLine + "write the report by filling the template nst wrote for it, named below as Report template: what he must know or choose in its top lines, each option labelled with its key from nst option-key, every cell in its place, and code names, commits, branches, order numbers and how the work went only in its %% hidden lines; " + HashNumbers.Rule + ". tell first has a reader who knows neither the work nor the order rewrite it once (the stranger's read), then refuses it until report-check passes.";

    /// <summary>What an order that names an explanation document is told.</summary>
    public const string ExplanationOrdered = ExplanationLine + "write the explanation document by filling the template nst wrote for it, named below as Explanation template, the one draft-request lays at a missing body path: on top what he opens now and what he then sees, and code names only in its %% hidden line; draft-request first has the stranger's read rewrite it once.";

    /// <summary>Whether an order's text names an explanation document: a path under an output/explanations/ folder, or the words 설명 문서.</summary>
    public static bool NamesExplanation(string text) =>
        text.Replace('\\', '/').Contains("output/explanations", StringComparison.OrdinalIgnoreCase) || text.Contains("설명 문서", StringComparison.Ordinal);

    /// <summary>Whether task holds a line that starts with start.</summary>
    static bool Holds(string task, string start) =>
        task.ReplaceLineEndings("\n").Split('\n').Any(l => l.StartsWith(start, StringComparison.Ordinal));

    /// <summary>The template file of an order whose result document is document: beside it, under the order's id.</summary>
    static string Beside(string document, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(document);
        const string end = "_result";
        var id = stem.EndsWith(end, StringComparison.Ordinal) ? stem[..^end.Length] : stem;
        return Path.Combine(Path.GetDirectoryName(document) ?? "", id + "_" + name);
    }

    /// <summary>Where the report template of the order with result document document lies.</summary>
    public static string ReportAt(string document) => Beside(document, "report_form.md");

    /// <summary>Where the explanation template of the order with result document document lies.</summary>
    public static string ExplanationAt(string document) => Beside(document, "explanation_form.md");

    /// <summary>The lines that name task's templates to its consumer, each starting on a new line; empty when task orders no
    /// report and no explanation document.</summary>
    public static string Told(string task, string document)
    {
        var told = "";
        if (Holds(task, ReportLine)) told += $"\nReport template: {ReportAt(document)}. nst wrote it for this order: copy it to the report's path with copy, then fill it there and take out each 틀 hint as you fill it.";
        if (Holds(task, ExplanationLine)) told += $"\nExplanation template: {ExplanationAt(document)}. nst wrote it for this order: copy it to the document's path with copy, then fill it there and take out each 틀 hint as you fill it.";
        return told;
    }

    /// <summary>Writes the templates task orders beside document, each only when it is not there yet, and returns the files it wrote.</summary>
    public static IReadOnlyList<string> Lay(string task, string document)
    {
        var laid = new List<string>();
        foreach (var (ordered, file, text) in new[] { (Holds(task, ReportLine), ReportAt(document), Report), (Holds(task, ExplanationLine), ExplanationAt(document), Explanation) })
        {
            if (!ordered || File.Exists(file)) continue;
            if (Path.GetDirectoryName(file) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllText(file, text, new System.Text.UTF8Encoding(false));
            laid.Add(file);
        }
        return laid;
    }

    [NstAction("document-form", "lay the template of a document the owner reads at file, a full path that is not there yet, for whoever writes one with no order that laid it: under an output/reports folder the report template (on top what he must know or choose, about three lines, each option by its nst option-key key; one block per branch with the same cells in the same order, 무엇이 보이고 느껴지나, 우리 일에서는, 품 and 근거 한 줄; 출처와 한계 gathered in one last section; then ## 문제 as report-check asks), under an output/explanations folder the explanation template draft-request lays (on top what he opens now and what he then sees, then ## 무엇을, ## 왜 and ## 확인); code names, commits, branches and order numbers go only in its %% hidden lines; fill it there and take out each 틀 hint; any other path, or a file that exists, is refused in one line", 2)]
    public static int Run(TextWriter output, string file)
    {
        if (file.Trim().Length == 0 || !Path.IsPathFullyQualified(file.Trim())) { output.WriteLine($"nst: file is \"{ChatWindow.Line(file)}\": give the document's full path"); return 1; }
        var path = Path.GetFullPath(file.Trim());
        var text = ReportShape.IsReport(path) ? Report : IsExplanation(path) ? Explanation : null;
        if (text is null) { output.WriteLine($"nst: {path} is neither under an output/reports folder nor under an output/explanations folder, so it has no template"); return 1; }
        if (File.Exists(path)) { output.WriteLine($"nst: {path} is there already; nothing was written"); return 1; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { output.WriteLine("nst: " + ChatWindow.Line(e.Message)); return 1; }
        output.WriteLine($"nst wrote the {(ReportShape.IsReport(path) ? "report" : "explanation")} template to {path}: fill it there and take out each 틀 hint");
        return 0;
    }
}
