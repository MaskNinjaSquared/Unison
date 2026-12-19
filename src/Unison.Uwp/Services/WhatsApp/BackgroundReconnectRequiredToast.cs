using Unison.Background;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Uwp.Services.WhatsApp
{
    /// <summary><see cref="IReconnectRequiredToast"/> over the background toast presenter.</summary>
    internal sealed class BackgroundReconnectRequiredToast : IReconnectRequiredToast
    {
        public bool TryClear(out string error) =>
            BackgroundToastPresenter.ClearReconnectRequired(out error);
    }
}
