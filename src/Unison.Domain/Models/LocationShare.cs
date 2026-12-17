namespace Unison.Core.Models
{
    /// <summary>A map point to share as a WhatsApp location message.</summary>
    public sealed class LocationShare
    {
        public LocationShare(double latitude, double longitude, string name = null, string address = null)
        {
            Latitude = latitude;
            Longitude = longitude;
            Name = name ?? string.Empty;
            Address = address ?? string.Empty;
        }

        public double Latitude { get; }

        public double Longitude { get; }

        public string Name { get; }

        public string Address { get; }
    }
}
