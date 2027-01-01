using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Serilog;
using SherpaOnnx;

namespace VRCLS.Services.Recognition;

internal sealed record SpeakerTurn(string Text, string? Speaker, int? BeginMs = null, int? EndMs = null);

// Owned by a single ordered recognition queue. Never persist embeddings or share them across inputs.
internal sealed class SessionSpeakers : IDisposable
{
    private const int Rate = 16000;
    private const int MaxProfiles = 48;
    // Short answers can match an existing voice, but should not seed a new identity.
    private const int MinMatchFrames = 25;
    private const int MinEnrollFrames = 70;
    private const int MinUpdateFrames = 95;
    private sealed record Sample(float[] Vector, int Frames);
    private sealed class Profile(float[] first)
    {
        private readonly float[] center = (float[])first.Clone();
        private readonly Queue<float[]> examples = new(new[] { first });
        public int LastSeen { get; set; }
        public bool Established => examples.Count >= 2;

        public float Score(float[] vector)
        {
            var best = examples.Max(example => Dot(example, vector));
            return .6f * Dot(center, vector) + .4f * best;
        }

        public void Learn(float[] vector)
        {
            if (examples.Count >= 5) examples.Dequeue();
            examples.Enqueue(vector);
            for (int i = 0; i < center.Length; i++) center[i] = center[i] * .8f + vector[i] * .2f;
            Normalize(center);
        }

        private static float Dot(float[] a, float[] b)
        {
            float sum = 0;
            for (int i = 0; i < a.Length; i++) sum += a[i] * b[i];
            return sum;
        }
    }
    private const string Model = "wespeaker_en_voxceleb_resnet34_LM.onnx";
    private readonly Dictionary<int, Profile> profiles = new();
    private SpeakerEmbeddingExtractor? extractor;
    private bool unavailable;
    private int nextId;
    private int segment;

    private DateTime? lastSpeechEndUtc;

    public void Reset()
    {
        profiles.Clear();
        nextId = segment = 0;
        lastSpeechEndUtc = null;
    }

    public IEnumerable<SpeakerTurn> Resolve(SpeakerTurn[] turns, byte[] pcm, DateTime startUtc)
    {
        if (!turns.Any(t => !string.IsNullOrWhiteSpace(t.Text))) return turns;
        // Use capture times so a slow HTTP response never splits a conversation.
        if (lastSpeechEndUtc is DateTime endUtc && startUtc - endUtc >= TimeSpan.FromMinutes(5))
            Reset();
        lastSpeechEndUtc = startUtc.AddSeconds(pcm.Length / (2d * Rate));
        var keys = turns.Select(t => t.Speaker).OfType<string>().Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().ToArray();
        if (keys.Length == 0) return turns;

        // Mark 10 ms frames spoken by exactly one person. A mixed frame must not train either profile.
        const int frame = Rate / 100;
        var owners = new int[pcm.Length / (2 * frame)];
        foreach (var turn in turns)
        {
            var who = Array.IndexOf(keys, turn.Speaker) + 1;
            if (turn.BeginMs is not int start) continue;
            var end = turn.EndMs ?? owners.Length * 10;
            if (end <= start) continue;
            for (int i = Math.Max(0, start / 10); i < Math.Min(owners.Length, end / 10); i++)
                owners[i] = who > 0 && (owners[i] == 0 || owners[i] == who) ? who : -1;
        }
        if (keys.Length == 1 && turns.All(t => t.Speaker == keys[0] && t.BeginMs == null))
            Array.Fill(owners, 1);

        var samples = new Dictionary<string, Sample>();
        for (int k = 0; k < keys.Length; k++)
        {
            int frames = Math.Min(600, owners.Count(owner => owner == k + 1));
            if (frames < MinMatchFrames || unavailable) continue;
            var audio = new float[frames * frame];
            int offset = 0;
            for (int i = 0; i < owners.Length && offset < audio.Length; i++)
            {
                if (owners[i] != k + 1) continue;
                for (int j = 0; j < frame; j++)
                    audio[offset++] = BitConverter.ToInt16(pcm, (i * frame + j) * 2) / 32768f;
            }
            if (audio.Any(x => Math.Abs(x) > .0003f) && Extract(audio) is { } vector)
                samples[keys[k]] = new Sample(vector, frames);
        }

        segment++;
        var labels = Match(keys, samples);
        return turns.Select(t => t.Speaker != null && labels.TryGetValue(t.Speaker, out var label)
            ? t with { Speaker = label } : t);
    }

