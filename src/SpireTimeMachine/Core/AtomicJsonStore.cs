using System.Security.Cryptography;
using System.Text;

namespace SpireTimeMachine.Core;

/// <summary>Serializes updates off the game thread and retains the last readable replacement.</summary>
public sealed class AtomicJsonStore
{
    private readonly string _path;
    private readonly string _mutexName;
    private readonly Action<string> _validate;
    private readonly Action<string?> _reportWrite;
    private readonly Action<string>? _warn;
    private readonly bool _retryFailedUpdates;
    private readonly object _gate = new();
    private readonly List<Func<string?, string>> _updates = new();
    private TaskCompletionSource<bool>? _batch;
    private Task _worker = Task.CompletedTask;
    private bool _running;

    public AtomicJsonStore(string path, Action<string> validate, Action<string?> reportWrite, Action<string>? warn)
        : this(path, validate, reportWrite, warn, false) { }

    public AtomicJsonStore(string path, Action<string> validate, Action<string?> reportWrite, Action<string>? warn = null,
        bool retryFailedUpdates = false)
    {
        _path = Path.GetFullPath(path);
        string identity = OperatingSystem.IsWindows() ? _path.ToUpperInvariant() : _path;
        _mutexName = "SpireTimeMachine.Json." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _validate = validate;
        _reportWrite = reportWrite;
        _warn = warn;
        _retryFailedUpdates = retryFailedUpdates;
    }

    public Task WhenIdle { get { lock (_gate) return _worker; } }

    public string? Read() => ReadValid(_path) ?? ReadValid(_path + ".bak");

    public Task<bool> WriteAsync(string json) => UpdateAsync(_ => json);

    // Each update receives its predecessor's result under the cross-process writer lock.
    public Task<bool> UpdateAsync(Func<string?, string> update)
    {
        lock (_gate)
        {
            _updates.Add(update);
            _batch ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_running)
            {
                _running = true;
                _worker = Task.Run(Drain);
            }
            return _batch.Task;
        }
    }

    private void Drain()
    {
        while (true)
        {
            Func<string?, string>[] updates;
            TaskCompletionSource<bool> batch;
            lock (_gate)
            {
                if (_batch == null)
                {
                    _running = false;
                    return;
                }
                batch = _batch;
                _batch = null;
                updates = _updates.ToArray();
                _updates.Clear();
            }

            string? error = null;
            try { Commit(updates); }
            catch (Exception ex)
            {
                error = $"{Path.GetFileName(_path)}: {ex.Message}";
                // Keep unsaved profile edits in order. A new edit triggers the next attempt.
                if (_retryFailedUpdates && ex is IOException or UnauthorizedAccessException)
                    lock (_gate) _updates.InsertRange(0, updates);
            }
            try { _reportWrite(error); }
            catch (Exception ex) { Warn($"Failed to report storage status: {ex.Message}"); }
            finally { batch.SetResult(error == null); }
        }
    }

    private void Commit(Func<string?, string>[] updates)
    {
        using var mutex = new Mutex(false, _mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5))) throw new IOException("Another writer is busy.");
        }
        catch (AbandonedMutexException) { /* An interrupted writer left its temporary file. */ }
        string temporary = _path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string? primary = ReadValid(_path, writing: true);
            string? json = primary ?? ReadValid(_path + ".bak", writing: true);
            foreach (var update in updates) json = update(json);
            _validate(json!);
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(Encoding.UTF8.GetBytes(json!));
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(_path))
            {
                // Preserve a good backup when recovering from a corrupt primary.
                File.Replace(temporary, _path, primary == null ? null : _path + ".bak");
            }
            else File.Move(temporary, _path);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private void Warn(string message)
    {
        try { _warn?.Invoke(message); }
        catch { /* The engine's log sink can already be gone during ProcessExit. */ }
    }

    private string? ReadValid(string path, bool writing = false)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            string json = reader.ReadToEnd();
            _validate(json);
            return json;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (!writing || ex is not (IOException or UnauthorizedAccessException))
        {
            Warn($"Could not read {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }
}
