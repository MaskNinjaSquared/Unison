using System.Reflection;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Unison.Core.State;
using Unison.WhatsAppClient.Chats;

namespace Unison.Core.Tests.Helpers
{
    /// <summary>
    /// Leaving the list must stop the in-flight preview walk. Otherwise ARM Low
    /// keeps reading history_message after the screen is gone.
    /// </summary>
    public sealed class ChatPreviewReconcilerCancelTests
    {
        [Fact]
        public async Task Cancel_stops_the_walk_before_the_remaining_chats_are_read()
        {
            var store = CountingHistoryStore.Create();
            var aliases = new JidAliasTable();
            var chats = new ChatStateStore(new CountingDispatcher());
            var reconciler = new ChatPreviewReconciler(
                store.Store,
                aliases,
                chats,
                new ChatRowIndex(() => chats.Chats, aliases.PeekCanonicalJid),
                new CountingDispatcher(),
                new FallbackStrings());

            string[] jids = Enumerable.Range(0, 6)
                .Select(i => "55119999" + i.ToString("D5") + "@s.whatsapp.net")
                .ToArray();

            using var cts = new CancellationTokenSource();
            store.OnRead = () =>
            {
                if (store.Reads == 2)
                {
                    cts.Cancel();
                }
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => reconciler.ReconcileAsync(jids, "list-full", cts.Token));

            Assert.True(store.Reads < jids.Length, "reads=" + store.Reads);
            Assert.True(store.InterruptCount > 0);
        }

        private sealed class FallbackStrings : IStringResources
        {
            public string Get(string key, string? fallback = null) => fallback ?? key;
        }

        private class CountingHistoryStore : DispatchProxy
        {
            public int Reads { get; private set; }

            public int InterruptCount { get; private set; }

            public Action? OnRead { get; set; }

            public IHistoryMessageStore Store => (IHistoryMessageStore)(object)this;

            public static CountingHistoryStore Create()
            {
                IHistoryMessageStore proxy =
                    DispatchProxy.Create<IHistoryMessageStore, CountingHistoryStore>();
                return (CountingHistoryStore)(object)proxy;
            }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                string? name = targetMethod?.Name;
                if (name == nameof(IHistoryMessageStore.GetForChatKeysAsync))
                {
                    Reads++;
                    OnRead?.Invoke();
                    return Task.FromResult<IReadOnlyList<HistoryMessage>>(Array.Empty<HistoryMessage>());
                }

                if (name == nameof(IHistoryMessageStore.InterruptOpenReads))
                {
                    InterruptCount++;
                    return null;
                }

                Type? returnType = targetMethod?.ReturnType;
                if (returnType == null || returnType == typeof(void))
                {
                    return null;
                }

                if (returnType == typeof(Task))
                {
                    return Task.CompletedTask;
                }

                if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(Task<>))
                {
                    Type result = returnType.GetGenericArguments()[0];
                    object? value = result.IsValueType ? Activator.CreateInstance(result) : null;
                    return typeof(Task)
                        .GetMethod(nameof(Task.FromResult))!
                        .MakeGenericMethod(result)
                        .Invoke(null, new[] { value });
                }

                return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
            }
        }
    }
}
