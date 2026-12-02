using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace TinyRedaction.Desktop.Translation;

// 3.6.0 (specs/03 M3): TRT's own offline translation engine, in plain C# with no native code or extra runtime: a
// Marian transformer (the architecture of the OPUS-MT models) run on the CPU. It reads a model's files (already checked
// against their pinned SHA-256) strictly: the safetensors weights must be exactly the tensors and shapes the model's
// configuration says, 32-bit floats, back to back; the SentencePiece and vocabulary files must agree. Text goes in,
// text comes out; nothing is written anywhere and nothing goes over the network.
internal sealed class MarianConfig
{
    public int D, Heads, Ffn, EncoderLayers, DecoderLayers, Vocab, Pad, Eos, DecoderStart, MaxPositions;
    public static MarianConfig Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        var r = doc.RootElement;
        int Int(string name) => r.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : throw new InvalidDataException($"The model's configuration has no {name}.");
        string? Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        bool Flag(string name, bool fallback) => r.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.True : fallback;
        var c = new MarianConfig
        {
            D = Int("d_model"), Heads = Int("encoder_attention_heads"), Ffn = Int("encoder_ffn_dim"), EncoderLayers = Int("encoder_layers"), DecoderLayers = Int("decoder_layers"),
            Vocab = Int("vocab_size"), Pad = Int("pad_token_id"), Eos = Int("eos_token_id"), DecoderStart = Int("decoder_start_token_id"), MaxPositions = Int("max_position_embeddings"),
        };
        if (Str("model_type") != "marian" || Str("activation_function") != "swish" || !Flag("scale_embedding", false) || Flag("normalize_before", false) || Flag("normalize_embedding", false) ||
            Int("decoder_attention_heads") != c.Heads || Int("decoder_ffn_dim") != c.Ffn || c.D is < 64 or > 1024 || c.D % c.Heads != 0 || c.Ffn is < 64 or > 8192 ||
            c.EncoderLayers is < 1 or > 16 || c.DecoderLayers is < 1 or > 16 || c.Vocab is < 100 or > 200_000 || c.MaxPositions is < 16 or > 2048 ||
            c.Pad < 0 || c.Pad >= c.Vocab || c.Eos < 0 || c.Eos >= c.Vocab || c.DecoderStart < 0 || c.DecoderStart >= c.Vocab)
            throw new InvalidDataException("TRT can't run this kind of translation model.");
        return c;
    }
}

internal static class SafeTensors
{
    /// <summary>Reads exactly the expected tensors (name → shape) from a safetensors file as float32 arrays.</summary>
    public static Dictionary<string, float[]> Read(string path, IReadOnlyDictionary<string, int[]> expected)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        Span<byte> eight = stackalloc byte[8];
        file.ReadExactly(eight);
        var headerLength = BitConverter.ToInt64(eight);
        if (headerLength is < 2 or > 1 << 20 || 8 + headerLength > file.Length) throw new InvalidDataException("The model's weights file is damaged.");
        var header = new byte[headerLength]; file.ReadExactly(header);
        var dataStart = 8 + headerLength; var dataLength = file.Length - dataStart;
        var entries = new List<(string Name, long Begin, long End)>();
        using (var doc = JsonDocument.Parse(header, new JsonDocumentOptions { MaxDepth = 8 }))
        {
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Name == "__metadata__") continue;
                if (!expected.TryGetValue(p.Name, out var shape)) throw new InvalidDataException("The model's weights file holds something TRT doesn't expect.");
                var t = p.Value;
                if (t.GetProperty("dtype").GetString() != "F32") throw new InvalidDataException("The model's weights aren't 32-bit numbers.");
                var dims = t.GetProperty("shape").EnumerateArray().Select(d => d.GetInt64()).ToArray();
                if (!dims.SequenceEqual(shape.Select(s => (long)s))) throw new InvalidDataException("The model's weights don't match its configuration.");
                var offsets = t.GetProperty("data_offsets").EnumerateArray().Select(o => o.GetInt64()).ToArray();
                if (offsets.Length != 2 || offsets[1] - offsets[0] != shape.Aggregate(4L, (a, b) => a * b)) throw new InvalidDataException("The model's weights file is damaged.");
                entries.Add((p.Name, offsets[0], offsets[1]));
            }
        }
        if (entries.Count != expected.Count || entries.Select(e => e.Name).Distinct().Count() != entries.Count) throw new InvalidDataException("The model's weights file is incomplete.");
        // Back to back, no gaps or overlaps, exactly filling the file.
        long at = 0;
        foreach (var e in entries.OrderBy(e => e.Begin)) { if (e.Begin != at) throw new InvalidDataException("The model's weights file is damaged."); at = e.End; }
        if (at != dataLength) throw new InvalidDataException("The model's weights file is damaged.");
        var tensors = new Dictionary<string, float[]>();
        foreach (var e in entries.OrderBy(e => e.Begin))
        {
            var values = new float[(e.End - e.Begin) / 4];
            file.Position = dataStart + e.Begin;
            file.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
            if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException();
            foreach (var v in values) if (!float.IsFinite(v)) throw new InvalidDataException("The model's weights hold invalid numbers.");
            tensors[e.Name] = values;
        }
        return tensors;
    }
}

