using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Constants;
using Unison.Core.Contracts;
using Unison.Core.Helpers.Background;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Devices.Geolocation;
using Windows.Foundation.Metadata;

namespace Unison.Uwp.Services
{
    /// <summary>
    /// Unogram/tdlib keep-alive: ExtendedExecutionReason.LocationTracking + live
    /// Geolocator subscription (position ignored). Only runs when the user setting
    /// is enabled.
    /// </summary>
    public sealed class LocationKeepAliveService : ILocationKeepAliveService
    {
        private readonly ILocalSettings _localSettings;
        private readonly IRuntimeDiagnostics _diagnostics;
        private readonly object _gate = new object();

        private ExtendedExecutionSession _session;
        private Geolocator _geolocator;
        private bool _shuttingDown;

        public LocationKeepAliveService(
            ILocalSettings localSettings,
            IRuntimeDiagnostics diagnostics)
        {
            _localSettings = localSettings;
            _diagnostics = diagnostics;
        }

        public bool IsActive
        {
            get { lock (_gate) { return _session != null; } }
        }

        public async Task ApplyConfigAsync()
        {
            if (_shuttingDown)
            {
                return;
            }

            bool enabled = _localSettings.Get<bool>(LocalSettingsConstants.LocationKeepAliveEnabled);
            if (enabled)
            {
                if (!IsActive)
                {
                    await StartAsync().ConfigureAwait(true);
                }

                ForegroundAliveHeartbeat.Touch(_localSettings);
            }
            else
            {
                Stop();
            }
        }

        public async Task<bool> StartAsync()
        {
            if (_shuttingDown)
            {
                Journal("start-rejected", "reason=shutting-down");
                return false;
            }

            lock (_gate)
            {
                if (_session != null)
                {
                    return true;
                }
            }

            bool coarseAvailable = false;
            try
            {
                // Lightest configuration — network/cell, rare reports. Position unused.
                var geolocator = new Geolocator
                {
                    DesiredAccuracy = PositionAccuracy.Default,
                    DesiredAccuracyInMeters = 3000,
                    MovementThreshold = 1000,
                    ReportInterval = 600000
                };

                if (ApiInformation.IsMethodPresent(
                        "Windows.Devices.Geolocation.Geolocator",
                        "AllowFallbackToConsentlessPositions"))
                {
                    geolocator.AllowFallbackToConsentlessPositions();
                    coarseAvailable = true;
                }

                geolocator.PositionChanged += OnPositionChanged;
                geolocator.StatusChanged += OnGeolocatorStatusChanged;

                lock (_gate)
                {
                    _geolocator = geolocator;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[KeepAlive] geolocator setup failed: " + ex.Message);
                Journal("geolocator-setup-failed", "message=" + ex.Message);
                return false;
            }

            GeolocationAccessStatus access = GeolocationAccessStatus.Unspecified;
            try
            {
                access = await Geolocator.RequestAccessAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[KeepAlive] RequestAccessAsync failed: " + ex.Message);
                Journal("location-access-request-failed", "message=" + ex.Message);
            }

            if (access != GeolocationAccessStatus.Allowed)
            {
                Debug.WriteLine("[KeepAlive] location access " + access
                    + (coarseAvailable ? ", continuing with coarse" : ", giving up"));
                if (!coarseAvailable)
                {
                    StopGeolocator();
                    Journal(
                        "location-access-denied",
                        "access=" + access + ";coarse=False");
                    return false;
                }
            }

            var session = new ExtendedExecutionSession
            {
                Reason = ExtendedExecutionReason.LocationTracking,
                Description = "Unison keep-alive (location tracking justification)"
            };
            session.Revoked += OnSessionRevoked;

            try
            {
                var result = await session.RequestExtensionAsync();
                if (result == ExtendedExecutionResult.Allowed)
                {
                    lock (_gate)
                    {
                        _session = session;
                    }

                    Debug.WriteLine("[KeepAlive] ALLOWED (location tracking)");
                    Journal("allowed", "location-tracking");
                    return true;
                }

                Debug.WriteLine("[KeepAlive] DENIED");
                Journal("denied", null);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[KeepAlive] RequestExtensionAsync failed: " + ex.Message);
                Journal("request-failed", "message=" + ex.Message);
            }

            try
            {
                session.Revoked -= OnSessionRevoked;
                session.Dispose();
            }
            catch
            {
            }

            StopGeolocator();
            return false;
        }

        public void Stop()
        {
            ExtendedExecutionSession session;
            lock (_gate)
            {
                session = _session;
                _session = null;
            }

            if (session != null)
            {
                try
                {
                    session.Revoked -= OnSessionRevoked;
                    session.Dispose();
                }
                catch
                {
                }

                Debug.WriteLine("[KeepAlive] stopped");
            }

            StopGeolocator();
        }

        /// <summary>Called when the process is exiting and must not restart.</summary>
        public void Shutdown()
        {
            _shuttingDown = true;
            Stop();
        }

        private void StopGeolocator()
        {
            Geolocator geolocator;
            lock (_gate)
            {
                geolocator = _geolocator;
                _geolocator = null;
            }

            if (geolocator == null)
            {
                return;
            }

            try
            {
                geolocator.PositionChanged -= OnPositionChanged;
                geolocator.StatusChanged -= OnGeolocatorStatusChanged;
            }
            catch
            {
            }
        }

        private void OnPositionChanged(Geolocator sender, PositionChangedEventArgs args)
        {
            // Subscription justifies LocationTracking; also renews C2 process-alive stamp.
            ForegroundAliveHeartbeat.Touch(_localSettings);
        }

        private void OnGeolocatorStatusChanged(Geolocator sender, StatusChangedEventArgs args)
        {
            if (args.Status == PositionStatus.Disabled ||
                args.Status == PositionStatus.NotAvailable)
            {
                Debug.WriteLine("[KeepAlive] geolocator status " + args.Status);
            }
        }

        private async void OnSessionRevoked(object sender, ExtendedExecutionRevokedEventArgs args)
        {
            Debug.WriteLine("[KeepAlive] REVOKED " + args.Reason);
            // Disk flush before Stop: revoke often precedes Suspend/tombstone under lock.
            Journal("revoked", "reason=" + args.Reason);
            try
            {
                if (_diagnostics != null)
                {
                    await _diagnostics.FlushAsync("keepalive-revoked").ConfigureAwait(true);
                }
            }
            catch
            {
            }

            Stop();

            if (args.Reason == ExtendedExecutionRevokedReason.SystemPolicy
                && !_shuttingDown
                && _localSettings.Get<bool>(LocalSettingsConstants.LocationKeepAliveEnabled))
            {
                try
                {
                    Journal("retry-armed", "delayMinutes=1");
                    await Task.Delay(TimeSpan.FromMinutes(1));
                    if (!_shuttingDown
                        && !IsActive
                        && _localSettings.Get<bool>(LocalSettingsConstants.LocationKeepAliveEnabled))
                    {
                        Journal("retry-start", null);
                        await StartAsync();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[KeepAlive] retry failed: " + ex.Message);
                    Journal("retry-failed", "message=" + ex.Message);
                }
            }
        }

        private void Journal(string eventName, string details)
        {
            try
            {
                _diagnostics?.Write("keepalive", eventName, details);
            }
            catch
            {
            }
        }
    }
}
