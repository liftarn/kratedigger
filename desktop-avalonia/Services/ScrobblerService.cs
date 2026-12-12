using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AetherAudio.Models;

namespace AetherAudio.Services;

public sealed class ScrobblerService
{
    private const string LastFmEndpoint = "https://ws.audioscrobbler.com/2.0/";
    private const string LibreFmEndpoint = "https://libre.fm/2.0/";
    private const string ListenBrainzSubmitUrl = "https://api.listenbrainz.org/1/submit-listens";

    private readonly DatabaseService _db;
    private readonly HttpClient _http;

    public ScrobblerService(DatabaseService db)
    {
        _db = db;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AetherAudio/1.0");
    }

    private static string SignParams(IDictionary<string, string> parameters, string apiSecret)
    {
        var sb = new StringBuilder();
        foreach (var kv in parameters
            .Where(k => k.Key != "format" && k.Key != "callback")
            .OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            sb.Append(kv.Key).Append(kv.Value);
        }
        sb.Append(apiSecret);
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task SendNowPlayingAsync(TrackItem track)
    {
        foreach (var provider in _db.GetProviders().Where(p => p.Enabled))
        {
            if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
            {
                if (string.IsNullOrWhiteSpace(provider.UserToken)) continue;
                var payload = new
                {
                    listen_type = "playing_now",
                    payload = new[]
                    {
                        new
                        {
                            track_metadata = new
                            {
                                artist_name = track.Artist,
                                track_name = track.Title,
                                release_name = track.Album,
                                additional_info = new
                                {
                                    duration_ms = (int)(track.DurationSeconds * 1000),
                                    media_player = "Kratedigger"
                                }
                            }
                        }
                    }
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, ListenBrainzSubmitUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Token", provider.UserToken);
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                try { await _http.SendAsync(req); } catch { /* Non-fatal */ }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(provider.ApiKey) ||
                    string.IsNullOrWhiteSpace(provider.ApiSecret) ||
                    string.IsNullOrWhiteSpace(provider.SessionKey))
                {
                    continue;
                }
                var form = new Dictionary<string, string>
                {
                    ["method"] = "track.updateNowPlaying",
                    ["artist"] = track.Artist,
                    ["track"] = track.Title,
                    ["album"] = track.Album,
                    ["duration"] = ((int)Math.Round(track.DurationSeconds)).ToString(),
                    ["api_key"] = provider.ApiKey,
                    ["sk"] = provider.SessionKey
                };
                form["api_sig"] = SignParams(form, provider.ApiSecret);
                form["format"] = "json";

                var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
                try { await _http.PostAsync(endpoint, new FormUrlEncodedContent(form)); } catch { /* Non-fatal */ }
            }
        }
    }

    public async Task ScrobbleTrackAsync(TrackItem track)
    {
        var listenedUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var provider in _db.GetProviders().Where(p => p.Enabled))
        {
            var queueId = _db.EnqueueScrobble(new ScrobbleQueueEntry
            {
                Provider = provider.Kind,
                TrackId = track.Id,
                Artist = track.Artist,
                Title = track.Title,
                Album = track.Album,
                DurationSeconds = (int)Math.Round(track.DurationSeconds),
                ListenedAtUnix = listenedUnix
            });

            try
            {
                if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
                {
                    var payload = new
                    {
                        listen_type = "single",
                        payload = new[]
                        {
                            new
                            {
                                listened_at = listenedUnix,
                                track_metadata = new
                                {
                                    artist_name = track.Artist,
                                    track_name = track.Title,
                                    release_name = track.Album,
                                    additional_info = new
                                    {
                                        duration_ms = (int)(track.DurationSeconds * 1000),
                                        media_player = "Kratedigger"
                                    }
                                }
                            }
                        }
                    };
                    using var req = new HttpRequestMessage(HttpMethod.Post, ListenBrainzSubmitUrl);
                    req.Headers.Authorization = new AuthenticationHeaderValue("Token", provider.UserToken);
                    req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                    var res = await _http.SendAsync(req);
                    _db.UpdateScrobbleStatus(queueId, res.IsSuccessStatusCode ? "sent" : "failed",
                        res.IsSuccessStatusCode ? null : $"HTTP {(int)res.StatusCode}");
                }
                else
                {
                    var form = new Dictionary<string, string>
                    {
                        ["method"] = "track.scrobble",
                        ["artist"] = track.Artist,
                        ["track"] = track.Title,
                        ["album"] = track.Album,
                        ["timestamp"] = listenedUnix.ToString(),
                        ["duration"] = ((int)Math.Round(track.DurationSeconds)).ToString(),
                        ["api_key"] = provider.ApiKey,
                        ["sk"] = provider.SessionKey
                    };
                    form["api_sig"] = SignParams(form, provider.ApiSecret);
                    form["format"] = "json";

                    var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
                    var res = await _http.PostAsync(endpoint, new FormUrlEncodedContent(form));
                    _db.UpdateScrobbleStatus(queueId, res.IsSuccessStatusCode ? "sent" : "failed",
                        res.IsSuccessStatusCode ? null : $"HTTP {(int)res.StatusCode}");
                }
            }
            catch (Exception ex)
            {
                _db.UpdateScrobbleStatus(queueId, "failed", ex.Message);
            }
        }
    }
}