// SentencePiece (unigram) as Marian models use it: the .spm file is read for its pieces and scores; text is normalised
// (NFKC, spaces tidied), spaces become ▁, and the most likely split into pieces is found (Viterbi).
internal sealed class SentencePiece
{
    private readonly Dictionary<string, float> scores = new(StringComparer.Ordinal);
    private readonly int longest;
    private readonly float unknownScore;
    public const char Space = '▁';

    public SentencePiece(byte[] model)
    {
        var minimum = 0f; var addPrefix = true;
        foreach (var (field, wire, value, bytes) in Proto.Fields(model))
        {
            if (field == 1 && wire == 2)
            {
                string? piece = null; float score = 0; var type = 1;
                foreach (var (f, w, v, b) in Proto.Fields(bytes!))
                {
                    if (f == 1 && w == 2) piece = new UTF8Encoding(false, true).GetString(b!);
                    else if (f == 2 && w == 5) score = BitConverter.Int32BitsToSingle((int)v);
                    else if (f == 3 && w == 0) type = (int)v;
                }
                if (piece == null || piece.Length == 0 || piece.Length > 64) throw new InvalidDataException("The model's SentencePiece file is damaged.");
                if (type is 1 or 4) { scores[piece] = score; minimum = Math.Min(minimum, score); }
            }
            else if (field == 2 && wire == 2)
            {
                foreach (var (f, w, v, _) in Proto.Fields(bytes!)) if (f == 3 && w == 0 && v != 1) throw new InvalidDataException("TRT reads only unigram SentencePiece models.");
            }
            else if (field == 3 && wire == 2)
            {
                foreach (var (f, w, v, _) in Proto.Fields(bytes!)) if (f == 3 && w == 0) addPrefix = v != 0;
            }
        }
        if (scores.Count < 100 || !addPrefix) throw new InvalidDataException("The model's SentencePiece file isn't one TRT can use.");
        longest = scores.Keys.Max(k => k.Length);
        unknownScore = minimum - 10;
    }
    public static string Normalize(string text)
    {
        var n = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(n.Length + 1);
        foreach (var c in n)
        {
            if (char.IsWhiteSpace(c)) { if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' '); }
            else if (!char.IsControl(c)) sb.Append(c);
        }
        return sb.ToString().TrimEnd();
    }
    /// <summary>The pieces of the text; a character no piece covers is returned on its own (it maps to unknown).</summary>
    public List<string> Encode(string text)
    {
        var s = Space + Normalize(text).Replace(' ', Space);
        var n = s.Length;
        var best = new float[n + 1]; var from = new int[n + 1];
        Array.Fill(best, float.NegativeInfinity); best[0] = 0;
        for (var i = 0; i < n; i++)
        {
            if (float.IsNegativeInfinity(best[i])) continue;
            var any = false;
            for (var len = 1; len <= longest && i + len <= n; len++)
            {
                if (!scores.TryGetValue(s.Substring(i, len), out var score)) continue;
                any = true;
                if (best[i] + score > best[i + len]) { best[i + len] = best[i] + score; from[i + len] = i; }
            }
            if (!any)
            {
                var len = char.IsHighSurrogate(s[i]) && i + 1 < n ? 2 : 1;
                if (best[i] + unknownScore > best[i + len]) { best[i + len] = best[i] + unknownScore; from[i + len] = i; }
            }
        }
        var pieces = new List<string>();
        for (var end = n; end > 0; end = from[end]) pieces.Add(s[from[end]..end]);
        pieces.Reverse();
        return pieces;
    }
    public static string Decode(IEnumerable<string> pieces) => string.Concat(pieces).Replace(Space, ' ').Trim();
}

