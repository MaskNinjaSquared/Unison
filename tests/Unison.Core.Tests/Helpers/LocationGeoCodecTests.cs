using Unison.Core.Helpers;

namespace Unison.Core.Tests.Helpers;

public class LocationGeoCodecTests
{
    [Fact]
    public void Encode_round_trips_through_TryParse()
    {
        string encoded = LocationGeoCodec.Encode(48.8584, 2.2945);

        Assert.True(LocationGeoCodec.TryParse(encoded, out double lat, out double lng));
        Assert.Equal(48.8584, lat, 5);
        Assert.Equal(2.2945, lng, 5);
    }

    [Fact]
    public void Bing_maps_uri_centers_on_the_pin()
    {
        string uri = LocationGeoCodec.ToBingMapsUri(40.726966, -74.006076);

        Assert.StartsWith("bingmaps:?cp=40.726966~-74.006076", uri);
        Assert.Contains("&lvl=16", uri);
    }

    [Fact]
    public void Bing_maps_uri_can_name_the_point()
    {
        string uri = LocationGeoCodec.ToBingMapsUri(48.8584, 2.2945, "Eiffel Tower");

        Assert.Contains("collection=point.48.8584_2.2945_Eiffel_Tower", uri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-geo")]
    [InlineData("1")]
    public void TryParse_rejects_bad_media_urls(string? raw)
    {
        Assert.False(LocationGeoCodec.TryParse(raw, out _, out _));
    }
}
