using Cloudie.Core.Netease;
using Cloudie.Core.Netease.Models;

namespace Cloudie.Core.Tests;

public class ModelsTests
{
    [Fact]
    public void Track_decodes_the_v3_shape()
    {
        const string json = """
            {"id":185811,"name":"青花瓷","ar":[{"id":6452,"name":"周杰伦"}],"al":{"id":18886,"name":"我很忙","picUrl":"https://p1.music.126.net/x.jpg"},
             "dt":238000,"alia":["Blue and White Porcelain"],"fee":1,"mv":0,"no":4,"noCopyrightRcmd":{"type":1},"privilege":{"id":185811,"st":-200,"pl":0,"fee":0}}
            """;
        var track = NeteaseClient.Decode<Track>(json);
        Assert.Equal(185811, track.Id);
        Assert.Equal("周杰伦", track.ArtistNames);
        Assert.Equal("我很忙", track.Album.Name);
        Assert.Equal(238000, track.DurationMs);
        Assert.Equal("Blue and White Porcelain", track.Subtitle);
        Assert.True(track.NoCopyright);
        Assert.False(track.IsCloud);
        Assert.True(track.EmbeddedPrivilege!.IsGray);
        Assert.Equal(TrackPlayability.NoCopyright, track.GetPlayability(track.EmbeddedPrivilege, isLoggedIn: true, vipType: 0));
    }

    [Fact]
    public void Track_decodes_the_legacy_shape_and_playability_rules()
    {
        const string json = """{"id":1,"name":"Song","artists":[{"id":2,"name":"Artist"}],"album":{"id":3,"name":"Album"},"duration":1000,"fee":1}""";
        var track = NeteaseClient.Decode<Track>(json);
        Assert.Equal("Artist", track.ArtistNames);
        Assert.Equal(1000, track.DurationMs);
        Assert.Equal(TrackPlayability.VipOnly, track.GetPlayability(null, isLoggedIn: true, vipType: 0));
        Assert.Equal(TrackPlayability.Playable, track.GetPlayability(null, isLoggedIn: true, vipType: 11));
        Assert.Equal(TrackPlayability.Playable, track.GetPlayability(new TrackPrivilege { Pl = 320000 }, false, 0));
        Assert.Equal(TrackPlayability.Delisted, track.GetPlayability(new TrackPrivilege { Fee = 0, St = -200 }, true, 0));
    }

    [Fact]
    public void Playlist_summary_reads_either_cover_field()
    {
        var a = NeteaseClient.Decode<PlaylistSummary>("""{"id":1,"name":"A","picUrl":"p","playcount":5,"specialType":5}""");
        var b = NeteaseClient.Decode<PlaylistSummary>("""{"id":2,"name":"B","coverImgUrl":"c","playCount":7}""");
        Assert.Equal("p", a.CoverUrl);
        Assert.Equal(5, a.Plays);
        Assert.True(a.IsFavorites);
        Assert.Equal("c", b.CoverUrl);
        Assert.Equal(7, b.Plays);
    }

    [Fact]
    public void Counts_sent_as_floats_strings_or_booleans_still_decode()
    {
        // personalized/playlist really answers with "playCount": 1.2345678E7; a strict long reader rejected the whole page.
        var response = NeteaseClient.Decode<PersonalizedPlaylistsResponse>("""
            {"code":200,"result":[{"id":1,"name":"A","playCount":1.2345678E7,"trackCount":"42"},{"id":"2","name":"B","playCount":null,"trackCount":7.9}]}
            """);
        Assert.Equal(12345678, response.Result[0].Plays);
        Assert.Equal(42, response.Result[0].TrackCount);
        Assert.Equal(2, response.Result[1].Id);
        Assert.Equal(0, response.Result[1].Plays);
        Assert.Equal(7, response.Result[1].TrackCount);
        var privilege = NeteaseClient.Decode<TrackPrivilege>("""{"id":1,"fee":true,"pl":"","st":-200}""");
        Assert.Equal(1, privilege.Fee);
        Assert.Equal(0, privilege.Pl);
        Assert.Equal(-200, privilege.St);
        Assert.Throws<System.Text.Json.JsonException>(() => NeteaseClient.Decode<TrackPrivilege>("""{"id":[1]}"""));
        // Writing with the same options still produces plain numbers.
        Assert.Equal("""{"id":5,"name":"","picUrl":null}""",
            System.Text.Json.JsonSerializer.Serialize(new AlbumRef { Id = 5 }, NeteaseClient.ResponseOptions));
    }

    [Fact]
    public void Song_url_and_qr_states_decode()
    {
        var url = NeteaseClient.Decode<SongUrlResponse>("""{"code":200,"data":[{"id":5,"url":null,"br":0,"size":0,"code":-110,"freeTrialInfo":{"start":30,"end":60}}]}""").Data.Single();
        Assert.Null(url.Url);
        Assert.True(url.IsTrial);
        var qr = System.Text.Json.JsonSerializer.Deserialize<QrCheckResponse>("""{"code":802,"message":"待确认"}""", NeteaseClient.ResponseOptions)!;
        Assert.Equal(QrLoginState.Scanned, qr.State);
    }

    [Fact]
    public void List_items_name_themselves_for_ui_automation()
    {
        // A list row or a card is read out by its item's ToString; the default would be the class name.
        var track = NeteaseClient.Decode<Track>("""{"id":1,"name":"布拉格广场","ar":[{"id":2,"name":"蔡依林"},{"id":3,"name":"周杰伦"}]}""");
        Assert.Equal("布拉格广场 - 蔡依林 / 周杰伦", track.ToString());
        Assert.Equal("无名曲", NeteaseClient.Decode<Track>("""{"id":1,"name":"无名曲"}""").ToString());
        Assert.Equal("自传 - 五月天", NeteaseClient.Decode<AlbumSummary>("""{"id":1,"name":"自传","artist":{"id":2,"name":"五月天"}}""").ToString());
        Assert.Equal("华语经典", new PlaylistSummary { Name = "华语经典" }.ToString());
        Assert.Equal("五月天", new ArtistSummary { Name = "五月天" }.ToString());
        Assert.Equal("飙升榜", new ToplistItem { Name = "飙升榜" }.ToString());
    }

    [Fact]
    public void An_album_is_credited_to_its_artists_list_or_else_to_its_single_artist()
    {
        var both = NeteaseClient.Decode<AlbumSummary>(
            """{"id":1,"name":"合辑","artist":{"id":2,"name":"群星"},"artists":[{"id":3,"name":"张学友"},{"id":4,"name":"陈慧娴"}]}""");
        Assert.Equal([3L, 4L], both.Credits.Select(static a => a.Id));

        var single = NeteaseClient.Decode<AlbumSummary>("""{"id":1,"name":"专辑","artist":{"id":2,"name":"五月天"},"artists":[]}""");
        Assert.Equal("五月天", single.Credits.Single().Name);

        Assert.Empty(NeteaseClient.Decode<AlbumSummary>("""{"id":1,"name":"无名"}""").Credits);
    }

    [Fact]
    public void Audio_quality_levels_map_both_ways()
    {
        Assert.Equal("lossless", AudioQuality.Lossless.ToLevel());
        Assert.Equal(AudioQuality.HiRes, AudioQualityExtensions.FromLevel("hires"));
        Assert.True(AudioQuality.HiRes.IsLossless());
        Assert.False(AudioQuality.ExHigh.IsLossless());
    }
}
