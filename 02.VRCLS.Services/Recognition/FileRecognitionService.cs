using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using VRCLS.Core.Interfaces;
using VRCLS.Core.Models;

namespace VRCLS.Services.Recognition;

// The upstream VAD sends a complete utterance to ProcessAudio. Keep one ordered
// queue per input and never write the recording or the API key to disk.
public sealed class FileRecognitionService : IRecognitionService, IDisposable
{
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(40) };
    private readonly HttpClient client;
    private readonly AppConfig config;
    private readonly string source;
    private readonly object gate = new();
    private sealed record Segment(byte[] Pcm, RecognitionSegmentInfo? Info);
    private Channel<Segment>? queue;
    private CancellationTokenSource? life;
    public FileRecognitionService(string sourceName, AppConfig settings, HttpClient? transport = null)
    {
        source = sourceName;
        config = settings;
        client = transport ?? Shared;
    }

    public event EventHandler<TranscriptionResult>? TextRecognized;
    public event EventHandler<ServiceErrorEvent>? ErrorOccurred;
    public bool IsRunning { get { lock (gate) return queue != null; } }
    public void Start()
    {
        lock (gate)
        {
            if (queue != null) return;
            var q = Channel.CreateBounded<Segment>(8);
            var cts = new CancellationTokenSource();
            queue = q;
            life = cts;
            _ = Task.Run(() => RunAsync(q, cts));
        }
    }

    public void ProcessAudio(float[] data, RecognitionSegmentInfo? info = null)
    {
        if (data.Length == 0 || !Array.Exists(data, x => Math.Abs(x) > 0.00003f)) return;
        lock (gate)
        {
            if (queue == null) return;
            if (!queue.Writer.TryWrite(new Segment(AsrAudio.Pcm(data), info)))
                queue.Writer.TryComplete(new InvalidOperationException("识别队列积压，请检查网络"));
        }
    }
    public void FinishSegment() { }
    public void Stop()
    {
        lock (gate)
        {
            queue?.Writer.TryComplete();
            queue = null;
            life?.Cancel();
            life = null;
        }
    }
    public void Dispose() => Stop();

    internal static Uri Endpoint(string address, AsrProtocol protocol)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("普通版需要 HTTPS 地址");
        var builder = new UriBuilder(uri);
        var path = builder.Path.TrimEnd('/');
        if (path.Length == 0) path = "/v1";
        var suffix = protocol == AsrProtocol.Transcriptions ? "/audio/transcriptions" : "/chat/completions";
        builder.Path = path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? path : path + suffix;
        return builder.Uri;
    }

    private static byte[] Wave(byte[] pcm)
    {
        using var buffer = new MemoryStream(44 + pcm.Length);
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8); writer.Write(36 + pcm.Length);
        writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1);
        writer.Write(16000); writer.Write(32000);
        writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(pcm.Length); writer.Write(pcm);
        return buffer.ToArray();
    }

    private static HttpContent BuildContent(AsrProtocol protocol, string model, string lang, byte[] wave)
    {
        if (protocol == AsrProtocol.Transcriptions)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(wave);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", "speech.wav");
            form.Add(new StringContent(model), "model");
            if (lang != "auto")
                form.Add(new StringContent(lang), model == "gpt-transcribe" ? "languages[]" : "language");
            return form;
        }

        var data = Convert.ToBase64String(wave);
        var content = new JsonArray();
        var audio = new JsonObject();
        var body = new JsonObject { ["model"] = model, ["stream"] = false };
        if (protocol == AsrProtocol.AudioChat)
        {
            var hint = lang == "auto" ? "" : $" The spoken language code is {lang}.";
            content.Add(new JsonObject { ["type"] = "text",
                ["text"] = "Transcribe speech verbatim. Return only the transcript in the original language." + hint });
            audio["data"] = data;
            audio["format"] = "wav";
        }
        else if (protocol == AsrProtocol.DashScopeFile)
        {
            var options = new JsonObject { ["enable_itn"] = false };
            if (lang != "auto") options["language"] = lang;
            body["asr_options"] = options;
            audio["data"] = "data:audio/wav;base64," + data;
        }
        else throw new InvalidOperationException("请选择普通识别接口格式");

        content.Add(new JsonObject { ["type"] = "input_audio", ["input_audio"] = audio });
        body["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = content });
        return new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
    }

    private async Task RunAsync(Channel<Segment> q, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await foreach (var segment in q.Reader.ReadAllAsync(token))
            {
                token.ThrowIfCancellationRequested();
                var key = config.AsrApiKey.Trim();
                var model = config.AsrModel.Trim();
                if (model.Length == 0) throw new InvalidOperationException("请填写识别模型名称");
                if (key.Length == 0) throw new InvalidOperationException("请填写识别 API Key");
                var lang = AsrAudio.LanguageCode(config.ResolveSourceLanguage(source));
                var protocol = config.RecognitionProtocol;
                using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint(config.AsrBaseUrl, protocol));
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                req.Content = BuildContent(protocol, model, lang, Wave(segment.Pcm));
                using var res = await client.SendAsync(req, token);
                if (!res.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)res.StatusCode}");
                var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(token));
                var result = protocol == AsrProtocol.Transcriptions
                    ? json?["text"] : json?["choices"]?[0]?["message"]?["content"];
                if (result == null) throw new InvalidOperationException("无法解析识别结果，请检查接口格式");
                var text = result.GetValue<string>().Trim();
                if (text.Length == 0) continue;
                lock (gate) { if (queue != q) return; }
                TextRecognized?.Invoke(this, new TranscriptionResult
                {
                    Source = source, Original = text, Text = text, IsFinal = true, Confidence = 1f,
                    SourceLanguage = lang, SegmentId = segment.Info?.SegmentId ?? 0,
                    CapturedAtUtc = segment.Info?.CapturedAtUtc ?? DateTime.UtcNow
                });
            }
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (queue != q) return;
                queue = null;
                life = null;
            }
            var reason = ex switch
            {
                OperationCanceledException => "识别请求超时",
                InvalidOperationException => ex.Message,
                _ => "录音识别请求失败"
            };
            ErrorOccurred?.Invoke(this, new ServiceErrorEvent
            {
                Code = ServiceErrorCode.RecognitionApiFailed, Exception = new Exception(reason)
            });
        }
        finally { cts.Dispose(); }
    }
}