    private Dictionary<string, string> Match(string[] keys, Dictionary<string, Sample> samples)
    {
        var labels = new Dictionary<string, string>();
        var used = new HashSet<int>();
        var candidates = new List<(string Key, int Id, float Score, float Margin)>();
        foreach (var (key, sample) in samples)
        {
            var top = profiles.Select(p => (Id: p.Key, Score: p.Value.Score(sample.Vector)))
                .OrderByDescending(p => p.Score).Take(2).ToArray();
            if (top.Length == 0) continue;
            var best = top[0];
            var margin = best.Score - (top.Length == 2 ? top[1].Score : 0f);
            var shortReply = sample.Frames < MinEnrollFrames;
            var recent = segment - profiles[best.Id].LastSeen <= 6;
            // Only relax the threshold if one recent voice is clearly ahead.
            var threshold = shortReply ? .37f : .48f;
            if (recent && margin >= .14f && (shortReply || profiles[best.Id].Established))
                threshold = shortReply ? .31f : .38f;
            if (best.Score >= threshold && (margin >= .06f || best.Score >= .65f))
                candidates.Add((key, best.Id, best.Score, margin));
            else if (shortReply || (best.Score >= .38f && margin < .06f))
                labels[key] = "?";
        }

        // Never map two speakers in a single request to the same profile.
        foreach (var (key, id, score, margin) in candidates.OrderByDescending(c => c.Score))
        {
            if (!used.Add(id)) continue;
            labels[key] = SpeakerLabel(id);
            var profile = profiles[id];
            profile.LastSeen = segment;
            var sample = samples[key];
            if (sample.Frames >= MinUpdateFrames && score >= .54f && margin >= .1f)
                profile.Learn(sample.Vector);
        }

        foreach (var key in keys)
        {
            if (labels.ContainsKey(key)) continue;
            if (!samples.TryGetValue(key, out var sample) || sample.Frames < MinEnrollFrames)
            {
                labels[key] = "?";
                continue;
            }
            if (profiles.Count == MaxProfiles)
            {
                var oldest = profiles.Where(p => !used.Contains(p.Key))
                    .OrderBy(p => p.Value.LastSeen).Select(p => p.Key).FirstOrDefault();
                if (oldest == 0) { labels[key] = "?"; continue; }
                profiles.Remove(oldest);
            }
            var id = ++nextId;
            profiles[id] = new Profile(sample.Vector) { LastSeen = segment };
            labels[key] = SpeakerLabel(id);
            used.Add(id);
        }
        return labels;
    }

    private static string SpeakerLabel(int id)
    {
        var label = string.Empty;
        while (id > 0)
        {
            id--;
            label = (char)('A' + id % 26) + label;
            id /= 26;
        }
        return label;
    }

    private float[]? Extract(float[] audio)
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "pre-models", Model);
            if (!File.Exists(path)) throw new FileNotFoundException(Model);
            extractor ??= new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig
            {
                Model = path, NumThreads = 1, Provider = "cpu"
            });
            using var stream = extractor.CreateStream();
            stream.AcceptWaveform(Rate, audio);
            stream.InputFinished();
            if (!extractor.IsReady(stream)) return null;
            var vector = extractor.Compute(stream);
            return Normalize(vector) ? vector : null;
        }
        catch (Exception ex)
        {
            unavailable = true;
            Log.Warning(ex, "Local speaker matching unavailable. Speaker labels will be marked unknown.");
            return null;
        }
    }

    private static bool Normalize(float[] vector)
    {
        float norm = MathF.Sqrt(vector.Sum(x => x * x));
        if (!float.IsFinite(norm) || norm < 1e-6f) return false;
        for (int i = 0; i < vector.Length; i++) vector[i] /= norm;
        return true;
    }

    public void Dispose() => extractor?.Dispose();
}
