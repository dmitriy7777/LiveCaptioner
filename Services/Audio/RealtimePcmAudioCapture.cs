using LiveCaptioner.Services.Diagnostics;
using NAudio.Wave;

namespace LiveCaptioner.Services.Audio;

public sealed class RealtimePcmAudioCapture : IDisposable
{
    public const int TargetSampleRate = 24000;

    private readonly bool _useSystemAudio;
    private readonly double _systemAudioGain;
    private readonly int _targetSampleRate;
    private WaveInEvent? _microphoneCapture;
    private WasapiLoopbackCapture? _systemCapture;
    private PcmMonoConverter? _converter;
    private volatile bool _isDisposed;

    public event EventHandler<byte[]>? PcmAvailable;
    public event EventHandler<double>? AudioLevelChanged;

    public RealtimePcmAudioCapture(bool useSystemAudio, double systemAudioGain = 1.4, int targetSampleRate = TargetSampleRate)
    {
        _useSystemAudio = useSystemAudio;
        _systemAudioGain = systemAudioGain;
        _targetSampleRate = targetSampleRate;
    }

    public void Start()
    {
        _isDisposed = false;
        if (_useSystemAudio)
        {
            StartSystemAudio();
            return;
        }

        StartMicrophone();
    }

    public void Dispose()
    {
        _isDisposed = true;
        if (_microphoneCapture != null)
        {
            _microphoneCapture.DataAvailable -= OnMicrophoneDataAvailable;
            _microphoneCapture.StopRecording();
            _microphoneCapture.Dispose();
            _microphoneCapture = null;
        }

        if (_systemCapture != null)
        {
            _systemCapture.DataAvailable -= OnSystemDataAvailable;
            _systemCapture.StopRecording();
            _systemCapture.Dispose();
            _systemCapture = null;
        }
    }

    private void StartMicrophone()
    {
        if (WaveInEvent.DeviceCount <= 0)
        {
            throw new InvalidOperationException("Microphone was not found. Check the Windows recording device.");
        }

        var format = new WaveFormat(_targetSampleRate, 16, 1);
        _microphoneCapture = new WaveInEvent
        {
            DeviceNumber = 0,
            WaveFormat = format,
            BufferMilliseconds = 100
        };
        _converter = new PcmMonoConverter(format, _targetSampleRate);
        _microphoneCapture.DataAvailable += OnMicrophoneDataAvailable;
        _microphoneCapture.RecordingStopped += OnRecordingStopped;
        _microphoneCapture.StartRecording();
        AppLogger.Info($"Realtime microphone capture started: {_targetSampleRate} Hz.");
    }

    private void StartSystemAudio()
    {
        _systemCapture = new WasapiLoopbackCapture();
        _converter = new PcmMonoConverter(_systemCapture.WaveFormat, _targetSampleRate, _systemAudioGain);
        _systemCapture.DataAvailable += OnSystemDataAvailable;
        _systemCapture.RecordingStopped += OnRecordingStopped;
        _systemCapture.StartRecording();
        AppLogger.Info($"Realtime system audio capture started. Source format={_systemCapture.WaveFormat}, target={_targetSampleRate} Hz mono PCM16.");
    }

    private void OnMicrophoneDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_isDisposed || _converter == null || e.BytesRecorded <= 0)
        {
            return;
        }

        AudioLevelChanged?.Invoke(this, AudioMath.CalculateRms(e.Buffer, e.BytesRecorded, _microphoneCapture!.WaveFormat));
        var pcm = _converter.Convert(e.Buffer, e.BytesRecorded);
        if (pcm.Length > 0)
        {
            PcmAvailable?.Invoke(this, pcm);
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        var source = _useSystemAudio ? "system audio" : "microphone";
        if (e.Exception != null) AppLogger.Error($"Realtime {source} capture stopped unexpectedly.", e.Exception);
        else AppLogger.Info($"Realtime {source} capture stopped; disposal requested={_isDisposed}.");
    }

    private void OnSystemDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (_isDisposed || _converter == null || _systemCapture == null || e.BytesRecorded <= 0)
        {
            return;
        }

        AudioLevelChanged?.Invoke(this, AudioMath.CalculateRms(e.Buffer, e.BytesRecorded, _systemCapture.WaveFormat));
        var pcm = _converter.Convert(e.Buffer, e.BytesRecorded);
        if (pcm.Length > 0)
        {
            PcmAvailable?.Invoke(this, pcm);
        }
    }
}
