using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Occcy.Games.Logging;

public static class Log {
    private static Sink? _sink;
    private static string? _filepath;
    private static int _exitHookInstalled;
    private static volatile Severity _filter =
#if DEBUG
        Severity.Verbose;
#else
        Severity.Info;
#endif
    private static bool _escapeMessages;

    /// <summary>
    /// Opens <paramref name="path"/> for logging. Existing content is kept and new entries
    /// are appended. Calling Init again closes the previous log first.
    /// </summary>
    public static void Init(string path, bool escapeMessages=false) {
        Shutdown();
        _filepath = path;
        _escapeMessages = escapeMessages;

        FileStream? stream = null;
        try {
            stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            var writer = new StreamWriter(stream, new UTF8Encoding(false)); // No BOM
            _sink = new Sink(writer);
            // Flush and close the file on normal process exit.
            if(Interlocked.Exchange(ref _exitHookInstalled, 1) == 0) {
                AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
            }
        }
        catch(Exception exc) {
            stream?.Dispose();
#if DEBUG
            throw new Exception("Failed to create LogWriter.", exc);
#else
            // do nothing. Logging is disabled if _sink is null.
            _ = exc;
#endif
        }
    }

    /// <remarks>
    /// Writes all queued entries, then closes the log file. Logging is disabled afterwards
    /// until <see cref="Init(string, bool)"/> is called again. Safe to call multiple times.
    /// </remarks>
    public static void Shutdown() {
        Sink? sink = Interlocked.Exchange(ref _sink, null);
        sink?.Close(TimeSpan.FromSeconds(2));
    }

    public static void WriteDebug(string message, string? category = null)
        => Write(Severity.Debug, message, category);
    public static void WriteVerbose(string message, string? category = null)
        => Write(Severity.Verbose, message, category);
    public static void WriteInfo(string message, string? category = null)
        => Write(Severity.Info, message, category);
    public static void WriteWarning(string message, string? category = null)
        => Write(Severity.Warning, message, category);
    public static void WriteError(string message, string? category = null)
        => Write(Severity.Error, message, category);

    public static void Write(Severity severity, string message, string? category = null) {
        Sink? sink = _sink; // local copy: Init/Shutdown may swap the field at any time
        if(sink == null || severity > _filter) return;
        try {
            string dts = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            string msg = (_escapeMessages ? GetEscapedString(message) : message) ?? "<NULL>";
            sink.TryEnqueue($"{dts};{severity};'{category ?? ""}';'{msg}'");
        }
        catch {
            // Logging must never throw into the caller.
        }
    }

    public static void Flush(TimeSpan? timeout = null) {
        _sink?.Flush(timeout ?? TimeSpan.FromSeconds(2));
    }

    public static Severity Filter { get => _filter; set => _filter = value; }
    public static string? Path { get => _filepath; }
    public static bool IsEnabled(Severity severity) => _sink != null && severity <= Filter;

    private static string? GetEscapedString(string? str) {
        if(str is null) return null;
        int l = str.Length;
        if(l == 0) return str;
        StringBuilder sb = new StringBuilder(l + 16);
        for(int i = 0; i < l; i++) {
            char c = str[i];
            sb.Append(c switch {
                '\'' => "\\'",
                '\\' => "\\\\",
                '\0' => "\\0",
                '\a' => "\\a",
                '\b' => "\\b",
                '\t' => "\\t",
                '\n' => "\\n",
                '\v' => "\\v",
                '\f' => "\\f",
                '\r' => "\\r",
                _ => char.IsControl(c) ? $"\\u{(int)c:X4}" : c
            });
        }
        return sb.ToString();
    }

    // Used for queued writing
    private sealed class Sink {
        // One open log file plus the queue and the single consumer task that writes to it.
        // Immutable once created, so Init/Shutdown can swap it atomically.
        private readonly Channel<object> _queue = Channel.CreateUnbounded<object>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        private readonly Task _pump;

        public Sink(TextWriter writer) {
            _pump = Task.Run(() => PumpAsync(writer));
        }

        public bool TryEnqueue(string line) => _queue.Writer.TryWrite(line);

        public void Flush(TimeSpan timeout) {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(!_queue.Writer.TryWrite(done)) return; // sink already closed or failed
            try { done.Task.Wait(timeout); } catch { /* ignore */ }
        }

        public void Close(TimeSpan timeout) {
            // Stops accepting entries, drains the queue and closes the file.
            _queue.Writer.TryComplete();
            try { _pump.Wait(timeout); } catch { }
        }

        private async Task PumpAsync(TextWriter writer) {
            try {
                ChannelReader<object> reader = _queue.Reader;
                while(await reader.WaitToReadAsync().ConfigureAwait(false)) {
                    while(reader.TryRead(out object? item)) {
                        if(item is string line) {
                            await writer.WriteLineAsync(line).ConfigureAwait(false);
                        }
                        else if(item is TaskCompletionSource flushRequest) {
                            await writer.FlushAsync().ConfigureAwait(false);
                            flushRequest.TrySetResult();
                        }
                    }
                    await writer.FlushAsync().ConfigureAwait(false); // once per batch
                }
            }
            catch {
                // IO failure (disk full, file locked, ...). Logging must never crash the app:
                // disable this sink and drop pending entries.
                _queue.Writer.TryComplete();
                Interlocked.CompareExchange(ref _sink, null, this);
            }
            finally {
                try { await writer.DisposeAsync().ConfigureAwait(false); } catch { }
            }
        }
    }
}