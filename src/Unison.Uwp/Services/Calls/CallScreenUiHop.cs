// =============================================================================
// CallScreenUiHop
//
// CallScreenViewModel.Apply must raise PropertyChanged on the same dispatcher
// as the hosted LegacyCallView. A secondary ApplicationView registers COM
// binding handlers on its own thread; invoking them from the main view throws
// "Unable to cast COM object … PropertyChangedEventHandler".
// =============================================================================
using System;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Windows.UI.Core;

namespace Unison.Uwp.Services.Calls
{
    internal sealed class CallScreenUiHop : IDispatcher
    {
        private readonly IDispatcher _main;
        private CoreDispatcher _host;

        public CallScreenUiHop(IDispatcher main)
        {
            _main = main ?? throw new ArgumentNullException(nameof(main));
        }

        public void UseMain() => _host = null;

        public void UseHost(CoreDispatcher dispatcher) =>
            _host = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));

        public Task RunAsync(
            Action action,
            [CallerMemberName] string caller = null,
            [CallerFilePath] string callerFile = null)
        {
            if (action == null)
            {
                return Task.CompletedTask;
            }

            CoreDispatcher host = _host;
            if (host == null)
            {
                return _main.RunAsync(action, caller, callerFile);
            }

            if (host.HasThreadAccess)
            {
                action();
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource<bool>();
            _ = host.RunAsync(CoreDispatcherPriority.Normal, () =>
            {
                try
                {
                    action();
                    tcs.TrySetResult(true);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return tcs.Task;
        }
    }
}
