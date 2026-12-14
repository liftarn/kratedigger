using System;
using System.IO;
using System.Linq;
using System.Timers;
using KrateDigger.Models;
using NVorbis;
using SoundFlow.Abstracts;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Components;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Metadata.Models;
using SoundFlow.Providers;
using SoundFlowFormat = SoundFlow.Structs.AudioFormat;
using SoundFlowPlaybackState = SoundFlow.Enums.PlaybackState;
using Timer = System.Timers.Timer;

namespace KrateDigger.Services;

public sealed class AudioPlayerService : IDisposable
{
    private MiniAudioEngine? _engine;
    private AudioPlaybackDevice? _playbackDevice;
    private SoundPlayer? _player;
    private ISoundDataProvider? _dataProvider;
    private Stream? _sourceStream;

    private readonly Timer _pollTimer;
    private readonly object _sync = new();
    private double _accumulatedListenSeconds;
    private double _lastPolledPositionSeconds;
    private bool _scrobbleTriggered;
    private float _volume = 0.85f;
    private bool _endedRaisedForCurrent;

    public TrackItem? CurrentTrack { get; private set; }
    public bool IsPlaying { get; private set; }
    public double DurationSeconds { get; private set; }
    public double PositionSeconds { get; private set; }
    public float Volume => _volume;

    public event Action<TrackItem, double>? TrackThresholdReached;
    public event Action<double, double>? PositionUpdated;
    public event Action? TrackEnded;

    public AudioPlayerService()
    {
        _pollTimer = new Timer(250);
        _pollTimer.Elapsed += OnTick;
        _ = System.Threading.Tasks.Task.Run(TryInitializeDevice);
    }

    private void TryInitializeDevice()
    {
        lock (_sync)
        {
            if (_engine is not null && _playbackDevice is not null) return;

            try
            {
                _engine ??= new MiniAudioEngine();
                var defaultDevice = _engine.PlaybackDevices.Length > 0
                    ? _engine.PlaybackDevices.FirstOrDefault(d => d.IsDefault)
                    : default;

                _playbackDevice ??= _engine.InitializePlaybackDevice(
                    defaultDevice.Id != nint.Zero ? defaultDevice : null,
                    SoundFlowFormat.DvdHq);

                if (!_playbackDevice.IsRunning)
                {
                    _playbackDevice.Start();
                }
            }
            catch
            {
                // Device will be retried when playback is explicitly requested
            }
        }
    }

    public System.Threading.Tasks.Task PlayTrackAsync(TrackItem track, System.Threading.CancellationToken ct = default)
        => System.Threading.Tasks.Task.Run(() => PlayTrack(track, ct), ct);

    public System.Threading.Tasks.Task StopAsync()
        => System.Threading.Tasks.Task.Run(Stop);

    public void PlayTrack(TrackItem track, System.Threading.CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(track.FilePath) || !File.Exists(track.FilePath))
        {
            throw new FileNotFoundException($"Audio file not found: {track.FilePath}", track.FilePath);
        }

        ct.ThrowIfCancellationRequested();
        Stop();

