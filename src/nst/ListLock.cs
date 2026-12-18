using System.Security.Cryptography;
using System.Text;

namespace Nst;

/// <summary>The one lock of a list file the owner reads and nst changes, his decision list and his reading list: a named mutex of the
/// machine, one per file, so of every nst process, a producer's, a consumer main's, a worker's or a test home's, only one reads,
/// changes and writes a list at a time, and none writes back an older reading over a line another just added.</summary>
/// <remarks>Order 244: at 21:5x an entry a consumer main's draft-request put up was lost while the producer ticked and settled another,
/// as each read the list and wrote it back whole. The change reads the file again once the lock is held, so nothing read before it
/// is written; the write goes to a temporary file in the same folder that then replaces the list, so no reader sees half a file. His
/// own edits in Obsidian take no lock: the gap they can fall into is only the time between that read and the write.</remarks>
public static class ListLock
{
    /// <summary>How long a change waits for the lock before it is refused and writes nothing.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>The mutex name of file's lock: Global\nst-list- and the first 12 bytes of the SHA-256 of its full path in upper case,
    /// so each way of writing the same path names the same lock.</summary>
    public static string Name(string file)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(file)).Replace('/', '\\').ToUpperInvariant();
        return @"Global\nst-list-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)), 0, 12).ToLowerInvariant();
    }

    /// <summary>Runs work, which reads file, changes it and writes it, while this process alone holds file's lock; refused with an
    /// InvalidOperationException, nothing run, when the lock is not free within wait, Wait when left out. The same thread may take
    /// it again inside work.</summary>
    public static T Hold<T>(string file, Func<T> work, TimeSpan? wait = null)
    {
        var limit = wait ?? Wait;
        using var one = new Mutex(false, Name(file));
        var held = false;
        try
        {
            // A holder that ended without letting go leaves the lock to the next one, which then holds it.
            try { held = one.WaitOne(limit); }
            catch (AbandonedMutexException) { held = true; }
            if (!held)
                throw new InvalidOperationException($"another nst has held the lock of {file} for over {limit.TotalSeconds:0} s, so nothing was written; call again");
            return work();
        }
        finally { if (held) one.ReleaseMutex(); }
    }

    /// <summary>Runs work while this process alone holds file's lock, as Hold of a result does.</summary>
    public static void Hold(string file, Action work, TimeSpan? wait = null) => Hold<object?>(file, () => { work(); return null; }, wait);

    /// <summary>Writes bytes over file whole: into a new temporary file beside it, flushed to disk, which then replaces file, so file
    /// is always either as it was or as written. A replace a reader such as Obsidian holds off for a moment is tried again for about a
    /// second; the temporary file never stays.</summary>
    public static void Replace(string file, byte[] bytes)
    {
        var full = Path.GetFullPath(file);
        var temp = Path.Combine(Path.GetDirectoryName(full)!, $".{Path.GetFileName(full)}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            for (var n = 0; ; n++)
            {
                try { File.Move(temp, full, overwrite: true); return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && n < 20) { Thread.Sleep(50); }
            }
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