internal static class Proto
{
    public static IEnumerable<(int Field, int Wire, ulong Value, byte[]? Bytes)> Fields(byte[] data)
    {
        var at = 0;
        while (at < data.Length)
        {
            var key = Varint(data, ref at);
            var field = (int)(key >> 3); var wire = (int)(key & 7);
            switch (wire)
            {
                case 0: yield return (field, 0, Varint(data, ref at), null); break;
                case 1: Need(data, at, 8); yield return (field, 1, BitConverter.ToUInt64(data, at), null); at += 8; break;
                case 5: Need(data, at, 4); yield return (field, 5, BitConverter.ToUInt32(data, at), null); at += 4; break;
                case 2:
                    var length = Varint(data, ref at);
                    if (length > (ulong)(data.Length - at)) throw new InvalidDataException("The model's SentencePiece file is damaged.");
                    yield return (field, 2, 0, data[at..(at + (int)length)]); at += (int)length; break;
                default: throw new InvalidDataException("The model's SentencePiece file is damaged.");
            }
        }
    }
    private static void Need(byte[] data, int at, int n) { if (at + n > data.Length) throw new InvalidDataException("The model's SentencePiece file is damaged."); }
    private static ulong Varint(byte[] data, ref int at)
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (at >= data.Length) throw new InvalidDataException("The model's SentencePiece file is damaged.");
            var b = data[at++]; value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new InvalidDataException("The model's SentencePiece file is damaged.");
    }
}

/// <summary>A loaded OPUS-MT model: tokenizers, vocabulary and weights, translating sentences (greedy), one or several
/// side by side.</summary>
internal sealed class MarianTranslator
{
    private readonly MarianConfig c;
    private readonly SentencePiece source, target;
    private readonly Dictionary<string, int> vocab;
    private readonly string[] pieces;
    private readonly int unknown;
    private readonly float[] shared, logitsBias, encoderPositions, decoderPositions;
    private readonly Layer[] encoder, decoder;
    private readonly int headSize;
    public const int MaxSourceTokens = 400;

    private sealed class Linear(float[] w, float[] b, int inputs, int outputs)
    {
        public readonly int In = inputs, Out = outputs;
        public void Apply(ReadOnlySpan<float> x, Span<float> y) { for (var o = 0; o < Out; o++) y[o] = b[o] + Dot(x, w.AsSpan(o * In, In)); }
        public float[] ApplyRows(float[] x, int rows)
        {
            var y = new float[rows * Out];
            if (rows == 1 && Out >= 1024)
                Parallel.For(0, (Out + 255) / 256, chunk => { var end = Math.Min(Out, (chunk + 1) * 256); for (var o = chunk * 256; o < end; o++) y[o] = b[o] + Dot(x.AsSpan(0, In), w.AsSpan(o * In, In)); });
            else Parallel.For(0, rows, r => Apply(x.AsSpan(r * In, In), y.AsSpan(r * Out, Out)));
            return y;
        }
    }
    private sealed class Norm(float[] gain, float[] bias)
    {
        public void Apply(Span<float> x, int rows)
        {
            var d = gain.Length;
            for (var r = 0; r < rows; r++)
            {
                var row = x.Slice(r * d, d);
                float mean = 0; foreach (var v in row) mean += v; mean /= d;
                float variance = 0; foreach (var v in row) variance += (v - mean) * (v - mean); variance /= d;
                var scale = 1f / MathF.Sqrt(variance + 1e-5f);
                for (var i = 0; i < d; i++) row[i] = (row[i] - mean) * scale * gain[i] + bias[i];
            }
        }
    }
    private sealed record Attention(Linear Q, Linear K, Linear V, Linear O);
    private sealed record Layer(Attention Self, Norm SelfNorm, Attention? Cross, Norm? CrossNorm, Linear Fc1, Linear Fc2, Norm FinalNorm);

