namespace MusicBox.App;

/// <summary>UI-only playhead, interpolated between the last drawn and the latest played sample.</summary>
internal struct PlaybackClock
{
    double lastTime, lastSample, lastRate, displayed;

    public void Reset() => this = default;

    public double Sample(double seconds, bool playing, double rate, double now)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            Reset();
            return 0;
        }

        // WaveOut can report the same sample on consecutive 120 Hz frames, then
        // advance ~16 ms in one step. Reserve a few ms of confirmed playback
        // for the next frame. Never light a key before the device reaches it.
        double elapsed = now - lastTime;
        double step = elapsed * rate;
        double next = seconds;
        if (playing && rate > 0 && rate == lastRate && elapsed is >= 0 and < .1 &&
            seconds >= lastSample && Math.Abs(seconds - lastSample - step) < .04 * rate)
        {
            double expected = displayed + step;
            double correction = (seconds - expected - .005 * rate) * .125;
            next = Math.Clamp(expected + Math.Clamp(correction, -.1 * step, .1 * step),
                seconds - .018 * rate, seconds);
        }
        lastTime = now;
        lastSample = seconds;
        lastRate = playing ? rate : 0;
        displayed = next;
        return next;
    }
}
