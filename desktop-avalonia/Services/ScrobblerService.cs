using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using KrateDigger.Models;

namespace KrateDigger.Services;

public sealed class ScrobblerService
{
    private const string LastFmEndpoint = "https://ws.audioscrobbler.com/2.0/";
    private const string LibreFmEndpoint = "https://libre.fm/2.0/";
    private const string ListenBrainzSubmitUrl = "https://api.listenbrainz.org/1/submit-listens";
    private const string ListenBrainzValidateUrl = "https://api.listenbrainz.org/1/validate-token";

    private readonly DatabaseService _db;
    private readonly HttpClient _http;

    public ScrobblerService(DatabaseService db)
    {
        _db = db;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("KrateDigger/1.0");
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

    public async Task<(bool Ok, string Message)> AuthenticateMobileSessionAsync(
        ScrobbleProviderConfig provider,
        string password)
    {
        if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
        {
            return (false, "ListenBrainz uses a User Token instead of password sign-in.");
        }

        if (string.IsNullOrWhiteSpace(provider.Username) ||
            string.IsNullOrWhiteSpace(password) ||
            string.IsNullOrWhiteSpace(provider.ApiKey) ||
            string.IsNullOrWhiteSpace(provider.ApiSecret))
        {
            return (false, "Username, password, API Key, and API Secret are required.");
        }

        var form = new Dictionary<string, string>
        {
            ["method"] = "auth.getMobileSession",
            ["username"] = provider.Username.Trim(),
            ["password"] = password,
            ["api_key"] = provider.ApiKey.Trim()
        };
        form["api_sig"] = SignParams(form, provider.ApiSecret.Trim());
        form["format"] = "json";

        var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
        try
        {
            using var res = await _http.PostAsync(endpoint, new FormUrlEncodedContent(form));
            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("session", out var sessionEl) &&
                sessionEl.TryGetProperty("key", out var keyEl))
            {
                provider.SessionKey = keyEl.GetString() ?? string.Empty;
                if (sessionEl.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                {
                    provider.Username = nameEl.GetString()!;
                }
                _db.SaveProvider(provider);
                return (true, $"Signed in to {provider.DisplayName} as {provider.Username}. Session key stored.");
            }

            var errMsg = doc.RootElement.TryGetProperty("message", out var msgEl)
                ? msgEl.GetString() ?? $"HTTP {(int)res.StatusCode}"
                : $"HTTP {(int)res.StatusCode}";
            return (false, errMsg);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync(ScrobbleProviderConfig provider)
    {
        try
        {
            if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
            {
                if (string.IsNullOrWhiteSpace(provider.UserToken))
                {
                    return (false, "Please save a ListenBrainz user token first.");
                }
                using var req = new HttpRequestMessage(HttpMethod.Get, ListenBrainzValidateUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Token", provider.UserToken.Trim());
                using var res = await _http.SendAsync(req);
                var body = await res.Content.ReadAsStringAsync();
                if (!res.IsSuccessStatusCode)
                {
                    return (false, $"ListenBrainz returned HTTP {(int)res.StatusCode}");
                }
                using var doc = JsonDocument.Parse(body);
                var valid = doc.RootElement.TryGetProperty("valid", out var v) && v.GetBoolean();
                if (valid)
                {
                    var user = doc.RootElement.TryGetProperty("user_name", out var un) ? un.GetString() : provider.Username;
                    if (!string.IsNullOrWhiteSpace(user))
                    {
                        provider.Username = user;
                        _db.SaveProvider(provider);
                    }
                    return (true, $"Token valid for ListenBrainz user '{user}'.");
                }
                return (false, "ListenBrainz token is invalid.");
            }

            if (string.IsNullOrWhiteSpace(provider.ApiKey))
            {
                return (false, "Please save an API key first.");
            }
            if (string.IsNullOrWhiteSpace(provider.SessionKey))
            {
                return (false, "Missing session key — authorize or paste a session key first.");
            }

            var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
            var url = $"{endpoint}?method=user.getInfo&user={Uri.EscapeDataString(provider.Username)}&api_key={Uri.EscapeDataString(provider.ApiKey)}&format=json";
            using var userRes = await _http.GetAsync(url);
            if (!userRes.IsSuccessStatusCode)
            {
                return (false, $"{provider.DisplayName} returned HTTP {(int)userRes.StatusCode}");
            }
            return (true, $"Connected to {provider.DisplayName} ({provider.Username}).");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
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

    public async Task<List<string>> ScrobbleTrackAsync(TrackItem track)
    {
        var sentProviders = new List<string>();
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

            var ok = await SubmitQueueEntryAsync(provider, queueId, track.Artist, track.Title, track.Album,
                (int)Math.Round(track.DurationSeconds), listenedUnix);
            if (ok) sentProviders.Add(provider.DisplayName);
        }
        return sentProviders;
    }

    public async Task<(int Sent, int Failed)> RetryQueuedScrobblesAsync()
    {
        var providers = _db.GetProviders().ToDictionary(p => p.Kind);
        int sent = 0, failed = 0;
        foreach (var item in _db.GetPendingOrFailedScrobbles())
        {
            if (!providers.TryGetValue(item.Provider, out var provider))
            {
                failed++;
                continue;
            }
            var ok = await SubmitQueueEntryAsync(provider, item.Id, item.Artist, item.Title, item.Album,
                item.DurationSeconds, item.ListenedAtUnix);
            if (ok) sent++;
            else failed++;
        }
        return (sent, failed);
    }

    private async Task<bool> SubmitQueueEntryAsync(
        ScrobbleProviderConfig provider,
        long queueId,
        string artist,
        string title,
        string album,
        int durationSec,
        long listenedUnix)
    {
        try
        {
            if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
            {
                if (string.IsNullOrWhiteSpace(provider.UserToken))
                {
                    _db.UpdateScrobbleStatus(queueId, "failed", "Missing ListenBrainz token");
                    return false;
                }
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
                                artist_name = artist,
                                track_name = title,
                                release_name = album,
                                additional_info = new
                                {
                                    duration_ms = durationSec * 1000,
                                    media_player = "Kratedigger"
                                }
                            }
                        }
                    }
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, ListenBrainzSubmitUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Token", provider.UserToken);
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var res = await _http.SendAsync(req);
                _db.UpdateScrobbleStatus(queueId, res.IsSuccessStatusCode ? "sent" : "failed",
                    res.IsSuccessStatusCode ? null : $"HTTP {(int)res.StatusCode}");
                return res.IsSuccessStatusCode;
            }

            if (string.IsNullOrWhiteSpace(provider.ApiKey) ||
                string.IsNullOrWhiteSpace(provider.ApiSecret) ||
                string.IsNullOrWhiteSpace(provider.SessionKey))
            {
                _db.UpdateScrobbleStatus(queueId, "failed", "Missing API key, secret, or session key");
                return false;
            }

            var form = new Dictionary<string, string>
            {
                ["method"] = "track.scrobble",
                ["artist"] = artist,
                ["track"] = title,
                ["album"] = album,
                ["timestamp"] = listenedUnix.ToString(),
                ["duration"] = durationSec.ToString(),
                ["api_key"] = provider.ApiKey,
                ["sk"] = provider.SessionKey
            };
            form["api_sig"] = SignParams(form, provider.ApiSecret);
            form["format"] = "json";

            var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
            using var apiRes = await _http.PostAsync(endpoint, new FormUrlEncodedContent(form));
            _db.UpdateScrobbleStatus(queueId, apiRes.IsSuccessStatusCode ? "sent" : "failed",
                apiRes.IsSuccessStatusCode ? null : $"HTTP {(int)apiRes.StatusCode}");
            return apiRes.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _db.UpdateScrobbleStatus(queueId, "failed", ex.Message);
            return false;
        }
    }
}
