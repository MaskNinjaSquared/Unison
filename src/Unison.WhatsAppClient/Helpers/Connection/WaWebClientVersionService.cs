// =============================================================================
// WaWebClientVersionService
//
// Reads/writes LocalSettings WaWebClientVersion ("a,b,c") and refreshes from
// Baileys src/Defaults/baileys-version.json. SocketConfig.Version is applied by
// the connection factory from ResolveForConnect — fetch never blocks connect.
// =============================================================================
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Helpers.Connection;

namespace Unison.WhatsAppClient.Helpers
{
    public sealed class WaWebClientVersionService : IWaWebClientVersionService
    {
        public const string BaileysVersionUrl =
            "https://raw.githubusercontent.com/WhiskeySockets/Baileys/master/src/Defaults/baileys-version.json";

        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8)
        };

        private readonly ILocalSettings _settings;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly SemaphoreSlim _refreshGate = new SemaphoreSlim(1, 1);

        public WaWebClientVersionService(
            ILocalSettings settings,
            IRuntimeDiagnostics diagnostics)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        }

        public int[] ResolveForConnect()
        {
            // Pinned to the embedded version. 2.3000.1057620564 (fetched from Baileys) makes the
            // server answer the prekey fetch (encrypt get) with 400, so 1:1 sends fail. A value
            // an earlier build cached is reset so installs that already bumped recover.
            string raw = _settings.Get<string>(LocalSettingsConstants.WaWebClientVersion);
            int[] version = (int[])WaWebClientVersion.Default.Clone();
            string formatted = WaWebClientVersion.Format(version);
            if (!WaWebClientVersion.TryParse(raw, out int[] cached) ||
                !WaWebClientVersion.Equals(cached, version))
            {
                _settings.Set(LocalSettingsConstants.WaWebClientVersion, formatted);
                _diagnostics.Write(
                    "connection",
                    "wa-web-version-seeded",
                    "version=" + formatted + "; source=embedded-default; previous=" + (raw ?? ""));
            }

            return version;
        }

        public async Task RefreshFromRemoteAsync(
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (!await _refreshGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            try
            {
                string json = await Http.GetStringAsync(BaileysVersionUrl).ConfigureAwait(false);
                if (!WaWebClientVersion.TryParseBaileysJson(json, out int[] remote))
                {
                    _diagnostics.Write(
                        "connection",
                        "wa-web-version-fetch-parse-failed",
                        "url=" + BaileysVersionUrl);
                    return;
                }

                string previousRaw = _settings.Get<string>(LocalSettingsConstants.WaWebClientVersion);
                int[] current = WaWebClientVersion.Resolve(previousRaw);
                string remoteFormatted = WaWebClientVersion.Format(remote);
                if (WaWebClientVersion.Equals(current, remote))
                {
                    _diagnostics.Write(
                        "connection",
                        "wa-web-version-unchanged",
                        "version=" + remoteFormatted);
                    return;
                }

                _settings.Set(LocalSettingsConstants.WaWebClientVersion, remoteFormatted);
                _diagnostics.Write(
                    "connection",
                    "wa-web-version-bumped",
                    "from=" + WaWebClientVersion.Format(current) +
                    "; to=" + remoteFormatted);
            }
            catch (Exception ex)
            {
                _diagnostics.Write(
                    "connection",
                    "wa-web-version-fetch-failed",
                    "error=" + (ex.Message ?? ex.GetType().Name));
            }
            finally
            {
                _refreshGate.Release();
            }
        }
    }
}
