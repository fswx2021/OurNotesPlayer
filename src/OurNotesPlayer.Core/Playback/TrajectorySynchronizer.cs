using System.Diagnostics;
using OurNotesPlayer.Core.Charts;
using OurNotesPlayer.Core.Devices;

namespace OurNotesPlayer.Core.Playback;

public sealed record TrajectorySpan(double Center, double Width)
{
    public double Left => Center - Width / 2d;
    public double Right => Center + Width / 2d;
}

public sealed record TrajectorySyncSettings(
    int ScreenWidth,
    int ScreenHeight,
    double LaneLeftX,
    double LaneRightX,
    double JudgmentY,
    double MotionHorizonRatio = -0.0526,
    double TrackTopRatio = 0.01,
    double TrackBottomRatio = 0.72,
    double SpanShrink = 0.15,
    double DifferenceThreshold = 30,
    byte MinimumBrightness = 150,
    byte MinimumWhiteness = 130,
    int StableFrames = 8,
    double StableThreshold = 8,
    double TauSeconds = 0.835,
    double TauRelativeSigma = 0.03,
    double SolveLeadSeconds = 0.20,
    double MinimumTrackSeconds = 0.12,
    int MinimumSamples = 5,
    double MaximumRmsMilliseconds = 8,
    double MaximumSigmaMilliseconds = 5,
    double MaximumStartDelaySeconds = 20,
    double TimeoutSeconds = 40)
{
    public static TrajectorySyncSettings ReferenceProfile(int screenWidth, int screenHeight) => new(
        screenWidth,
        screenHeight,
        screenWidth * 0.0985,
        screenWidth * 0.9015,
        screenHeight * 0.7926);
}

public sealed record TrajectoryFitResult(
    double ArrivalSeconds,
    double TauSeconds,
    double RmsMilliseconds,
    double SigmaMilliseconds);

public sealed record TrajectorySyncResult(
    long SongZeroTimestamp,
    long ArrivalTimestamp,
    int Samples,
    int Frames,
    double TauSeconds,
    double RmsMilliseconds,
    double SigmaMilliseconds,
    double LeadMilliseconds);

/// <summary>
/// Tracks the leading edge of the earliest note across fresh MuMu frames and
/// predicts when it reaches the configured judgement line.
/// </summary>
public sealed class TrajectorySynchronizer
{
    private const double PixelSigma = 0.35;
    private const double FrameTimeSigmaSeconds = 0.004;
    private const int DenseFitMinimumSamples = 30;
    private const double DenseFitMaximumRmsMilliseconds = 12;
    private const double DenseFitMaximumSigmaMilliseconds = 2;
    private readonly TrajectorySyncSettings _settings;
    private readonly Action<string>? _log;
    private readonly double _firstNoteSeconds;
    private readonly RowRanges[] _rowRanges;
    private readonly int _yFrom;
    private readonly int _yTo;
    private readonly int _xFrom;
    private readonly int _xTo;
    private readonly int _cropWidth;
    private readonly int _cropHeight;
    private readonly double _horizonY;
    private readonly List<Sample> _samples = [];
    private byte[] _current;
    private byte[] _previous;
    private float[]? _baseline;
    private int _stableFrames;
    private long _beginTimestamp;
    private long _armTimestamp;
    private long _firstSeenTimestamp;
    private int _frames;
    private long _lastDiagnosticTimestamp;
    private double _peakRowScore;
    private int _gameplayResetRequested;

