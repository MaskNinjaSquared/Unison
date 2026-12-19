// =============================================================================
// WinRtNetworkAccess
//
// UWP adapter for INetworkAccess. Keeps NetworkInformation out of ConnectionFacade
// so the façade can move to Unison.WhatsAppClient without WinRT.
// =============================================================================
using System;
using System.Diagnostics;
using Unison.Core.Contracts;
using Windows.Networking.Connectivity;

namespace Unison.Uwp.Services.Network
{
    public sealed class WinRtNetworkAccess : INetworkAccess
    {
        private readonly object _gate = new object();
        private bool _lastOnline;

        public WinRtNetworkAccess()
        {
            _lastOnline = ProbeOnline();
            NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
        }

        public event EventHandler InternetBecameAvailable;

        public bool HasInternetAccess => ProbeOnline();

        private void OnNetworkStatusChanged(object sender)
        {
            bool online = ProbeOnline();
            bool becameAvailable;
            lock (_gate)
            {
                becameAvailable = online && !_lastOnline;
                _lastOnline = online;
            }

            if (!becameAvailable)
            {
                return;
            }

            EventHandler handler = InternetBecameAvailable;
            if (handler == null)
            {
                return;
            }

            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WinRtNetworkAccess] InternetBecameAvailable handler failed: " + ex.Message);
            }
        }

        private static bool ProbeOnline()
        {
            try
            {
                ConnectionProfile profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile == null)
                {
                    return false;
                }

                NetworkConnectivityLevel level = profile.GetNetworkConnectivityLevel();
                return level == NetworkConnectivityLevel.InternetAccess ||
                       level == NetworkConnectivityLevel.ConstrainedInternetAccess;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[WinRtNetworkAccess] HasInternetAccess failed: " + ex.Message);
                // Prefer "assume online" so a probe failure does not block reconnect / pairing.
                return true;
            }
        }
    }
}