        lock (_sync)
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            try
            {
                _engine ??= new MiniAudioEngine();
                if (_playbackDevice is null)
                {
                    var defaultDevice = _engine.PlaybackDevices.Length > 0
                        ? _engine.PlaybackDevices.FirstOrDefault(d => d.IsDefault)
                        : default;

                    _playbackDevice = _engine.InitializePlaybackDevice(
                        defaultDevice.Id != nint.Zero ? defaultDevice : null,
                        SoundFlowFormat.DvdHq);
                }

                if (!_playbackDevice.IsRunning)
                {
                    _playbackDevice.Start();
                }

                var format = _playbackDevice.Format;
                var ext = Path.GetExtension(track.FilePath).ToLowerInvariant();
                _sourceStream = new FileStream(track.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

                _dataProvider = ext == ".ogg"
                    ? new VorbisDataProvider(_sourceStream, format.SampleRate, format.Channels)
                    : new StreamDataProvider(_engine, format, _sourceStream);

                _player = new SoundPlayer(_engine, format, _dataProvider)
                {
                    Volume = _volume
                };
                _player.PlaybackEnded += OnPlaybackEnded;

                _playbackDevice.MasterMixer.AddComponent(_player);

                if (ct.IsCancellationRequested)
                {
                    CleanupCurrentPlaybackLocked();
                    return;
                }

                CurrentTrack = track;
                DurationSeconds = _player.Duration > 0 ? _player.Duration : track.DurationSeconds;
                PositionSeconds = 0;
                _accumulatedListenSeconds = 0;
                _lastPolledPositionSeconds = 0;
                _scrobbleTriggered = false;
                _endedRaisedForCurrent = false;

                _player.Play();
                IsPlaying = true;
                _pollTimer.Start();
            }
            catch
            {
                CleanupCurrentPlaybackLocked();
                throw;
            }
        }
    }

    private void OnPlaybackEnded(object? sender, EventArgs e)
    {
        if (_endedRaisedForCurrent) return;
        _endedRaisedForCurrent = true;
        IsPlaying = false;
        _pollTimer.Stop();

        var track = CurrentTrack;
        var shouldTriggerScrobble = track is not null && !_scrobbleTriggered && _accumulatedListenSeconds >= 5.0;
        var listened = _accumulatedListenSeconds;
        if (shouldTriggerScrobble)
        {
            _scrobbleTriggered = true;
        }

        // Dispatch off SoundFlow's audio callback thread so DB/UI work cannot deadlock Stop()/RemoveComponent.
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            if (shouldTriggerScrobble && track is not null)
            {
                TrackThresholdReached?.Invoke(track, listened);
            }
            TrackEnded?.Invoke();
        });
    }

    public void TogglePlayPause()
    {
        lock (_sync)
        {
            if (_player is null) return;
            if (IsPlaying)
            {
                _player.Pause();
                IsPlaying = false;
            }
            else
            {
                if (_playbackDevice is not null && !_playbackDevice.IsRunning)
                {
                    _playbackDevice.Start();
                }
                _player.Play();
                IsPlaying = true;
                _pollTimer.Start();
            }
        }
    }

    public void Seek(double seconds)
    {
        lock (_sync)
        {
            if (_player is null) return;
            var target = Math.Clamp((float)seconds, 0f, (float)Math.Max(0, DurationSeconds));
            _player.Seek(target);
            _lastPolledPositionSeconds = target;
            PositionSeconds = target;
        }
    }

    public void SetVolume(float volume)
    {
        _volume = Math.Clamp(volume, 0f, 1f);
        lock (_sync)
        {
            if (_player is not null && !_player.IsDisposed)
            {
                _player.Volume = _volume;
            }
        }
    }

    public void Stop()
    {
        _pollTimer.Stop();
        lock (_sync)
        {
            CleanupCurrentPlaybackLocked();
            IsPlaying = false;
            PositionSeconds = 0;
        }
    }

    private void CleanupCurrentPlaybackLocked()
    {
        if (_player is not null)
        {
            _player.PlaybackEnded -= OnPlaybackEnded;
            try
            {
                _player.Stop();
                _playbackDevice?.MasterMixer.RemoveComponent(_player);
                _player.Dispose();
            }
            catch
            {
                // Ignore cleanup errors
            }
            _player = null;
        }

        if (_dataProvider is not null)
        {
            try { _dataProvider.Dispose(); } catch { }
            _dataProvider = null;
        }

        if (_sourceStream is not null)
        {
            try { _sourceStream.Dispose(); } catch { }
            _sourceStream = null;
        }
    }

    private void OnTick(object? sender, ElapsedEventArgs e)
    {
        TrackItem? track;
        double pos;
        double dur;
        bool playing;

        lock (_sync)
        {
            if (_player is null || CurrentTrack is null) return;
            track = CurrentTrack;
            playing = IsPlaying && _player.State == SoundFlowPlaybackState.Playing;
            dur = _player.Duration > 0 ? _player.Duration : track.DurationSeconds;
            pos = _player.Time;
            DurationSeconds = dur;
        }

        if (!playing) return;

        var delta = pos - _lastPolledPositionSeconds;
        if (delta > 0 && delta < 2.0)
        {
            _accumulatedListenSeconds += delta;
        }
        _lastPolledPositionSeconds = pos;
        PositionSeconds = pos;
        PositionUpdated?.Invoke(pos, dur);

        var effectiveDur = dur > 0 ? dur : 30.0;
        var threshold = Math.Min(240.0, Math.Max(effectiveDur < 20.0 ? effectiveDur * 0.5 : 15.0, effectiveDur * 0.5));
        if (!_scrobbleTriggered && _accumulatedListenSeconds >= threshold)
        {
            _scrobbleTriggered = true;
            var listened = _accumulatedListenSeconds;
            _ = System.Threading.Tasks.Task.Run(() => TrackThresholdReached?.Invoke(track, listened));
        }
    }

    public void Dispose()
    {
        Stop();
        _pollTimer.Dispose();
        lock (_sync)
        {
            try { _playbackDevice?.Stop(); } catch { }
            try { _playbackDevice?.Dispose(); } catch { }
            _playbackDevice = null;
            try { _engine?.Dispose(); } catch { }
            _engine = null;
        }
    }

    private sealed class VorbisDataProvider : ISoundDataProvider
    {
        private readonly VorbisReader _reader;
        private readonly int _targetSampleRate;
        private readonly int _targetChannels;
        private readonly int _sourceSampleRate;
        private readonly int _sourceChannels;
        private float[] _sourceBuffer = new float[8192];
        private int _sourceSamplesAvailable;
        private double _fractionalFrame;
        private bool _ended;

        public VorbisDataProvider(Stream stream, int targetSampleRate, int targetChannels)
        {
            _reader = new VorbisReader(stream, closeOnDispose: false);
            _sourceSampleRate = Math.Max(1, _reader.SampleRate);
            _sourceChannels = Math.Max(1, _reader.Channels);
            _targetSampleRate = Math.Max(1, targetSampleRate);
            _targetChannels = Math.Max(1, targetChannels);

            var totalFrames = (double)_reader.TotalSamples * _targetSampleRate / _sourceSampleRate;
            Length = totalFrames > 0 ? (int)Math.Min(int.MaxValue - _targetChannels, Math.Round(totalFrames) * _targetChannels) : 0;

            FormatInfo = new SoundFormatInfo
            {
                FormatName = "Ogg Vorbis",
                FormatIdentifier = "ogg",
                ChannelCount = _targetChannels,
                SampleRate = _targetSampleRate,
                Duration = _reader.TotalTime
            };
        }

        public int Position { get; private set; }
        public int Length { get; }
        public bool CanSeek => true;
        public SampleFormat SampleFormat => SampleFormat.F32;
        public int SampleRate => _targetSampleRate;
        public bool IsDisposed { get; private set; }
        public SoundFormatInfo? FormatInfo { get; }

        public event EventHandler<EventArgs>? EndOfStreamReached;
        public event EventHandler<PositionChangedEventArgs>? PositionChanged;

        public int ReadBytes(Span<float> buffer)
        {
            if (IsDisposed || _ended) return 0;

            var targetFrames = buffer.Length / _targetChannels;
            if (targetFrames == 0) return 0;

            if (_sourceSampleRate == _targetSampleRate && _sourceChannels == _targetChannels)
            {
                var temp = new float[targetFrames * _sourceChannels];
                var read = _reader.ReadSamples(temp, 0, temp.Length);
                if (read == 0)
                {
                    _ended = true;
                    EndOfStreamReached?.Invoke(this, EventArgs.Empty);
                    return 0;
                }
                temp.AsSpan(0, read).CopyTo(buffer);
                Position += read;
                PositionChanged?.Invoke(this, new PositionChangedEventArgs(Position));
                return read;
            }

            var ratio = (double)_sourceSampleRate / _targetSampleRate;
            var writtenSamples = 0;

            for (var i = 0; i < targetFrames; i++)
            {
                var idx0 = (int)Math.Floor(_fractionalFrame);
                var neededSamples = (idx0 + 2) * _sourceChannels;

                while (_sourceSamplesAvailable < neededSamples)
                {
                    if (_sourceBuffer.Length < neededSamples + 4096)
                    {
                        Array.Resize(ref _sourceBuffer, Math.Max(_sourceBuffer.Length * 2, neededSamples + 4096));
                    }
                    var read = _reader.ReadSamples(_sourceBuffer, _sourceSamplesAvailable, _sourceBuffer.Length - _sourceSamplesAvailable);
                    if (read == 0) break;
                    _sourceSamplesAvailable += read;
                }

                if (_sourceSamplesAvailable < (idx0 + 1) * _sourceChannels)
                {
                    break;
                }

                var frac = (float)(_fractionalFrame - idx0);
                var idx1 = (idx0 + 1) * _sourceChannels < _sourceSamplesAvailable ? idx0 + 1 : idx0;

                for (var ch = 0; ch < _targetChannels; ch++)
                {
                    var srcCh = _sourceChannels == 1 ? 0 : Math.Min(ch, _sourceChannels - 1);
                    var s0 = _sourceBuffer[idx0 * _sourceChannels + srcCh];
                    var s1 = _sourceBuffer[idx1 * _sourceChannels + srcCh];
                    buffer[writtenSamples++] = s0 + (s1 - s0) * frac;
                }

                _fractionalFrame += ratio;
                var consumedFrames = (int)Math.Floor(_fractionalFrame);
                if (consumedFrames > 0)
                {
                    var consumedSamples = consumedFrames * _sourceChannels;
                    var remaining = _sourceSamplesAvailable - consumedSamples;
                    if (remaining > 0)
                    {
                        Buffer.BlockCopy(_sourceBuffer, consumedSamples * sizeof(float), _sourceBuffer, 0, remaining * sizeof(float));
                    }
                    _sourceSamplesAvailable = Math.Max(0, remaining);
                    _fractionalFrame -= consumedFrames;
                }
            }

            if (writtenSamples == 0)
            {
                _ended = true;
                EndOfStreamReached?.Invoke(this, EventArgs.Empty);
                return 0;
            }

            Position += writtenSamples;
            PositionChanged?.Invoke(this, new PositionChangedEventArgs(Position));
            return writtenSamples;
        }

        public void Seek(int offset)
        {
            if (IsDisposed) return;
            var targetFrame = Math.Max(0, offset / _targetChannels);
            var sourceFrame = (long)Math.Round((double)targetFrame * _sourceSampleRate / _targetSampleRate);
            sourceFrame = Math.Clamp(sourceFrame, 0, Math.Max(0, _reader.TotalSamples));
            _reader.SamplePosition = sourceFrame;
            _sourceSamplesAvailable = 0;
            _fractionalFrame = 0;
            _ended = false;
            Position = offset;
            PositionChanged?.Invoke(this, new PositionChangedEventArgs(Position));
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            _reader.Dispose();
        }
    }
}