    public TrajectorySynchronizer(
        SsmcChart chart,
        TrajectorySyncSettings settings,
        Action<string>? log = null)
    {
        ArgumentNullException.ThrowIfNull(chart);
        _settings = settings;
        _log = log;
        ValidateSettings(settings);
        var first = FindFirstNotes(chart);
        _firstNoteSeconds = first.TimeSeconds;
        _horizonY = settings.MotionHorizonRatio * settings.ScreenHeight;
        _yFrom = Math.Max((int)Math.Floor(settings.TrackTopRatio * settings.ScreenHeight), 0);
        _yTo = Math.Min(
            (int)Math.Ceiling(settings.TrackBottomRatio * settings.ScreenHeight),
            (int)Math.Floor(settings.JudgmentY) - 2);
        if (_yTo - _yFrom < 20) throw new ArgumentException("The trajectory tracking region is too short.", nameof(settings));

        var rows = new RowRanges[_yTo - _yFrom];
        var xMin = settings.ScreenWidth;
        var xMax = 0;
        for (var row = 0; row < rows.Length; row++)
        {
            var y = _yFrom + row;
            var ranges = first.Spans.Select(span => RangeAt(span, y)).OrderBy(range => range.Start).ToArray();
            var merged = MergeRanges(ranges);
            rows[row] = new RowRanges(merged);
            xMin = Math.Min(xMin, merged.Min(range => range.Start));
            xMax = Math.Max(xMax, merged.Max(range => range.End));
        }
        _xFrom = Math.Clamp(xMin, 0, settings.ScreenWidth - 1);
        _xTo = Math.Clamp(xMax, _xFrom + 1, settings.ScreenWidth);
        _cropWidth = _xTo - _xFrom;
        _cropHeight = _yTo - _yFrom;
        _rowRanges = rows.Select(row => new RowRanges(row.Ranges
            .Select(range => new PixelRange(
                Math.Clamp(range.Start - _xFrom, 0, _cropWidth - 1),
                Math.Clamp(range.End - _xFrom, 1, _cropWidth)))
            .Where(range => range.End > range.Start).ToArray())).ToArray();
        _current = new byte[checked(_cropWidth * _cropHeight * 3)];
        _previous = new byte[_current.Length];
        _log?.Invoke($"轨迹识别几何：{settings.ScreenWidth}×{settings.ScreenHeight}，轨道 X={settings.LaneLeftX:F1}–{settings.LaneRightX:F1}，判定线 Y={settings.JudgmentY:F1}。");
    }

    public double FirstNoteSeconds => _firstNoteSeconds;
    public (int X, int Y, int Width, int Height) TrackingRectangle => (_xFrom, _yFrom, _cropWidth, _cropHeight);

    /// <summary>
    /// The reference implementation begins consuming renderer frames before the
    /// first note can appear.  The page detector uses this hook only to discard
    /// a menu/transition baseline once the gameplay HUD or preparing overlay is
    /// visible; it never delays frame collection.
    /// </summary>
    public void NotifyGameplayDetected() => Interlocked.Exchange(ref _gameplayResetRequested, 1);

    public TrajectorySyncResult Wait(MuMuRendererClient renderer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        if (renderer.Width != _settings.ScreenWidth || renderer.Height != _settings.ScreenHeight)
            throw new InvalidOperationException(
                $"MuMu renderer returned {renderer.Width}×{renderer.Height}, but the current calibration is {_settings.ScreenWidth}×{_settings.ScreenHeight}.");

        var deadline = Stopwatch.GetTimestamp() + (long)(_settings.TimeoutSeconds * Stopwatch.Frequency);
        ulong previousSignature = 0;
        var hasSignature = false;
        var lastReturned = 0L;
        while (Stopwatch.GetTimestamp() < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pixels = renderer.Capture().Span;
            var timestamp = Stopwatch.GetTimestamp();
            var signature = FrameSignature(pixels, renderer.Width, renderer.Height);
            var changed = !hasSignature || signature != previousSignature;
            if (!changed && Stopwatch.GetElapsedTime(lastReturned, timestamp) < TimeSpan.FromMilliseconds(50))
                continue;
            hasSignature = true;
            previousSignature = signature;
            lastReturned = timestamp;
            CopyCrop(pixels, renderer.Width, renderer.Height, _current);
            var result = Feed(timestamp);
            if (result is not null) return result;
        }
        throw new TimeoutException(
            $"{_settings.TimeoutSeconds:0} 秒内没有得到可信首音轨迹：处理 {_frames} 帧，" +
            $"最高行差异 {_peakRowScore:F1}/{_settings.DifferenceThreshold:F1}，有效样本 {_samples.Count} 个。");
    }

