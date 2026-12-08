using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Nst;

/// <summary>The handoff's limits: the longest task, the orders out with consumers at once, the tries to hand one order, and a consumer's time for its result.</summary>
public sealed record HandoffLimits(int TaskMax, int ConsumerMax, int HandTries, int ResultMs);

/// <summary>Where an order got to; Done and Failed end it.</summary>
public enum OrderState { Queued, Handing, Handed, Done, Failed }

/// <summary>One order in the journal: its id, folder, task and state, and how far the handoff got with it.</summary>
public sealed record OrderRecord(long Id, string Folder, string Task, OrderState State)
{
    /// <summary>How many tries to hand the order were made.</summary>
    public int Tries { get; init; }

    /// <summary>The consumer transcript position read so far.</summary>
    public long Mark { get; init; }

    /// <summary>When the task reached the consumer; the result time runs from here.</summary>
    public DateTimeOffset? HandedAt { get; init; }

    /// <summary>The result of a Done order.</summary>
    public string? Result { get; init; }

    /// <summary>Why a Failed order failed, or why the last try was spent.</summary>
    public string? Reason { get; init; }

    /// <summary>Whether its waits line was printed.</summary>
    public bool Waited { get; init; }

    /// <summary>Whether its handed line was printed.</summary>
    public bool Announced { get; init; }

    /// <summary>Whether its end line was printed.</summary>
    public bool Reported { get; init; }
}

/// <summary>One checked work order: the folder a consumer works in, and its task.</summary>
public sealed class WorkOrder
{
    WorkOrder(string folder, string task) => (Folder, Task) = (folder, task);

    /// <summary>The folder's full path, without a trailing separator.</summary>
    public string Folder { get; }

    public string Task { get; }

    /// <summary>The order nst order makes of its two arguments; one it cannot take is refused with an InvalidOperationException naming why.</summary>
    public static WorkOrder Parse(string folder, string task, int taskMax)
    {
        var full = Refusal(folder) is { } why ? throw new InvalidOperationException(why) : FullFolder(folder);
        task = task.Replace("\r\n", "\n", StringComparison.Ordinal);
        for (var i = 0; i < task.Length; i++)
        {
            var c = task[i];
            if (char.IsControl(c) && c is not '\t' and not '\n')
                throw new InvalidOperationException($"the task holds the control character U+{(int)c:X4}; nothing was journaled");
            if (char.IsHighSurrogate(c) && i + 1 < task.Length && char.IsLowSurrogate(task[i + 1])) { i++; continue; }
            if (char.IsSurrogate(c))
                throw new InvalidOperationException($"the task holds the lone surrogate U+{(int)c:X4}, which is not valid Unicode; nothing was journaled");
        }
        if (string.IsNullOrWhiteSpace(task)) throw new InvalidOperationException("the task is blank; nothing was journaled");
        if (task.Length > taskMax)
            throw new InvalidOperationException($"the task is {task.Length} UTF-16 code units, over the limit of {taskMax}; nothing was journaled");
        return new(full, task);
    }

    /// <summary>Why folder cannot be an order's folder, or null when it can.</summary>
    static string? Refusal(string folder)
    {
        if (folder.Any(char.IsControl))
            return $"the folder {string.Concat(folder.Select(c => char.IsControl(c) ? $"U+{(int)c:X4}" : c.ToString()))} holds a control character; nothing was journaled";
        if (!Path.IsPathFullyQualified(folder)) return $"the folder {folder} is not a full path, such as C:\\work\\repo; nothing was journaled";
        var full = FullFolder(folder);
        if (Directory.Exists(full)) return null;
        return File.Exists(full)
            ? $"the folder {folder} is a file, not a folder; nothing was journaled"
            : $"the folder {folder} does not exist; nothing was journaled";
    }

    static string FullFolder(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
}

/// <summary>The JSON file holding every order and its state, replaced whole on each change.</summary>
/// <remarks>Every read and change holds a named mutex derived from the file's full path, so processes never interleave.</remarks>
public sealed class OrderJournal
{
    static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    readonly string file;

    readonly string lockName;

    public OrderJournal(string file)
    {
        this.file = Path.GetFullPath(file);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(this.file.ToUpperInvariant()));
        lockName = @"Global\nst-orders-" + Convert.ToHexString(hash, 0, 16);
    }

    /// <summary>Every order in the journal, in id order.</summary>
    public IReadOnlyList<OrderRecord> Records() => Locked(Read);

    /// <summary>Journals order as Queued under the next id, even while another process adds one; returns its record.</summary>
    public OrderRecord Add(WorkOrder order) => Locked(() =>
    {
        var records = Read();
        var record = new OrderRecord(records.Count == 0 ? 1 : records[^1].Id + 1, order.Folder, order.Task, OrderState.Queued);
        Write(records.Append(record));
        return record;
    });

    /// <summary>Replaces the record with record's id.</summary>
    public void Put(OrderRecord record) => Locked(() =>
    {
        Write(Read().Where(r => r.Id != record.Id).Append(record).OrderBy(r => r.Id));
        return true;
    });

