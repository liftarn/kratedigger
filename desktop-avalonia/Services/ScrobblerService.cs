using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Reflection;
using KrateDigger.Models;

namespace KrateDigger.Services;

public enum AuthPollState
{
    Pending,
    Succeeded,
    Failed
}

public sealed class ScrobblerService
{
    private const string LastFmEndpoint = "https://ws.audioscrobbler.com/2.0/";
    private const string LibreFmEndpoint = "https://libre.fm/2.0/";
    private const string LastFmAuthPage = "https://www.last.fm/api/auth/";
    private const string LibreFmAuthPage = "https://libre.fm/api/auth/";
    private const string ListenBrainzSubmitUrl = "https://api.listenbrainz.org/1/submit-listens";
    private const string ListenBrainzValidateUrl = "https://api.listenbrainz.org/1/validate-token";
    private const string ListenBrainzFeedbackUrl = "https://api.listenbrainz.org/1/feedback/recording-feedback";
    private const string ListenBrainzLookupUrl = "https://api.listenbrainz.org/1/metadata/lookup/";

    private static readonly Regex ExactUuidRegex = new(
        @"^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string? CleanSingleMbid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim().ToLowerInvariant();
        return ExactUuidRegex.IsMatch(trimmed) ? trimmed : null;
    }

    private static string[]? CleanArtistMbids(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var list = value
            .Split([' ', ',', ';', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToLowerInvariant())
            .Where(s => ExactUuidRegex.IsMatch(s))
            .Distinct()
            .ToArray();
        return list.Length > 0 ? list : null;
    }

    private readonly DatabaseService _db;
    private readonly HttpClient _http;

    public ScrobblerService(DatabaseService db)
    {
        _db = db;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Kratedigger/1.0");
    }

    private static (string Key, string Secret) GetBuiltInLastFmCredentials()
    {
        var envKey = Environment.GetEnvironmentVariable("LASTFM_API_KEY")?.Trim() ?? string.Empty;
        var envSec = Environment.GetEnvironmentVariable("LASTFM_API_SECRET")?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(envKey) && !string.IsNullOrWhiteSpace(envSec))
        {
            return (envKey, envSec);
        }

        var attrs = typeof(ScrobblerService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>();
        string metaKey = string.Empty, metaSec = string.Empty;
        foreach (var a in attrs)
        {
            if (a.Key == "LastFmApiKey" && !string.IsNullOrWhiteSpace(a.Value)) metaKey = a.Value.Trim();
            else if (a.Key == "LastFmApiSecret" && !string.IsNullOrWhiteSpace(a.Value)) metaSec = a.Value.Trim();
        }
        return (!string.IsNullOrWhiteSpace(metaKey) && !string.IsNullOrWhiteSpace(metaSec))
            ? (metaKey, metaSec)
            : (string.Empty, string.Empty);
    }

    public bool HasBuiltInCredentials(ScrobbleProviderKind kind)
    {
        if (kind == ScrobbleProviderKind.LibreFm) return true;
        if (kind == ScrobbleProviderKind.LastFm)
        {
            var (k, s) = GetBuiltInLastFmCredentials();
            return !string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(s);
        }
        return false;
    }

    private void EnsureEffectiveAppCredentials(ScrobbleProviderConfig provider)
    {
        if (provider.Kind == ScrobbleProviderKind.ListenBrainz) return;

        if (!string.IsNullOrWhiteSpace(provider.ApiKey) && !string.IsNullOrWhiteSpace(provider.ApiSecret))
        {
            return;
        }

        if (provider.Kind == ScrobbleProviderKind.LibreFm)
        {
            var envKey = Environment.GetEnvironmentVariable("LIBREFM_API_KEY")?.Trim();
            var envSec = Environment.GetEnvironmentVariable("LIBREFM_API_SECRET")?.Trim();
            var changed = false;
            if (string.IsNullOrWhiteSpace(provider.ApiKey))
            {
                provider.ApiKey = !string.IsNullOrWhiteSpace(envKey)
                    ? envKey
                    : Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                changed = true;
            }
            if (string.IsNullOrWhiteSpace(provider.ApiSecret))
            {
                provider.ApiSecret = !string.IsNullOrWhiteSpace(envSec)
                    ? envSec
                    : Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                changed = true;
            }
            if (changed)
            {
                _db.SaveProvider(provider);
            }
            return;
        }

        var (defKey, defSec) = GetBuiltInLastFmCredentials();
        if (string.IsNullOrWhiteSpace(provider.ApiKey) && !string.IsNullOrWhiteSpace(defKey))
        {
            provider.ApiKey = defKey;
        }
        if (string.IsNullOrWhiteSpace(provider.ApiSecret) && !string.IsNullOrWhiteSpace(defSec))
        {
            provider.ApiSecret = defSec;
        }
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

    public async Task<(bool Ok, string Token, string AuthUrl, string Message)> StartBrowserAuthAsync(
        ScrobbleProviderConfig provider)
    {
        if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
        {
            return (false, string.Empty, string.Empty, "ListenBrainz uses a User Token instead.");
        }

        EnsureEffectiveAppCredentials(provider);
        if (string.IsNullOrWhiteSpace(provider.ApiKey) || string.IsNullOrWhiteSpace(provider.ApiSecret))
        {
            return (false, string.Empty, string.Empty, "Enter your Last.fm API Key and Shared Secret first.");
        }

        var query = new Dictionary<string, string>
        {
            ["method"] = "auth.getToken",
            ["api_key"] = provider.ApiKey.Trim()
        };
        query["api_sig"] = SignParams(query, provider.ApiSecret.Trim());
        query["format"] = "json";

        var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
        try
        {
            var qs = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
            using var res = await _http.GetAsync($"{endpoint}?{qs}");
            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("token", out var tokenEl))
            {
                var token = tokenEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(token))
                {
                    var authBase = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmAuthPage : LastFmAuthPage;
                    var authUrl = $"{authBase}?api_key={Uri.EscapeDataString(provider.ApiKey.Trim())}&token={Uri.EscapeDataString(token)}";
                    return (true, token, authUrl, $"Approve {provider.DisplayName} in your browser to finish connecting.");
                }
            }

            var errMsg = doc.RootElement.TryGetProperty("message", out var msgEl)
                ? msgEl.GetString() ?? $"HTTP {(int)res.StatusCode}"
                : $"HTTP {(int)res.StatusCode}";
            return (false, string.Empty, string.Empty, errMsg);
        }
        catch (Exception ex)
        {
            return (false, string.Empty, string.Empty, ex.Message);
        }
    }