    private TrajectorySyncResult? Feed(long timestamp)
    {
        _frames++;
        if (Interlocked.Exchange(ref _gameplayResetRequested, 0) != 0 && _firstSeenTimestamp == 0)
        {
            _beginTimestamp = timestamp;
            Rearm(timestamp, "已进入演奏画面，丢弃菜单与转场基线");
            return null;
        }
        if (_beginTimestamp == 0) _beginTimestamp = timestamp;
        if (_baseline is null)
        {
            if (_armTimestamp == 0) _armTimestamp = timestamp;
            if (_frames > 1)
            {
                var motion = MaximumRowDifference(_current, _previous);
                _stableFrames = motion < _settings.StableThreshold ? _stableFrames + 1 : 0;
            }
            if (_stableFrames >= _settings.StableFrames || Stopwatch.GetElapsedTime(_armTimestamp, timestamp) > TimeSpan.FromSeconds(4))
            {
                _baseline = Array.ConvertAll(_current, value => (float)value);
                _log?.Invoke(_stableFrames >= _settings.StableFrames
                    ? $"轨迹基线已建立：连续稳定 {_stableFrames} 帧。"
                    : "轨迹画面持续变化，等待 4 秒后使用当前帧建立基线。");
            }
            SwapFrameBuffers();
            return null;
        }

        var scores = DifferenceFromBaseline(_current, _baseline);
        var maximumScore = scores.Length == 0 ? 0d : scores.Max();
        _peakRowScore = Math.Max(_peakRowScore, maximumScore);
        if (_lastDiagnosticTimestamp == 0 || Stopwatch.GetElapsedTime(_lastDiagnosticTimestamp, timestamp) >= TimeSpan.FromSeconds(2))
        {
            _lastDiagnosticTimestamp = timestamp;
            _log?.Invoke($"轨迹监测中：行差异 {maximumScore:F1}（阈值 {_settings.DifferenceThreshold:F1}），样本 {_samples.Count} 个。");
        }
        var lead = -1;
        for (var row = 0; row < scores.Length; row++)
            if (scores[row] >= _settings.DifferenceThreshold) lead = row;

        if (lead < 0)
        {
            for (var index = 0; index < _baseline.Length; index++)
                _baseline[index] += (_current[index] - _baseline[index]) * 0.05f;
            if (_firstSeenTimestamp != 0 && Stopwatch.GetElapsedTime(_firstSeenTimestamp, timestamp) > TimeSpan.FromMilliseconds(500))
                return Finish(timestamp, "the leading edge disappeared");
            SwapFrameBuffers();
            return null;
        }

        if (_firstSeenTimestamp == 0)
        {
            if (lead > _cropHeight * 0.5)
            {
                Rearm(timestamp, $"变化首次出现在跟踪区下半部（行 {lead}），判定为转场而非首音");
                return null;
            }
            _firstSeenTimestamp = timestamp;
            _log?.Invoke($"检测到首音前沿：Y={_yFrom + lead + 0.5:F1}，开始连续拟合。");
        }

        var y = _yFrom + lead + 0.5;
        if (_samples.Count > 0 && y > _samples[^1].Y && IsImplausibleJump(timestamp, y))
        {
            Rearm(timestamp, $"前沿从 Y={_samples[^1].Y:F1} 跳到 {y:F1}，速度不符合音符运动");
            return null;
        }
        if (lead >= _cropHeight - 2) return Finish(timestamp, "the leading edge left the tracking region");
        if (y > _yFrom + 1.5 && (_samples.Count == 0 || y > _samples[^1].Y))
        {
            _samples.Add(new Sample(timestamp, y));
            if (_samples.Count >= _settings.MinimumSamples)
            {
                var fit = FitSamples(_samples);
                if (FitIsWild(fit))
                {
                    Rearm(timestamp, $"拟合不符合音符运动（τ={fit.TauSeconds:F3}s，残差 {fit.RmsMilliseconds:F1}ms）");
                    return null;
                }
                var remaining = fit.ArrivalSeconds - TimestampSeconds(timestamp);
                var tracked = TimestampSeconds(_samples[^1].Timestamp - _samples[0].Timestamp) >= _settings.MinimumTrackSeconds;
                if (remaining <= _settings.SolveLeadSeconds && (tracked || remaining <= _settings.SolveLeadSeconds / 2d))
                    return Solve(timestamp);
            }
        }

        if (Stopwatch.GetElapsedTime(_firstSeenTimestamp, timestamp) > TimeSpan.FromSeconds(8))
            return Solve(timestamp);
        SwapFrameBuffers();
        return null;
    }

