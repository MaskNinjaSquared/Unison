using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;

namespace Unison.Core.Tests.Persistence
{
    internal sealed class RecordingRuntimeDiagnostics : IRuntimeDiagnostics
    {
        public ConcurrentQueue<string> Events { get; } = new ConcurrentQueue<string>();

        public bool IsVerboseLoggingEnabled => false;

        public void SetVerboseLogging(bool enabled, string source)
        {
        }

        public void Start()
        {
        }

        public void StartHealthSampling()
        {
        }

        public void Write(string category, string eventName, string details = null) => Events.Enqueue(eventName);

        public void RecordException(string category, string eventName, Exception exception, string details = null) =>
            Events.Enqueue(eventName);

        public string GetRecentText() => string.Empty;

        public RuntimeDiagnosticsSnapshot CaptureSnapshot() => null;

        public Task FlushAsync(string reason) => Task.CompletedTask;

        public Task<string> ExportReportAsync() => Task.FromResult(string.Empty);

        public Task<string> SaveReportToLocalFolderAsync() => Task.FromResult(string.Empty);

        public Task ClearAsync() => Task.CompletedTask;
    }
}