    T Locked<T>(Func<T> act)
    {
        using var one = new Mutex(false, lockName);
        try { one.WaitOne(); }
        catch (AbandonedMutexException) { }
        try { return act(); }
        finally { one.ReleaseMutex(); }
    }

    List<OrderRecord> Read()
    {
        if (!File.Exists(file)) return [];
        try
        {
            string text;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Utf8))
                text = reader.ReadToEnd();
            if ((Settings.Json(text) as JsonObject)?["orders"] is not JsonArray orders)
                throw new InvalidOperationException("it holds no orders list");
            return orders.Select(Record).OrderBy(r => r.Id).ToList();
        }
        catch (FileNotFoundException) { return []; }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            throw new InvalidOperationException($"order journal {file} cannot be read: {e.Message}", e);
        }
    }

    /// <summary>Replaces the file with records, written beside it and moved over it, so a crash leaves the old file or the new one.</summary>
    void Write(IEnumerable<OrderRecord> records)
    {
        var text = Reply.Text(new JsonObject { ["orders"] = new JsonArray(records.Select(Node).ToArray()) });
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var next = $"{file}.{Guid.NewGuid():N}.partial";
        try
        {
            using (var stream = new FileStream(next, FileMode.CreateNew, FileAccess.Write))
            {
                stream.Write(Utf8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            File.Move(next, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Delete(next);
            throw new InvalidOperationException($"order journal {file} cannot be written: {e.Message}", e);
        }
    }

    static JsonNode Node(OrderRecord r)
    {
        var node = new JsonObject
        {
            ["id"] = r.Id, ["folder"] = r.Folder, ["task"] = r.Task, ["state"] = r.State.ToString(), ["tries"] = r.Tries, ["mark"] = r.Mark,
            ["waited"] = r.Waited, ["announced"] = r.Announced, ["reported"] = r.Reported,
        };
        if (r.HandedAt is { } at) node["handedAt"] = at.ToString("O", CultureInfo.InvariantCulture);
        if (r.Result is not null) node["result"] = r.Result;
        if (r.Reason is not null) node["reason"] = r.Reason;
        return node;
    }

    static OrderRecord Record(JsonNode? node)
    {
        var o = node as JsonObject ?? throw new InvalidOperationException("an order is not an object");
        T Field<T>(string key) => o[key] is JsonValue v && v.TryGetValue<T>(out var value)
            ? value : throw new InvalidOperationException($"an order has no {typeof(T).Name} {key}");
        T? Optional<T>(string key) where T : class => o[key] is null ? null : Field<T>(key);
        var state = Field<string>("state");
        if (!Enum.TryParse<OrderState>(state, out var parsed) || !Enum.IsDefined(parsed) || parsed.ToString() != state)
            throw new InvalidOperationException($"an order has the unknown state {state}");
        var at = Optional<string>("handedAt");
        return new(Field<long>("id"), Field<string>("folder"), Field<string>("task"), parsed)
        {
            Tries = Field<int>("tries"),
            Mark = Field<long>("mark"),
            HandedAt = at is null ? null : DateTimeOffset.ParseExact(at, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            Result = Optional<string>("result"),
            Reason = Optional<string>("reason"),
            Waited = Field<bool>("waited"),
            Announced = Field<bool>("announced"),
            Reported = Field<bool>("reported"),
        };
    }
}

/// <summary>A consumer agent as the handoff reaches it, through the same calls as the producer's.</summary>
public interface IConsumerLink : IProducerLink;

/// <summary>The agents' session as the handoff sees it; any call throws SessionGone once the session is gone.</summary>
public interface IConsumerTabs
{
    /// <summary>Opens a tab labeled label in folder whose consumer agent runs behind the guard.</summary>
    /// <remarks>An InvalidOperationException means no tab opened, and none is left open.</remarks>
    IConsumerLink Open(string folder, string label);

    /// <summary>The consumer agent of the open tab labeled label, or null when no such tab is open.</summary>
    IConsumerLink? Find(string label);

    /// <summary>Closes the tab labeled label; a tab that is not open is no failure.</summary>
    void Close(string label);
}

/// <summary>The handoff: hands each journaled order to a consumer tab and prints, in the chat pane, that it was handed and how it ended.</summary>
public sealed class Handoff
{
    public Handoff(IChatPane pane, IConsumerTabs tabs, OrderJournal journal, HandoffLimits limits, TimeProvider clock) => throw new NotImplementedException();

    /// <summary>Null on Windows; elsewhere, why the handoff does not run.</summary>
    public static string? Unsupported() => OperatingSystem.IsWindows() ? null : "the handoff runs on Windows only";

    /// <summary>Moves every open order, in id order, as far as it can go now, printing its lines.</summary>
    /// <remarks>Returns false once no order is open, or when it stopped because the pane closed or the session is gone; it never throws for either.</remarks>
    public bool Step() => throw new NotImplementedException();
}
