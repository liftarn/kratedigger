using System;
using System.Timers;
using KrateDigger.Models;
using ManagedBass;
using Timer = System.Timers.Timer;

namespace KrateDigger.Services;

public sealed class AudioPlayerService : IDisposable
{
    private int _streamHandle;
    private readonly Timer _pollTimer;
    private double _accumulatedListenSeconds;
    private double _lastPolledPositionSeconds;
    private bool _scrobbleTriggered;

    public TrackItem? CurrentTrack { get; private set; }
    public bool IsPlaying { get; private set; }
    public double DurationSeconds { get; private set; }
    public double PositionSeconds { get; private set; }

    public event Action<TrackItem, double>? TrackThresholdReached;
    public event Action<double, double>? PositionUpdated;
    public event Action? TrackEnded;

    private bool _bassReady;

    public AudioPlayerService()
    {
        try
        {
            _bassReady = Bass.Init();
        }
        catch (DllNotFoundException)
        {
            _bassReady = false;
        }
        _pollTimer = new Timer(250);
        _pollTimer.Elapsed += OnTick;
    }

    public void PlayTrack(TrackItem track)
    {
        if (!_bassReady)
        {
            try
            {
                _bassReady = Bass.Init();
            }
            catch (DllNotFoundException)
            {
                throw new InvalidOperationException("Native BASS audio library (bass.dll / libbass.so / libbass.dylib) was not found next to KrateDigger.");
            }
        }

        Stop();
        _streamHandle = Bass.CreateStream(track.FilePath, 0, 0, BassFlags.Default);
        if (_streamHandle == 0)
        {
            throw new InvalidOperationException($"Unable to decode audio file: {track.FileName}");
        }

        CurrentTrack = track;
        var lenBytes = Bass.ChannelGetLength(_streamHandle);
        DurationSeconds = Bass.ChannelBytes2Seconds(_streamHandle, lenBytes);
        _accumulatedListenSeconds = 0;
        _lastPolledPositionSeconds = 0;
        _scrobbleTriggered = false;

        Bass.ChannelPlay(_streamHandle);
        IsPlaying = true;
        _pollTimer.Start();
    }

    public void TogglePlayPause()
    {
        if (_streamHandle == 0) return;
        if (IsPlaying)
        {
            Bass.ChannelPause(_streamHandle);
            IsPlaying = false;
        }
        else
        {
            Bass.ChannelPlay(_streamHandle);
            IsPlaying = true;
        }
    }

    public void Seek(double seconds)
    {
        if (_streamHandle == 0) return;
        var posBytes = Bass.ChannelSeconds2Bytes(_streamHandle, Math.Max(0, seconds));
        Bass.ChannelSetPosition(_streamHandle, posBytes);
        _lastPolledPositionSeconds = seconds;
        PositionSeconds = seconds;
    }

    public void SetVolume(float volume)
    {
        if (_streamHandle != 0)
        {
            Bass.ChannelSetAttribute(_streamHandle, ChannelAttribute.Volume, Math.Clamp(volume, 0f, 1f));
        }
    }

    public void Stop()
    {
        _pollTimer.Stop();
        if (_streamHandle != 0)
        {
            Bass.StreamFree(_streamHandle);
            _streamHandle = 0;
        }
        IsPlaying = false;
        PositionSeconds = 0;
    }

    private void OnTick(object? sender, ElapsedEventArgs e)
    {
        if (_streamHandle == 0 || !IsPlaying || CurrentTrack is null) return;

        var state = Bass.ChannelIsActive(_streamHandle);
        var posBytes = Bass.ChannelGetPosition(_streamHandle);
        var pos = Bass.ChannelBytes2Seconds(_streamHandle, posBytes);

        var delta = pos - _lastPolledPositionSeconds;
        if (delta > 0 && delta < 1.5)
        {
            _accumulatedListenSeconds += delta;
        }
        _lastPolledPositionSeconds = pos;
        PositionSeconds = pos;
        PositionUpdated?.Invoke(pos, DurationSeconds);

        var effectiveDur = DurationSeconds > 0 ? DurationSeconds : CurrentTrack.DurationSeconds;
        var threshold = Math.Min(240.0, Math.Max(15.0, effectiveDur * 0.5));
        if (!_scrobbleTriggered && _accumulatedListenSeconds >= threshold)
        {
            _scrobbleTriggered = true;
            TrackThresholdReached?.Invoke(CurrentTrack, _accumulatedListenSeconds);
        }

        if (state == PlaybackState.Stopped)
        {
            IsPlaying = false;
            _pollTimer.Stop();
            TrackEnded?.Invoke();
        }
    }

    public void Dispose()
    {
        Stop();
        _pollTimer.Dispose();
        Bass.Free();
    }
}