    private TrajectorySyncResult? Finish(long timestamp, string reason)
    {
        if (_samples.Count < _settings.MinimumSamples)
        {
            Rearm(timestamp, $"{reason}，但只有 {_samples.Count} 个样本");
            return null;
        }
        var fit = FitSamples(_samples);
        if (FitIsWild(fit))
        {
            Rearm(timestamp, $"{reason}，拟合不可信（τ={fit.TauSeconds:F3}s，残差 {fit.RmsMilliseconds:F1}ms）");
            return null;
        }
        return Solve(timestamp);
    }

    private TrajectorySyncResult Solve(long nowTimestamp)
    {
        var samples = _samples.ToList();
        var fit = FitSamples(samples);
        for (var pass = 0; pass < 3 && samples.Count > _settings.MinimumSamples; pass++)
        {
            var worstIndex = -1;
            var worst = 0d;
            for (var index = 0; index < fit.Residuals.Length; index++)
            {
                var score = Math.Abs(fit.Residuals[index]) * Math.Sqrt(fit.Weights[index]);
                if (score <= worst) continue;
                worst = score;
                worstIndex = index;
            }
            if (worstIndex < 0 || worst <= 4d) break;
            samples.RemoveAt(worstIndex);
            fit = FitSamples(samples);
        }

        var referenceQuality = fit.RmsMilliseconds <= _settings.MaximumRmsMilliseconds &&
                               fit.SigmaMilliseconds <= _settings.MaximumSigmaMilliseconds;
        var denseStableQuality = samples.Count >= DenseFitMinimumSamples &&
                                 fit.RmsMilliseconds <= DenseFitMaximumRmsMilliseconds &&
                                 fit.SigmaMilliseconds <= DenseFitMaximumSigmaMilliseconds;
        if (samples.Count < _settings.MinimumSamples || (!referenceQuality && !denseStableQuality) || FitIsWild(fit))
            throw new InvalidOperationException(
                $"First-note trajectory was not trustworthy: {samples.Count} samples, RMS {fit.RmsMilliseconds:F2} ms, prediction ±{fit.SigmaMilliseconds:F2} ms, tau {fit.TauSeconds:F3} s.");
        if (!referenceQuality && denseStableQuality)
        {
            _log?.Invoke(
                $"轨迹帧抖动高于参考上限（RMS {fit.RmsMilliseconds:F2}ms > {_settings.MaximumRmsMilliseconds:F2}ms），" +
                $"但 {samples.Count} 个样本的最终预测误差仅 ±{fit.SigmaMilliseconds:F2}ms，已按高置信度结果继续。");
        }

        var arrivalTimestamp = (long)Math.Round(fit.ArrivalSeconds * Stopwatch.Frequency);
        var songZeroTimestamp = arrivalTimestamp - (long)Math.Round(_firstNoteSeconds * Stopwatch.Frequency);
        var startDelaySeconds = TimestampSeconds(songZeroTimestamp - _beginTimestamp);
        if (_settings.MaximumStartDelaySeconds > 0 && startDelaySeconds > _settings.MaximumStartDelaySeconds)
            throw new InvalidOperationException(
                $"The inferred song start is {startDelaySeconds:F1} seconds after trajectory tracking began; the detected object is probably not the first note.");
        var leadMilliseconds = (fit.ArrivalSeconds - TimestampSeconds(nowTimestamp)) * 1000d;
        return new TrajectorySyncResult(
            songZeroTimestamp,
            arrivalTimestamp,
            samples.Count,
            _frames,
            fit.TauSeconds,
            fit.RmsMilliseconds,
            fit.SigmaMilliseconds,
            leadMilliseconds);
    }

