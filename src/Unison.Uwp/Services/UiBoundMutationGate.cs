using System;
using System.Threading.Tasks;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Uwp.Services
{
    /// <summary>
    /// Runs mutations of UI-bound collections on the attached UI dispatcher, or inline
    /// before one is attached (startup restore, tests).
    /// </summary>
    public sealed class UiBoundMutationGate : IBoundMutationGate
    {
        private readonly AttachedUiDispatcher _ui;

        public UiBoundMutationGate(AttachedUiDispatcher ui)
        {
            _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        }

        public async Task RunAsync(Action action)
        {
            if (action == null)
            {
                return;
            }

            if (_ui.Current != null)
            {
                await _ui.RunAsync(action).ConfigureAwait(false);
            }
            else
            {
                action();
            }
        }
    }
}
