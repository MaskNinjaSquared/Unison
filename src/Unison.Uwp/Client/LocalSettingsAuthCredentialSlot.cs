using Windows.Storage;
using Unison.WhatsAppClient.Abstractions;

namespace Unison.Uwp.Client
{
    /// <summary>Credentials in LocalSettings container <c>WhatsAppAuth</c>, key <c>auth_state</c>.</summary>
    public sealed class LocalSettingsAuthCredentialSlot : IAuthCredentialSlot
    {
        private const string AUTH_STATE_KEY = "auth_state";
        private const string CONTAINER_NAME = "WhatsAppAuth";

        private readonly ApplicationDataContainer _container;

        public LocalSettingsAuthCredentialSlot()
        {
            _container = ApplicationData.Current.LocalSettings
                .CreateContainer(CONTAINER_NAME, ApplicationDataCreateDisposition.Always);
        }

        public bool HasValue => _container.Values.ContainsKey(AUTH_STATE_KEY);

        public string Read()
        {
            return _container.Values.ContainsKey(AUTH_STATE_KEY)
                ? _container.Values[AUTH_STATE_KEY] as string
                : null;
        }

        public void Write(string value)
        {
            _container.Values[AUTH_STATE_KEY] = value;
        }

        public void Clear()
        {
            if (_container.Values.ContainsKey(AUTH_STATE_KEY))
            {
                _container.Values.Remove(AUTH_STATE_KEY);
            }
        }
    }
}
