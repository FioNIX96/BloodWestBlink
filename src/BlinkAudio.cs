using System;
using System.Runtime.InteropServices;
using UnityEngine;
using FMOD;
using FMODUnity;
using BepInEx.Logging;

internal sealed class BlinkAudio
{
    Sound charge, travel, reject;
    Channel hum, effect;
    bool initialized, failed;
    float humVolume;
    readonly ManualLogSource log;
    public BlinkAudio(ManualLogSource logger) { log = logger; }
    bool Ensure()
    {
        if (initialized) return true;
        if (failed) return false;
        try
        {
            charge = Make("Blink charge", 2f, 0);
            travel = Make("Blink rush", 0.48f, 1);
            reject = Make("Blink blocked", 0.18f, 2);
            initialized = true;
            log.LogInfo("Blink sounds initialized through FMOD (Unity audio is disabled in this game).");
            return true;
        }
        catch (Exception ex) { failed = true; Destroy(); log.LogError("Blink audio: " + ex); return false; }
    }
    public void Update(bool active, float volume)
    {
        if (!initialized && (!active || !Ensure())) return;
        humVolume = Mathf.MoveTowards(humVolume, active ? volume * 0.38f : 0, Time.unscaledDeltaTime * 2);
        bool playing = false;
        if (hum.hasHandle()) hum.isPlaying(out playing);
        if (active && !playing) Play(charge, humVolume, out hum);
        if (hum.hasHandle()) hum.setVolume(humVolume);
        if (!active && humVolume <= 0 && hum.hasHandle()) { hum.stop(); hum.clearHandle(); }
    }
    void Play(Sound sound, float volume, out Channel channel)
    {
        RuntimeManager.CoreSystem.playSound(sound, default(ChannelGroup), true, out channel);
        channel.setVolume(volume); channel.setPaused(false);
    }
    public void Travel(float volume)
    {
        if (!Ensure()) return;
        Stop(); Play(travel, volume, out effect);
    }
    public void Reject(float volume)
    {
        if (!Ensure()) return;
        if (effect.hasHandle()) effect.stop();
        Play(reject, volume * 0.5f, out effect);
    }
    public void Stop()
    {
        if (hum.hasHandle()) { hum.stop(); hum.clearHandle(); }
        if (effect.hasHandle()) { effect.stop(); effect.clearHandle(); }
        humVolume = 0;
    }
    public void Destroy()
    {
        Stop();
        if (charge.hasHandle()) { charge.release(); charge.clearHandle(); }
        if (travel.hasHandle()) { travel.release(); travel.clearHandle(); }
        if (reject.hasHandle()) { reject.release(); reject.clearHandle(); }
        initialized = false;
    }
    static Sound Make(string name, float duration, int kind)
    {
        const int rate = 22050;
        var data = new float[(int)(rate * duration)];
        var random = new System.Random(842 + kind);
        float filtered = 0;
        double phase = 0;
        for (int i = 0; i < data.Length; i++)
        {
            float t = (float)i / rate, progress = t / duration;
            float noise = (float)random.NextDouble() * 2 - 1;
            filtered += (noise - filtered) * (kind == 1 ? 0.10f + 0.55f * (1 - progress) : 0.065f);
            float frequency = kind == 0 ? 82 + 9 * Mathf.Sin(2 * Mathf.PI * t) : kind == 1 ? 310 * Mathf.Exp(-t * 9) + 48 : 100 - 50 * progress;
            phase += 2 * Math.PI * frequency / rate;
            float wave = (float)Math.Sin(phase) * 0.16f;
            float envelope = kind == 0 ? 0.55f + 0.12f * Mathf.Sin(2 * Mathf.PI * t)
                : Mathf.Sin(Mathf.PI * Mathf.Clamp01(progress * 5)) * Mathf.Exp(-progress * 3);
            if (kind != 0 && progress >= 0.2f) envelope = Mathf.Exp(-progress * 5) * 0.8f;
            // Fade clip boundaries to avoid clicks, including the loop seam.
            float edge = Mathf.Min(1, Mathf.Min(t, duration - t) / 0.025f);
            data[i] = Mathf.Clamp((filtered * (kind == 1 ? 1.7f : 0.65f) + wave) * envelope * edge, -0.8f, 0.8f);
        }
        var bytes = new byte[data.Length * sizeof(float)];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        var info = new CREATESOUNDEXINFO();
        info.cbsize = Marshal.SizeOf(typeof(CREATESOUNDEXINFO));
        info.length = (uint)bytes.Length; info.numchannels = 1;
        info.defaultfrequency = rate; info.format = SOUND_FORMAT.PCMFLOAT;
        Sound sound;
        RESULT result = RuntimeManager.CoreSystem.createSound(bytes,
            MODE.OPENMEMORY | MODE.OPENRAW | MODE._2D | (kind == 0 ? MODE.LOOP_NORMAL : MODE.LOOP_OFF), ref info, out sound);
        if (result != RESULT.OK) throw new InvalidOperationException(name + ": " + result);
        return sound;
    }
}