    public static Dictionary<string, int[]> ExpectedTensors(MarianConfig c)
    {
        var t = new Dictionary<string, int[]>
        {
            ["final_logits_bias"] = [1, c.Vocab], ["model.shared.weight"] = [c.Vocab, c.D],
            ["model.encoder.embed_positions.weight"] = [c.MaxPositions, c.D], ["model.decoder.embed_positions.weight"] = [c.MaxPositions, c.D],
        };
        void Attn(string p) { foreach (var n in new[] { "q", "k", "v", "out" }) { t[$"{p}.{n}_proj.weight"] = [c.D, c.D]; t[$"{p}.{n}_proj.bias"] = [c.D]; } }
        void LayerNorm(string p) { t[p + ".weight"] = [c.D]; t[p + ".bias"] = [c.D]; }
        void Ffn(string p) { t[p + ".fc1.weight"] = [c.Ffn, c.D]; t[p + ".fc1.bias"] = [c.Ffn]; t[p + ".fc2.weight"] = [c.D, c.Ffn]; t[p + ".fc2.bias"] = [c.D]; LayerNorm(p + ".final_layer_norm"); }
        for (var i = 0; i < c.EncoderLayers; i++) { var p = $"model.encoder.layers.{i}"; Attn(p + ".self_attn"); LayerNorm(p + ".self_attn_layer_norm"); Ffn(p); }
        for (var i = 0; i < c.DecoderLayers; i++) { var p = $"model.decoder.layers.{i}"; Attn(p + ".self_attn"); LayerNorm(p + ".self_attn_layer_norm"); Attn(p + ".encoder_attn"); LayerNorm(p + ".encoder_attn_layer_norm"); Ffn(p); }
        return t;
    }

