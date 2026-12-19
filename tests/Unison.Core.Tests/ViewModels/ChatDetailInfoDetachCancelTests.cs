using System.Reflection;
using Unison.Core.Contracts.WhatsApp;
using Unison.Core.Models;
using Unison.Core.ViewModels;

namespace Unison.Core.Tests.ViewModels
{
    /// <summary>
    /// Closing chat info must cancel the media/link SQLite reads still in flight.
    /// </summary>
    public sealed class ChatDetailInfoDetachCancelTests
    {
        [Fact]
        public async Task Detach_cancels_the_media_index_load()
        {
            var messages = WaitingIndexMessages.Create();
            var vm = new ChatDetailInfoViewModel(
                new ChatItem { JID = "5511999990001@s.whatsapp.net", Kind = ChatKind.Direct },
                isGroup: false,
                shortcutService: null,
                chatStore: null,
                dispatcher: null,
                strings: null,
                messages: messages.Service);

            vm.EnsureMediaIndex();
            await messages.Started.WaitAsync(TimeSpan.FromSeconds(2));

            vm.Detach();

            Task finished = await Task.WhenAny(messages.Finished, Task.Delay(800));
            Assert.Same(messages.Finished, finished);
            Assert.True(messages.SawCancel);
        }

        private class WaitingIndexMessages : DispatchProxy
        {
            private readonly TaskCompletionSource<bool> _started =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource<bool> _finished =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task Started => _started.Task;
            public Task Finished => _finished.Task;
            public bool SawCancel { get; private set; }

            public IMessageService Service => (IMessageService)(object)this;

            public static WaitingIndexMessages Create()
            {
                IMessageService proxy = DispatchProxy.Create<IMessageService, WaitingIndexMessages>();
                return (WaitingIndexMessages)(object)proxy;
            }

            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            {
                string? name = targetMethod?.Name;
                if (name != null &&
                    (name.StartsWith("add_", StringComparison.Ordinal) ||
                     name.StartsWith("remove_", StringComparison.Ordinal)))
                {
                    return null;
                }

                if (name == nameof(IMessageService.LoadChatMediaIndexAsync))
                {
                    CancellationToken token = args != null && args.Length > 2 && args[2] is CancellationToken ct
                        ? ct
                        : CancellationToken.None;
                    return WaitForCancel(token);
                }

                if (name == nameof(IMessageService.LoadChatLinkIndexAsync))
                {
                    return Task.FromResult(new List<ChatMessage>());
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
                    if (result == typeof(List<ChatMessage>))
                    {
                        value = new List<ChatMessage>();
                    }

                    return typeof(Task)
                        .GetMethod(nameof(Task.FromResult))!
                        .MakeGenericMethod(result)
                        .Invoke(null, new[] { value });
                }

                if (returnType == typeof(bool))
                {
                    return false;
                }

                return returnType.IsValueType ? Activator.CreateInstance(returnType) : null;
            }

            private async Task<List<ChatMessage>> WaitForCancel(CancellationToken cancellationToken)
            {
                _started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return new List<ChatMessage>();
                }
                catch (OperationCanceledException)
                {
                    SawCancel = true;
                    throw;
                }
                finally
                {
                    _finished.TrySetResult(true);
                }
            }
        }
    }
}
