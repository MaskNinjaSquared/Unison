using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Unison.Core.Contracts;
using Unison.Core.Models;
using Windows.Devices.Geolocation;

namespace Unison.Uwp.Services
{
    /// <summary>WinRT <see cref="Geolocator"/> → <see cref="LocationShare"/> (current position).</summary>
    public sealed class LocationPickerService : ILocationPicker
    {
        private const string CurrentLocationName = "Current location";
        private static readonly TimeSpan MaximumPositionAge = TimeSpan.FromMinutes(1);
        private static readonly TimeSpan PositionTimeout = TimeSpan.FromSeconds(15);

        public async Task<LocationShare> PickAsync()
        {
            try
            {
                GeolocationAccessStatus access = await Geolocator.RequestAccessAsync();
                if (access != GeolocationAccessStatus.Allowed)
                {
                    return null;
                }

                var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.High };
                Geoposition position = await locator.GetGeopositionAsync(MaximumPositionAge, PositionTimeout);
                Geopoint geopoint = position?.Coordinate?.Point;
                if (geopoint == null)
                {
                    return null;
                }

                BasicGeoposition point = geopoint.Position;
                return new LocationShare(point.Latitude, point.Longitude, CurrentLocationName, string.Empty);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[LocationPicker] Pick failed: " + ex.Message);
                return null;
            }
        }
    }
}