    /// <summary>Loads a model folder (config.json, model.safetensors, source.spm, target.spm, vocab.json).</summary>
    public MarianTranslator(string folder)
    {
        c = MarianConfig.Parse(File.ReadAllText(Path.Combine(folder, "config.json")));
        source = new SentencePiece(File.ReadAllBytes(Path.Combine(folder, "source.spm")));
        target = new SentencePiece(File.ReadAllBytes(Path.Combine(folder, "target.spm")));
        using (var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "vocab.json")), new JsonDocumentOptions { MaxDepth = 4 }))
        {
            vocab = new(StringComparer.Ordinal);
            pieces = new string[c.Vocab];
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!p.Value.TryGetInt32(out var id) || id < 0 || id >= c.Vocab || pieces[id] != null || !vocab.TryAdd(p.Name, id)) throw new InvalidDataException("The model's vocabulary is damaged.");
                pieces[id] = p.Name;
            }
            if (vocab.Count != c.Vocab || !vocab.TryGetValue("<unk>", out unknown) || pieces[c.Eos] != "</s>" || pieces[c.Pad] != "<pad>") throw new InvalidDataException("The model's vocabulary doesn't match its configuration.");
        }
        var t = SafeTensors.Read(Path.Combine(folder, "model.safetensors"), ExpectedTensors(c));
        shared = t["model.shared.weight"]; logitsBias = t["final_logits_bias"];
        encoderPositions = t["model.encoder.embed_positions.weight"]; decoderPositions = t["model.decoder.embed_positions.weight"];
        headSize = c.D / c.Heads;
        Linear L(string p, int i, int o) => new(t[p + ".weight"], t[p + ".bias"], i, o);
        Norm N(string p) => new(t[p + ".weight"], t[p + ".bias"]);
        Attention A(string p) => new(L(p + ".q_proj", c.D, c.D), L(p + ".k_proj", c.D, c.D), L(p + ".v_proj", c.D, c.D), L(p + ".out_proj", c.D, c.D));
        encoder = [.. Enumerable.Range(0, c.EncoderLayers).Select(i => $"model.encoder.layers.{i}").Select(p => new Layer(A(p + ".self_attn"), N(p + ".self_attn_layer_norm"), null, null, L(p + ".fc1", c.D, c.Ffn), L(p + ".fc2", c.Ffn, c.D), N(p + ".final_layer_norm")))];
        decoder = [.. Enumerable.Range(0, c.DecoderLayers).Select(i => $"model.decoder.layers.{i}").Select(p => new Layer(A(p + ".self_attn"), N(p + ".self_attn_layer_norm"), A(p + ".encoder_attn"), N(p + ".encoder_attn_layer_norm"), L(p + ".fc1", c.D, c.Ffn), L(p + ".fc2", c.Ffn, c.D), N(p + ".final_layer_norm")))];
    }

    public int[] Tokenize(string text) => [.. source.Encode(text).Select(p => vocab.TryGetValue(p, out var id) ? id : unknown), c.Eos];
    public string Detokenize(IEnumerable<int> ids) => SentencePiece.Decode(ids.Where(i => i != c.Eos && i != c.Pad && i != unknown).Select(i => pieces[i]));

    /// <summary>Translates one sentence.</summary>
    public string Translate(string sentence, CancellationToken token)
    {
        var ids = Tokenize(sentence);
        if (ids.Length > MaxSourceTokens) throw new TranslationException("A sentence is too long for offline translation.");
        return Detokenize(Generate(ids, MaxLength(ids), token));
    }
    private int MaxLength(int[] ids) => Math.Min(c.MaxPositions - 1, ids.Length * 3 + 16);

    /// <summary>3.6.1 DEF-09: how many sentences the decoder runs side by side.</summary>
    internal const int Batch = 16;

    /// <summary>3.6.1 DEF-09: translates several sentences together. Each comes out exactly as <see cref="Translate"/>
    /// gives it (the same sums in the same order, row by row); the decoder runs them side by side, so each step reads the
    /// weights, above all the output matrix (vocabulary × width), once for all of them rather than once per sentence. A
    /// sentence too long for the model gives null.</summary>
    public string?[] TranslateMany(IReadOnlyList<string> sentences, CancellationToken token)
    {
        var results = new string?[sentences.Count];
        var ids = sentences.Select(Tokenize).ToArray();
        // Similar lengths together, so that few rows sit idle while the longest finishes.
        var order = Enumerable.Range(0, ids.Length).Where(i => ids[i].Length <= MaxSourceTokens).OrderBy(i => ids[i].Length).ToArray();
        for (var start = 0; start < order.Length; start += Batch)
        {
            var take = order[start..Math.Min(order.Length, start + Batch)];
            var outputs = Generate([.. take.Select(i => ids[i])], [.. take.Select(i => MaxLength(ids[i]))], token);
            for (var k = 0; k < take.Length; k++) results[take[k]] = Detokenize(outputs[k]);
        }
        return results;
    }

    internal List<int> Generate(int[] ids, int maxLength, CancellationToken token) => Generate([ids], [maxLength], token)[0];

    internal List<int>[] Generate(int[][] batch, int[] maxLengths, CancellationToken token)
    {
        var d = c.D; var scale = MathF.Sqrt(d); var count = batch.Length;
        var lengths = new int[count];
        var crossK = new float[count][][]; var crossV = new float[count][][];
        for (var s = 0; s < count; s++)
        {
            // Encoder, one sentence at a time.
            var ids = batch[s]; var n = ids.Length; lengths[s] = n;
            var x = new float[n * d];
            for (var i = 0; i < n; i++) for (var j = 0; j < d; j++) x[i * d + j] = shared[ids[i] * d + j] * scale + encoderPositions[i * d + j];
            foreach (var layer in encoder)
            {
                token.ThrowIfCancellationRequested();
                var q = layer.Self.Q.ApplyRows(x, n); var k = layer.Self.K.ApplyRows(x, n); var v = layer.Self.V.ApplyRows(x, n);
                var attended = Attend(q, n, _ => k, _ => v, _ => n);
                AddInPlace(x, layer.Self.O.ApplyRows(attended, n)); layer.SelfNorm.Apply(x, n);
                AddInPlace(x, FeedForward(layer, x, n)); layer.FinalNorm.Apply(x, n);
            }
            // Cross-attention keys and values, once per sentence.
            crossK[s] = [.. decoder.Select(l => l.Cross!.K.ApplyRows(x, n))];
            crossV[s] = [.. decoder.Select(l => l.Cross!.V.ApplyRows(x, n))];
        }
        // Decoder, one token at a time for every sentence still going, keeping each layer's self-attention keys and values.
        var selfK = new float[count][][]; var selfV = new float[count][][];
        for (var s = 0; s < count; s++)
        {
            selfK[s] = [.. decoder.Select(_ => new float[(maxLengths[s] + 1) * d])];
            selfV[s] = [.. decoder.Select(_ => new float[(maxLengths[s] + 1) * d])];
        }
        var outputs = new List<int>[count];
        for (var s = 0; s < count; s++) outputs[s] = [];
        var previous = new int[count]; Array.Fill(previous, c.DecoderStart);
        var active = Enumerable.Range(0, count).ToList();
        var logits = new float[count * c.Vocab];
        for (var step = 0; ; step++)
        {
            active.RemoveAll(s => step >= maxLengths[s]);
            if (active.Count == 0) break;
            token.ThrowIfCancellationRequested();
            var rows = active.ToArray(); var m = rows.Length;
            var y = new float[m * d];
            for (var r = 0; r < m; r++) for (var j = 0; j < d; j++) y[r * d + j] = shared[previous[rows[r]] * d + j] * scale + decoderPositions[step * d + j];
            for (var l = 0; l < decoder.Length; l++)
            {
                var layer = decoder[l];
                var q = layer.Self.Q.ApplyRows(y, m);
                Parallel.For(0, m, r =>
                {
                    layer.Self.K.Apply(y.AsSpan(r * d, d), selfK[rows[r]][l].AsSpan(step * d, d));
                    layer.Self.V.Apply(y.AsSpan(r * d, d), selfV[rows[r]][l].AsSpan(step * d, d));
                });
                AddInPlace(y, layer.Self.O.ApplyRows(Attend(q, m, r => selfK[rows[r]][l], r => selfV[rows[r]][l], _ => step + 1), m)); layer.SelfNorm.Apply(y, m);
                var cq = layer.Cross!.Q.ApplyRows(y, m);
                AddInPlace(y, layer.Cross.O.ApplyRows(Attend(cq, m, r => crossK[rows[r]][l], r => crossV[rows[r]][l], r => lengths[rows[r]]), m)); layer.CrossNorm!.Apply(y, m);
                AddInPlace(y, FeedForward(layer, y, m)); layer.FinalNorm.Apply(y, m);
            }
            Parallel.For(0, (c.Vocab + 1023) / 1024, chunk =>
            {
                var end = Math.Min(c.Vocab, (chunk + 1) * 1024);
                for (var w = chunk * 1024; w < end; w++)
                {
                    var row = shared.AsSpan(w * d, d);
                    for (var r = 0; r < m; r++) logits[r * c.Vocab + w] = Dot(y.AsSpan(r * d, d), row) + logitsBias[w];
                }
            });
            for (var r = 0; r < m; r++)
            {
                var scores = logits.AsSpan(r * c.Vocab, c.Vocab);
                scores[c.Pad] = float.NegativeInfinity;
                var next = 0; var top = float.NegativeInfinity;
                for (var w = 0; w < c.Vocab; w++) if (scores[w] > top) { top = scores[w]; next = w; }
                if (next == c.Eos) { active.Remove(rows[r]); continue; }
                outputs[rows[r]].Add(next); previous[rows[r]] = next;
            }
        }
        return outputs;
    }
    private float[] FeedForward(Layer layer, float[] x, int rows)
    {
        var h = layer.Fc1.ApplyRows(x, rows);
        for (var i = 0; i < h.Length; i++) h[i] = h[i] / (1f + MathF.Exp(-h[i])); // swish (SiLU)
        return layer.Fc2.ApplyRows(h, rows);
    }
    // Multi-head scaled dot-product attention: query row r over the first counts(r) rows of keys(r) and values(r).
    private float[] Attend(float[] q, int rows, Func<int, float[]> keys, Func<int, float[]> values, Func<int, int> counts)
    {
        var d = c.D; var output = new float[rows * d]; var scaling = 1f / MathF.Sqrt(headSize);
        Parallel.For(0, rows * c.Heads, item =>
        {
            var r = item / c.Heads; var h = item % c.Heads; var offset = h * headSize;
            var k = keys(r); var v = values(r); var count = counts(r);
            var weights = new float[count]; var max = float.NegativeInfinity;
            var query = q.AsSpan(r * d + offset, headSize);
            for (var j = 0; j < count; j++) { weights[j] = Dot(query, k.AsSpan(j * d + offset, headSize)) * scaling; max = Math.Max(max, weights[j]); }
            float sum = 0; for (var j = 0; j < count; j++) { weights[j] = MathF.Exp(weights[j] - max); sum += weights[j]; }
            var target = output.AsSpan(r * d + offset, headSize);
            for (var j = 0; j < count; j++) { var wgt = weights[j] / sum; var value = v.AsSpan(j * d + offset, headSize); for (var e = 0; e < headSize; e++) target[e] += wgt * value[e]; }
        });
        return output;
    }
    private static void AddInPlace(float[] x, float[] y) { for (var i = 0; i < x.Length; i++) x[i] += y[i]; }
    internal static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var acc = Vector<float>.Zero; var i = 0; var width = Vector<float>.Count;
        for (; i <= a.Length - width; i += width) acc += new Vector<float>(a.Slice(i, width)) * new Vector<float>(b.Slice(i, width));
        var sum = Vector.Sum(acc);
        for (; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }
}