    private bool FitIsWild(InternalFit fit) =>
        fit.RmsMilliseconds > _settings.MaximumRmsMilliseconds * 3d ||
        fit.TauSeconds / _settings.TauSeconds is < 0.4 or > 2.5;

    private bool IsImplausibleJump(long timestamp, double y)
    {
        var prior = _samples[^1];
        var needed = _settings.TauSeconds * Math.Log((y - _horizonY) / (prior.Y - _horizonY));
        var actual = TimestampSeconds(timestamp - prior.Timestamp);
        return needed > actual * 2d + 0.05;
    }

    private void Rearm(long timestamp, string reason)
    {
        _log?.Invoke($"轨迹重新等待：{reason}。");
        _baseline = null;
        _stableFrames = 0;
        _armTimestamp = timestamp;
        _firstSeenTimestamp = 0;
        _samples.Clear();
        _peakRowScore = 0;
        SwapFrameBuffers();
    }

    private double[] DifferenceFromBaseline(byte[] current, float[] baseline)
    {
        var result = new double[_cropHeight];
        for (var row = 0; row < _cropHeight; row++)
        {
            var sum = 0d;
            var count = 0;
            foreach (var range in _rowRanges[row].Ranges)
            {
                for (var x = range.Start; x < range.End; x++)
                {
                    var offset = (row * _cropWidth + x) * 3;
                    var a = current[offset];
                    var b = current[offset + 1];
                    var c = current[offset + 2];
                    if (Math.Max(a, Math.Max(b, c)) < _settings.MinimumBrightness ||
                        Math.Min(a, Math.Min(b, c)) < _settings.MinimumWhiteness) continue;
                    var difference = Math.Max(
                        Math.Abs(a - baseline[offset]),
                        Math.Max(Math.Abs(b - baseline[offset + 1]), Math.Abs(c - baseline[offset + 2])));
                    sum += difference;
                    count++;
                }
            }
            result[row] = count == 0 ? 0d : sum / count;
        }
        return result;
    }

    private double MaximumRowDifference(byte[] current, byte[] previous)
    {
        var maximum = 0d;
        for (var row = 0; row < _cropHeight; row++)
        {
            var sum = 0d;
            var count = 0;
            foreach (var range in _rowRanges[row].Ranges)
            {
                for (var x = range.Start; x < range.End; x++)
                {
                    var offset = (row * _cropWidth + x) * 3;
                    var a = current[offset];
                    var b = current[offset + 1];
                    var c = current[offset + 2];
                    if (Math.Max(a, Math.Max(b, c)) < _settings.MinimumBrightness ||
                        Math.Min(a, Math.Min(b, c)) < _settings.MinimumWhiteness) continue;
                    sum += Math.Max(
                        Math.Abs(a - previous[offset]),
                        Math.Max(Math.Abs(b - previous[offset + 1]), Math.Abs(c - previous[offset + 2])));
                    count++;
                }
            }
            if (count > 0) maximum = Math.Max(maximum, sum / count);
        }
        return maximum;
    }

    private void CopyCrop(ReadOnlySpan<byte> source, int width, int height, Span<byte> target)
    {
        for (var y = _yFrom; y < _yTo; y++)
        {
            var sourceY = height - 1 - y;
            for (var x = _xFrom; x < _xTo; x++)
            {
                var sourceOffset = (sourceY * width + x) * 4;
                var targetOffset = ((y - _yFrom) * _cropWidth + x - _xFrom) * 3;
                target[targetOffset] = source[sourceOffset];
                target[targetOffset + 1] = source[sourceOffset + 1];
                target[targetOffset + 2] = source[sourceOffset + 2];
            }
        }
    }

