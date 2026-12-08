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
    public static WorkOrder Parse(string folder, string task, int taskMax) => throw new NotImplementedException();
}

/// <summary>The JSON file holding every order and its state, replaced whole on each change.</summary>
public sealed class OrderJournal
{
    public OrderJournal(string file) => throw new NotImplementedException();

    /// <summary>Every order in the journal, in id order.</summary>
    public IReadOnlyList<OrderRecord> Records() => throw new NotImplementedException();

    /// <summary>Journals order as Queued under the next id, even while another process adds one; returns its record.</summary>
    public OrderRecord Add(WorkOrder order) => throw new NotImplementedException();

    /// <summary>Replaces the record with record's id.</summary>
    public void Put(OrderRecord record) => throw new NotImplementedException();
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
    public static string? Unsupported() => throw new NotImplementedException();

    /// <summary>Moves every open order, in id order, as far as it can go now, printing its lines.</summary>
    /// <remarks>Returns false once no order is open, or when it stopped because the pane closed or the session is gone; it never throws for either.</remarks>
    public bool Step() => throw new NotImplementedException();
}
