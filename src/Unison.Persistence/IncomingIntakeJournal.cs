// =============================================================================
// IncomingIntakeJournal
//
// Append-only JSON-lines file beside the pending-incoming journal. Appends are
// batched on a short timer; removals rewrite the file under the same lock.
// Lines carry the writing process's session so a new process can tell the
// records it must replay from the ones it is still handing on.
// =============================================================================
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Unison.Core.Contracts;
using Unison.Core.Models;

namespace Unison.Persistence
{
    public sealed class IncomingIntakeJournal : IIncomingIntakeJournal
    {
        private const string FileName = "incoming_intake.jsonl";
        private static readonly TimeSpan FlushDelay = TimeSpan.FromMilliseconds(150);
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly Func<Task<string>> _resolveDirectory;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly string _session = Guid.NewGuid().ToString("N");
        private readonly ConcurrentQueue<IncomingIntakeRecord> _pending =
            new ConcurrentQueue<IncomingIntakeRecord>();
        private readonly SemaphoreSlim _fileLock = new SemaphoreSlim(1, 1);
        private readonly object _timerLock = new object();
        private Timer _timer;
        private long _lastSequence;

        /// <param name="resolveDirectory">Account folder the file lives in.</param>
        public IncomingIntakeJournal(Func<Task<string>> resolveDirectory, IRuntimeDiagnostics diagnostics)
        {
            _resolveDirectory = resolveDirectory ?? throw new ArgumentNullException(nameof(resolveDirectory));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public long LastSequence => Interlocked.Read(ref _lastSequence);

        public long Append(IncomingIntakeRecord record)
        {
            if (record == null)
            {
                throw new ArgumentNullException(nameof(record));
            }

            record.Session = _session;
            record.Sequence = Interlocked.Increment(ref _lastSequence);
            _pending.Enqueue(record);
            ScheduleFlush();
            return record.Sequence;
        }

        public async Task FlushAsync()
        {
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await AppendPendingUnderLockAsync().ConfigureAwait(false);
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public async Task<List<IncomingIntakeRecord>> LoadPreviousAsync()
        {
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var byMessage = new Dictionary<string, IncomingIntakeRecord>(StringComparer.Ordinal);
                foreach (IncomingIntakeRecord record in await ReadAllUnderLockAsync().ConfigureAwait(false))
                {
                    if (!IsOwn(record) && !string.IsNullOrEmpty(record.MessageId))
                    {
                        byMessage[record.MessageId] = record;
                    }
                }

                return byMessage.Values.ToList();
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public Task RemoveHandedOffAsync(long sequence) =>
            RewriteAsync(
                record => !(IsOwn(record) && record.Sequence <= sequence),
                "incoming-intake-handed-off",
                "through=" + sequence);

        public Task RemovePreviousAsync() =>
            RewriteAsync(IsOwn, "incoming-intake-previous-removed", null);

        private bool IsOwn(IncomingIntakeRecord record) =>
            string.Equals(record.Session, _session, StringComparison.Ordinal);

        private async Task RewriteAsync(
            Func<IncomingIntakeRecord, bool> keep,
            string diagnosticsEvent,
            string detail)
        {
            await _fileLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await AppendPendingUnderLockAsync().ConfigureAwait(false);
                List<IncomingIntakeRecord> all = await ReadAllUnderLockAsync().ConfigureAwait(false);
                List<IncomingIntakeRecord> kept = all.Where(keep).ToList();
                if (kept.Count == all.Count)
                {
                    return;
                }

                string path = await GetPathAsync().ConfigureAwait(false);
                if (kept.Count == 0)
                {
                    File.Delete(path);
                }
                else
                {
                    // The kept lines are the only copy of messages not yet handed on, so the
                    // main file is never truncated in place.
                    string temp = path + ".tmp";
                    await WriteAsync(temp, FileMode.Create, Serialize(kept)).ConfigureAwait(false);
                    File.Copy(temp, path, overwrite: true);
                    File.Delete(temp);
                }

                _diagnostics.Write(
                    "messages",
                    diagnosticsEvent,
                    "removed=" + (all.Count - kept.Count) + "; kept=" + kept.Count +
                    (detail == null ? string.Empty : "; " + detail));
            }
            finally
            {
                _fileLock.Release();
            }
        }

        private void ScheduleFlush()
        {
            lock (_timerLock)
            {
                if (_timer != null)
                {
                    return;
                }

                _timer = new Timer(
                    _ => _ = FlushFromTimerAsync(),
                    null,
                    (int)FlushDelay.TotalMilliseconds,
                    Timeout.Infinite);
            }
        }

        private async Task FlushFromTimerAsync()
        {
            try
            {
                await FlushAsync().ConfigureAwait(false);
            }
            catch
            {
                // AppendPendingUnderLockAsync already requeued and recorded the failure.
            }
        }

        private async Task AppendPendingUnderLockAsync()
        {
            lock (_timerLock)
            {
                _timer?.Dispose();
                _timer = null;
            }

            var batch = new List<IncomingIntakeRecord>();
            IncomingIntakeRecord record;
            while (_pending.TryDequeue(out record))
            {
                batch.Add(record);
            }

            if (batch.Count == 0)
            {
                return;
            }

            try
            {
                string path = await GetPathAsync().ConfigureAwait(false);
                await WriteAsync(path, FileMode.Append, Serialize(batch)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                foreach (IncomingIntakeRecord item in batch)
                {
                    _pending.Enqueue(item);
                }

                ScheduleFlush();
                _diagnostics.RecordException(
                    "messages",
                    "incoming-intake-append-failed",
                    ex,
                    "count=" + batch.Count);
                throw;
            }
        }

        private async Task<List<IncomingIntakeRecord>> ReadAllUnderLockAsync()
        {
            var records = new List<IncomingIntakeRecord>();
            string path = await GetPathAsync().ConfigureAwait(false);
            if (!File.Exists(path))
            {
                return records;
            }

            string text;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true))
            using (var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true))
            {
                text = await reader.ReadToEndAsync().ConfigureAwait(false);
            }

            foreach (string line in text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    IncomingIntakeRecord record = JsonConvert.DeserializeObject<IncomingIntakeRecord>(line);
                    if (record != null)
                    {
                        records.Add(record);
                    }
                }
                catch
                {
                    // A kill mid-append leaves a partial last line.
                }
            }

            return records;
        }

        private async Task<string> GetPathAsync()
        {
            string directory = await _resolveDirectory().ConfigureAwait(false);
            return Path.Combine(directory, FileName);
        }

        private static string Serialize(IEnumerable<IncomingIntakeRecord> records)
        {
            var builder = new StringBuilder();
            foreach (IncomingIntakeRecord record in records)
            {
                builder.Append(JsonConvert.SerializeObject(record, Formatting.None));
                builder.Append('\n');
            }

            return builder.ToString();
        }

        private static async Task WriteAsync(string path, FileMode mode, string text)
        {
            byte[] bytes = Utf8NoBom.GetBytes(text);
            using (var stream = new FileStream(path, mode, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }
    }
}