    private static ulong FrameSignature(ReadOnlySpan<byte> source, int width, int height)
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offsetBasis;
        for (var y = 0; y < height; y += 8)
        {
            for (var x = 0; x < width; x += 8)
            {
                var offset = (y * width + x) * 4;
                hash = (hash ^ source[offset]) * prime;
                hash = (hash ^ source[offset + 1]) * prime;
                hash = (hash ^ source[offset + 2]) * prime;
            }
        }
        return hash;
    }

    private (double TimeSeconds, IReadOnlyList<TrajectorySpan> Spans) FindFirstNotes(SsmcChart chart)
    {
        var playable = chart.Notes.Where(note =>
            note.IsTap || note.IsFlick || note.IsSlideStart && note.PreviousIndex == -1).ToArray();
        if (playable.Length == 0) throw new InvalidDataException("The chart has no playable first note.");
        var time = playable.Min(note => note.TimeSeconds);
        var spans = playable.Where(note => note.TimeSeconds - time <= 0.001)
            .Select(note => new TrajectorySpan(
                Math.Clamp(note.Position, 0d, 1d),
                Math.Clamp(note.Width > 0 ? note.Width : 0.25, 1d / 24d, 1d)))
            .ToArray();
        return (time, spans);
    }

    private PixelRange RangeAt(TrajectorySpan span, double y)
    {
        var centerX = (_settings.LaneLeftX + _settings.LaneRightX) / 2d;
        var scale = (y - _horizonY) / (_settings.JudgmentY - _horizonY);
        var padding = span.Width * _settings.SpanShrink;
        var leftAtJudge = _settings.LaneLeftX + Math.Clamp(span.Left + padding, 0d, 1d) * (_settings.LaneRightX - _settings.LaneLeftX);
        var rightAtJudge = _settings.LaneLeftX + Math.Clamp(span.Right - padding, 0d, 1d) * (_settings.LaneRightX - _settings.LaneLeftX);
        var left = centerX + (leftAtJudge - centerX) * scale;
        var right = centerX + (rightAtJudge - centerX) * scale;
        return new PixelRange(
            Math.Clamp((int)Math.Round(left), 0, _settings.ScreenWidth - 1),
            Math.Clamp(Math.Max((int)Math.Round(right), (int)Math.Round(left) + 1), 1, _settings.ScreenWidth));
    }

    private static PixelRange[] MergeRanges(IReadOnlyList<PixelRange> ranges)
    {
        var result = new List<PixelRange>();
        foreach (var range in ranges)
        {
            if (result.Count == 0 || range.Start > result[^1].End)
                result.Add(range);
            else
                result[^1] = result[^1] with { End = Math.Max(result[^1].End, range.End) };
        }
        return result.ToArray();
    }

    private void SwapFrameBuffers() => (_current, _previous) = (_previous, _current);
    private static double TimestampSeconds(long timestamp) => timestamp / (double)Stopwatch.Frequency;

    public static TrajectoryFitResult FitArrival(
        IReadOnlyList<(double TimeSeconds, double Y)> samples,
        double judgmentY,
        double horizonY,
        double tauPriorSeconds = 0.835,
        double tauRelativeSigma = 0.03)
    {
        if (samples.Count < 2) throw new ArgumentException("At least two trajectory samples are required.", nameof(samples));
        var internalSamples = samples.Select(sample => new Sample(
            (long)Math.Round(sample.TimeSeconds * Stopwatch.Frequency), sample.Y)).ToArray();
        var fit = Fit(internalSamples, judgmentY, horizonY, tauPriorSeconds, tauRelativeSigma);
        return new TrajectoryFitResult(fit.ArrivalSeconds, fit.TauSeconds, fit.RmsMilliseconds, fit.SigmaMilliseconds);
    }

    private InternalFit FitSamples(IReadOnlyList<Sample> samples) =>
        Fit(samples, _settings.JudgmentY, _horizonY, _settings.TauSeconds, _settings.TauRelativeSigma);

    private static InternalFit Fit(
        IReadOnlyList<Sample> samples,
        double judgmentY,
        double horizonY,
        double tauPriorSeconds,
        double tauRelativeSigma)
    {
        var reference = TimestampSeconds(samples[0].Timestamp);
        var times = samples.Select(sample => TimestampSeconds(sample.Timestamp) - reference).ToArray();
        var logs = samples.Select(sample => Math.Log(sample.Y - horizonY)).ToArray();
        var weights = Enumerable.Repeat(1d / (FrameTimeSigmaSeconds * FrameTimeSigmaSeconds), samples.Count).ToArray();
        LinearFit linear = default;
        for (var pass = 0; pass < 2; pass++)
        {
            linear = WeightedLine(times, logs, weights, Math.Log(judgmentY - horizonY), tauPriorSeconds, tauRelativeSigma);
            var tau = Math.Abs(linear.Slope);
            for (var index = 0; index < weights.Length; index++)
            {
                var distance = samples[index].Y - horizonY;
                var sigma = Math.Sqrt(Math.Pow(tau * PixelSigma / distance, 2) +
                                      FrameTimeSigmaSeconds * FrameTimeSigmaSeconds);
                weights[index] = 1d / (sigma * sigma);
            }
        }
        linear = WeightedLine(times, logs, weights, Math.Log(judgmentY - horizonY), tauPriorSeconds, tauRelativeSigma);
        var residuals = times.Select((time, index) => time - (linear.Intercept + linear.Slope * logs[index])).ToArray();
        var weightSum = weights.Sum();
        var rms = Math.Sqrt(residuals.Select((residual, index) => weights[index] * residual * residual).Sum() / weightSum);
        return new InternalFit(
            reference + linear.Intercept + linear.Slope * Math.Log(judgmentY - horizonY),
            linear.Slope,
            rms * 1000d,
            linear.PredictionSigma * 1000d,
            residuals,
            weights);
    }

    private static LinearFit WeightedLine(
        double[] times,
        double[] logs,
        double[] weights,
        double judgmentLog,
        double tauPrior,
        double tauRelativeSigma)
    {
        var s = weights.Sum();
        var sx = logs.Select((value, index) => value * weights[index]).Sum();
        var sxx = logs.Select((value, index) => value * value * weights[index]).Sum();
        var sy = times.Select((value, index) => value * weights[index]).Sum();
        var sxy = times.Select((value, index) => value * logs[index] * weights[index]).Sum();
        if (tauPrior > 0 && tauRelativeSigma > 0 && double.IsFinite(tauRelativeSigma))
        {
            var priorWeight = 1d / Math.Pow(tauPrior * tauRelativeSigma, 2);
            sxx += priorWeight;
            sxy += priorWeight * tauPrior;
        }
        var determinant = s * sxx - sx * sx;
        if (Math.Abs(determinant) < 1e-12) throw new InvalidOperationException("Trajectory samples are degenerate.");
        var intercept = (sy * sxx - sx * sxy) / determinant;
        var slope = (s * sxy - sx * sy) / determinant;
        var covariance00 = sxx / determinant;
        var covariance01 = -sx / determinant;
        var covariance11 = s / determinant;
        var predictionVariance = covariance00 + 2d * judgmentLog * covariance01 +
                                 judgmentLog * judgmentLog * covariance11;
        return new LinearFit(intercept, slope, Math.Sqrt(Math.Max(predictionVariance, 0d)));
    }

    private static void ValidateSettings(TrajectorySyncSettings settings)
    {
        if (settings.ScreenWidth < 320 || settings.ScreenHeight < 240 ||
            settings.LaneLeftX < 0 || settings.LaneRightX <= settings.LaneLeftX ||
            settings.LaneRightX >= settings.ScreenWidth || settings.JudgmentY <= 0 ||
            settings.JudgmentY >= settings.ScreenHeight || settings.TauSeconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "Trajectory synchronization geometry is invalid.");
    }

    private sealed record PixelRange(int Start, int End);
    private sealed record RowRanges(PixelRange[] Ranges);
    private sealed record Sample(long Timestamp, double Y);
    private readonly record struct LinearFit(double Intercept, double Slope, double PredictionSigma);
    private sealed record InternalFit(
        double ArrivalSeconds,
        double TauSeconds,
        double RmsMilliseconds,
        double SigmaMilliseconds,
        double[] Residuals,
        double[] Weights);
}