    public async Task<(AuthPollState State, string Message)> TryCompleteBrowserAuthAsync(
        ScrobbleProviderConfig provider,
        string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return (AuthPollState.Failed, "Missing authorization token.");
        }

        EnsureEffectiveAppCredentials(provider);
        if (string.IsNullOrWhiteSpace(provider.ApiKey) || string.IsNullOrWhiteSpace(provider.ApiSecret))
        {
            return (AuthPollState.Failed, "Missing API Key or Shared Secret.");
        }

        var query = new Dictionary<string, string>
        {
            ["method"] = "auth.getSession",
            ["api_key"] = provider.ApiKey.Trim(),
            ["token"] = token.Trim()
        };
        query["api_sig"] = SignParams(query, provider.ApiSecret.Trim());
        query["format"] = "json";

        var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
        try
        {
            var qs = string.Join("&", query.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
            using var res = await _http.GetAsync($"{endpoint}?{qs}");
            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("session", out var sessionEl) &&
                sessionEl.TryGetProperty("key", out var keyEl))
            {
                var sessionKey = keyEl.GetString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(sessionKey))
                {
                    provider.SessionKey = sessionKey;
                    if (sessionEl.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString()))
                    {
                        provider.Username = nameEl.GetString()!;
                    }
                    provider.Enabled = true;
                    _db.SaveProvider(provider);
                    return (AuthPollState.Succeeded, $"Connected to {provider.DisplayName} as {provider.Username}.");
                }
            }

            var errCode = doc.RootElement.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.Number
                ? errEl.GetInt32()
                : 0;
            var errMsg = doc.RootElement.TryGetProperty("message", out var msgEl)
                ? msgEl.GetString() ?? string.Empty
                : string.Empty;

            if (errCode == 14 ||
                errMsg.Contains("not been authorized", StringComparison.OrdinalIgnoreCase) ||
                errMsg.Contains("unauthorized token", StringComparison.OrdinalIgnoreCase))
            {
                return (AuthPollState.Pending, "Waiting for browser approval...");
            }

            return (AuthPollState.Failed, string.IsNullOrWhiteSpace(errMsg) ? $"HTTP {(int)res.StatusCode}" : errMsg);
        }
        catch
        {
            // Keep polling on transient network hiccups
            return (AuthPollState.Pending, "Waiting for browser approval...");
        }
    }

    public async Task<(bool Ok, string Message)> AuthenticateMobileSessionAsync(
        ScrobbleProviderConfig provider,
        string password)
    {
        if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
        {
            return (false, "ListenBrainz uses a User Token instead of password sign-in.");
        }

        EnsureEffectiveAppCredentials(provider);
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
                provider.Enabled = true;
                _db.SaveProvider(provider);
                return (true, $"Connected to {provider.DisplayName} as {provider.Username}.");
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

            EnsureEffectiveAppCredentials(provider);
            if (string.IsNullOrWhiteSpace(provider.ApiKey))
            {
                return (false, "Please save an API key first.");
            }
            if (string.IsNullOrWhiteSpace(provider.SessionKey))
            {
                return (false, $"Not connected — click Connect with {provider.DisplayName} first.");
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
        var recMbid = CleanSingleMbid(track.MbidRecording);
        var relMbid = CleanSingleMbid(track.MbidRelease);
        var artMbids = CleanArtistMbids(track.MbidArtist);

        foreach (var provider in _db.GetProviders().Where(p => p.Enabled))
        {
            if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
            {
                if (string.IsNullOrWhiteSpace(provider.UserToken)) continue;
                var additionalInfo = new Dictionary<string, object>
                {
                    ["duration_ms"] = (int)(track.DurationSeconds * 1000),
                    ["media_player"] = "Kratedigger",
                    ["submission_client"] = "Kratedigger"
                };
                if (recMbid is not null) additionalInfo["recording_mbid"] = recMbid;
                if (relMbid is not null) additionalInfo["release_mbid"] = relMbid;
                if (artMbids is not null) additionalInfo["artist_mbids"] = artMbids;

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
                                additional_info = additionalInfo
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
                EnsureEffectiveAppCredentials(provider);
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
                if (recMbid is not null) form["mbid"] = recMbid;
                form["api_sig"] = SignParams(form, provider.ApiSecret);
                form["format"] = "json";

                var endpoint = provider.Kind == ScrobbleProviderKind.LibreFm ? LibreFmEndpoint : LastFmEndpoint;
                try { await _http.PostAsync(endpoint, new FormUrlEncodedContent(form)); } catch { /* Non-fatal */ }
            }
        }
    }

    private async Task<string?> ResolveListenBrainzRecordingMbidAsync(
        string userToken,
        string artist,
        string title,
        string? album)
    {
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title)) return null;
        try
        {
            var qs = $"artist_name={Uri.EscapeDataString(artist.Trim())}&recording_name={Uri.EscapeDataString(title.Trim())}";
            var cleanAlbum = album?.Trim();
            if (!string.IsNullOrWhiteSpace(cleanAlbum) &&
                !string.Equals(cleanAlbum, "Unknown Album", StringComparison.OrdinalIgnoreCase))
            {
                qs += $"&release_name={Uri.EscapeDataString(cleanAlbum)}";
            }
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{ListenBrainzLookupUrl}?{qs}");
            req.Headers.Authorization = new AuthenticationHeaderValue("Token", userToken);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return null;
            var json = await res.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("recording_mbid", out var mbidEl) &&
                mbidEl.ValueKind == JsonValueKind.String)
            {
                return CleanSingleMbid(mbidEl.GetString());
            }
        }
        catch
        {
            // Non-fatal
        }
        return null;
    }

    public async Task SendLoveFeedbackAsync(TrackItem track, bool loved)
    {
        var storedMbid = CleanSingleMbid(track.MbidRecording);

        foreach (var provider in _db.GetProviders().Where(p => p.Enabled))
        {
            if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
            {
                if (string.IsNullOrWhiteSpace(provider.UserToken)) continue;
                var recMbid = storedMbid ?? await ResolveListenBrainzRecordingMbidAsync(
                    provider.UserToken,
                    track.Artist,
                    track.Title,
                    track.Album);
                if (recMbid is null) continue;

                var payload = new
                {
                    recording_mbid = recMbid,
                    score = loved ? 1 : 0
                };
                using var req = new HttpRequestMessage(HttpMethod.Post, ListenBrainzFeedbackUrl);
                req.Headers.Authorization = new AuthenticationHeaderValue("Token", provider.UserToken);
                req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                try { await _http.SendAsync(req); } catch { /* Non-fatal */ }
            }
            else
            {
                EnsureEffectiveAppCredentials(provider);
                if (string.IsNullOrWhiteSpace(provider.ApiKey) ||
                    string.IsNullOrWhiteSpace(provider.ApiSecret) ||
                    string.IsNullOrWhiteSpace(provider.SessionKey))
                {
                    continue;
                }

                var form = new Dictionary<string, string>
                {
                    ["method"] = loved ? "track.love" : "track.unlove",
                    ["artist"] = track.Artist,
                    ["track"] = track.Title,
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
                ListenedAtUnix = listenedUnix,
                MbidRecording = track.MbidRecording,
                MbidRelease = track.MbidRelease,
                MbidArtist = track.MbidArtist
            });

            var ok = await SubmitQueueEntryAsync(provider, queueId, track.Artist, track.Title, track.Album,
                (int)Math.Round(track.DurationSeconds), listenedUnix,
                track.MbidRecording, track.MbidRelease, track.MbidArtist);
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
                item.DurationSeconds, item.ListenedAtUnix,
                item.MbidRecording, item.MbidRelease, item.MbidArtist);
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
        long listenedUnix,
        string? mbidRecording,
        string? mbidRelease,
        string? mbidArtist)
    {
        var recMbid = CleanSingleMbid(mbidRecording);
        var relMbid = CleanSingleMbid(mbidRelease);
        var artMbids = CleanArtistMbids(mbidArtist);

        try
        {
            if (provider.Kind == ScrobbleProviderKind.ListenBrainz)
            {
                if (string.IsNullOrWhiteSpace(provider.UserToken))
                {
                    _db.UpdateScrobbleStatus(queueId, "failed", "Missing ListenBrainz token");
                    return false;
                }
                var additionalInfo = new Dictionary<string, object>
                {
                    ["media_player"] = "Kratedigger",
                    ["submission_client"] = "Kratedigger"
                };
                if (durationSec > 0) additionalInfo["duration_ms"] = durationSec * 1000;
                if (recMbid is not null) additionalInfo["recording_mbid"] = recMbid;
                if (relMbid is not null) additionalInfo["release_mbid"] = relMbid;
                if (artMbids is not null) additionalInfo["artist_mbids"] = artMbids;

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
                                additional_info = additionalInfo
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

            EnsureEffectiveAppCredentials(provider);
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
            if (recMbid is not null) form["mbid"] = recMbid;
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
