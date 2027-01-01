using BreadAndPowder.Sim;
using Godot;
using System;
using System.Collections.Generic;

namespace BreadAndPowder.Game;

/// <summary>
/// Client-only combat audio: one short synthesised sound per unit type, played
/// on attacks with simple throttling. Purely cosmetic — never touches the
/// deterministic simulation. Distinct voices:
///   Pikeman  — bright metal clank
///   Cavalry  — low hoof/thud (heavier on a charge hit)
///   Archer   — bow twang
///   Catapult — deep boom
/// </summary>
public sealed partial class CombatAudio : Node
{
    private const int SampleRate = 44100;
    private const int VoiceCount = 8;
    private const ulong MinIntervalMs = 70;

    private sealed class Sound
    {
        public AudioStreamWav Stream = null!;
        public float VolumeDb;
        public ulong LastPlayedMs;
    }

    private readonly Dictionary<SquadType, Sound> _sounds = new();
    private readonly AudioStreamPlayer[] _voices = new AudioStreamPlayer[VoiceCount];
    private int _nextVoice;

    public override void _Ready()
    {
        _sounds[SquadType.Pikeman] = new Sound { Stream = BuildClank(), VolumeDb = -8f };
        _sounds[SquadType.Cavalry] = new Sound { Stream = BuildThud(), VolumeDb = -4f };
        _sounds[SquadType.Archer] = new Sound { Stream = BuildTwang(), VolumeDb = -7f };
        _sounds[SquadType.Catapult] = new Sound { Stream = BuildBoom(), VolumeDb = -3f };

        for (int i = 0; i < _voices.Length; i++)
        {
            var player = new AudioStreamPlayer { Name = $"Voice{i}" };
            AddChild(player);
            _voices[i] = player;
        }
    }

    /// <summary>Plays one sound per attacking unit type present in this tick's strikes.</summary>
    public void AddStrikes(IReadOnlyList<CombatStrike> strikes)
    {
        if (strikes.Count == 0) return;
        var seen = new HashSet<SquadType>();
        foreach (CombatStrike strike in strikes)
        {
            if (!seen.Add(strike.AttackerType)) continue;
            Play(strike.AttackerType, strike.Kind == CombatAttackKind.Charge);
        }
    }

    /// <summary>Plays the attacker's sound for building strikes.</summary>
    public void AddBuildingStrikes(Simulation sim, IReadOnlyList<BuildingStrike> strikes)
    {
        if (strikes.Count == 0) return;
        var seen = new HashSet<SquadType>();
        foreach (BuildingStrike strike in strikes)
        {
            Squad? attacker = sim.GetSquad(strike.AttackerId);
            if (attacker is null) continue;
            if (!seen.Add(attacker.Type)) continue;
            Play(attacker.Type, strike.Kind == CombatAttackKind.Catapult);
        }
    }

    private void Play(SquadType type, bool heavy)
    {
        if (!_sounds.TryGetValue(type, out Sound? sound)) return;
        ulong now = Time.GetTicksMsec();
        if (now - sound.LastPlayedMs < MinIntervalMs) return;
        sound.LastPlayedMs = now;

        if (_nextVoice >= _voices.Length) _nextVoice = 0;
        AudioStreamPlayer voice = _voices[_nextVoice];
        _nextVoice = (_nextVoice + 1) % _voices.Length;
        voice.Stream = sound.Stream;
        voice.VolumeDb = sound.VolumeDb + (heavy ? 2.5f : 0f);
        voice.PitchScale = heavy ? 0.9f : 1.0f;
        voice.Play();
    }

    // ------------------------------------------------------------ synthesis

    private static AudioStreamWav BuildClank() => MakeStream(0.11f, (t, i) =>
    {
        float env = MathF.Exp(-t * 42f);
        return env * (0.42f * MathF.Sin(2f * MathF.PI * 2100f * t) +
                      0.30f * MathF.Sin(2f * MathF.PI * 1320f * t) +
                      0.30f * Noise(i));
    });

    private static AudioStreamWav BuildThud() => MakeStream(0.18f, (t, i) =>
    {
        float env = MathF.Exp(-t * 20f);
        float body = 0.72f * MathF.Sin(2f * MathF.PI * 88f * t) +
                     0.22f * MathF.Sin(2f * MathF.PI * 140f * t);
        return env * (body + 0.34f * Noise(i) * MathF.Exp(-t * 15f));
    });

    private static AudioStreamWav BuildTwang() => MakeStream(0.15f, (t, i) =>
    {
        float env = MathF.Exp(-t * 26f);
        float phase = 2f * MathF.PI * (900f * t - 1500f * t * t);
        return env * (0.55f * MathF.Sin(phase) + 0.16f * Noise(i));
    });

    private static AudioStreamWav BuildBoom() => MakeStream(0.30f, (t, i) =>
    {
        float env = MathF.Exp(-t * 10f);
        float body = 0.75f * MathF.Sin(2f * MathF.PI * 55f * t);
        return env * (body + 0.5f * Noise(i) * MathF.Exp(-t * 18f));
    });

    private static AudioStreamWav MakeStream(float seconds, Func<float, int, float> sample)
    {
        int count = (int)(SampleRate * seconds);
        var data = new byte[count * 2];
        for (int i = 0; i < count; i++)
        {
            float value = Mathf.Clamp(sample(i / (float)SampleRate, i), -1f, 1f);
            short pcm = (short)Mathf.RoundToInt(value * short.MaxValue);
            data[i * 2] = (byte)(pcm & 0xff);
            data[i * 2 + 1] = (byte)((pcm >> 8) & 0xff);
        }

        return new AudioStreamWav
        {
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = SampleRate,
            Stereo = false,
            Data = data,
        };
    }

    /// <summary>Deterministic sample-index hash noise, no RNG state.</summary>
    private static float Noise(int i)
    {
        uint x = (uint)(i * 1103515245 + 12345);
        x ^= x >> 13;
        x *= 0x5bd1e995;
        x ^= x >> 15;
        return ((x & 0xffff) / 32768f) - 1f;
    }
}
