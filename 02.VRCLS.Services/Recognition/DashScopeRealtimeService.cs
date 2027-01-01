using System;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using VRCLS.Core.Models;
using VRCLS.Core.Interfaces;

namespace VRCLS.Services.Recognition;
public sealed class DashScopeRealtimeService : IRecognitionService, IDisposable
{

    readonly AppConfig config;

    internal static Uri Endpoint(string address, string model)
    {
        if (string.IsNullOrWhiteSpace(model)) throw new ArgumentException("请填写识别模型名称");
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != "wss" || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("请填写 wss:// 开头的实时识别地址");
        var builder = new UriBuilder(uri);
        if (builder.Path == "/") builder.Path = "/api-ws/v1/realtime";
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        query["model"] = model.Trim();
        builder.Query = query.ToString();
        return builder.Uri;
    }

    readonly string source;
    public DashScopeRealtimeService(string sourceName, AppConfig settings)
    {
        source = sourceName; config = settings;
    }

    public event EventHandler<TranscriptionResult>? TextRecognized;
    public event EventHandler<ServiceErrorEvent>? ErrorOccurred;
    readonly object gate = new();
    Channel<byte[]>? queue;
    RecognitionSegmentInfo? segment;
    public bool IsRunning
    {
        get
        {
            lock (gate)
                return queue != null;
        }
    }

    public void Start()
    {
        lock (gate)
        {
            if (queue != null)
                return;
            var q = Channel.CreateBounded<byte[]>(180);
            queue = q;
            workerStarted = false;
        }
    }

    bool workerStarted;
    public void ProcessAudio(float[] data, RecognitionSegmentInfo? info = null)
    {
        lock (gate)
        {
            if (queue == null || data.Length == 0)
                return;
            if (!workerStarted)
            {
                workerStarted = true;
                var q = queue;
                _ = Task.Run(() => Run(q));
            }

            segment = info;
            if (!queue.Writer.TryWrite(AsrAudio.Pcm(data)))
                queue.Writer.TryComplete(new Exception("发送队列积压，请重启该通道"));
        }
    }

    public void FinishSegment()
    {
    }

    public void Stop()
    {
        lock (gate)
        {
            queue?.Writer.TryComplete();
            queue = null;
            segment = null;
        }
    }

    public void Dispose() => Stop();
    static string Id() => "event_" + Guid.NewGuid().ToString("N");
    static async Task Send(ClientWebSocket ws, object data, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(10000);
        await ws.SendAsync(new ArraySegment<byte>(JsonSerializer.SerializeToUtf8Bytes(data)), WebSocketMessageType.Text, true, timeout.Token);
    }

    static async Task<JsonNode> Read(ClientWebSocket ws, CancellationToken token)
    {
        var bytes = new byte[8192];
        using var m = new MemoryStream();
        while (true)
        {
            var r = await ws.ReceiveAsync(new ArraySegment<byte>(bytes), token);
            if (r.MessageType == WebSocketMessageType.Close)
                throw new Exception("连接已关闭");
            m.Write(bytes, 0, r.Count);
            if (m.Length > 1048576)
                throw new Exception("响应过大");
            if (r.EndOfMessage)
                break;
        }

        var j = JsonNode.Parse(m.ToArray())!;
        var type = j["type"]?.ToString() ?? "";
        if (type == "error" || type.EndsWith(".failed"))
            throw new Exception(j["error"]?["code"]?.ToString() ?? "识别请求失败");
        return j;
    }

    internal static TranscriptionResult? Parse(JsonNode j, string src, RecognitionSegmentInfo? info)
    {
        var type = j["type"]?.ToString();
        bool final = type == "conversation.item.input_audio_transcription.completed";
        if (!final && type != "conversation.item.input_audio_transcription.text")
            return null;
        string text = (final ? j["transcript"]?.ToString() : j["text"]?.ToString() + j["stash"]?.ToString())?.Trim() ?? "";
        if (text.Length == 0)
            return null;
        return new TranscriptionResult
        {
            Source = src,
            Original = text,
            Text = text,
            IsFinal = final,
            SourceLanguage = j["language"]?.ToString() ?? "auto",
            Confidence = 1f,
            SegmentId = info?.SegmentId ?? 0,
            CapturedAtUtc = info?.CapturedAtUtc ?? DateTime.UtcNow
        };
    }

    internal static JsonObject SessionUpdate(string language, string? extraBody = null)
    {
        var session = new JsonObject
        {
            ["input_audio_format"] = "pcm",
            ["sample_rate"] = 16000,
            ["turn_detection"] = new JsonObject
            {
                ["type"] = "server_vad", ["threshold"] = 0.2, ["silence_duration_ms"] = 500
            }
        };
        if (language != "auto")
            session["input_audio_transcription"] = new JsonObject { ["language"] = language };
        AsrRequestOptions.Merge(session, AsrRequestOptions.Parse(extraBody));
        return new JsonObject { ["event_id"] = Id(), ["type"] = "session.update", ["session"] = session };
    }

    async Task Run(Channel<byte[]> q)
    {
        using var life = new CancellationTokenSource();
        var ct = life.Token;
        using var ws = new ClientWebSocket();
        Task? receiver = null;
        var secret = config.AsrApiKey.Trim();
        try
        {
            if (secret.Length == 0) throw new ArgumentException("请在设置 → 语音识别填写 API Key");
            ws.Options.SetRequestHeader("Authorization", "Bearer " + secret);
            ws.Options.SetRequestHeader("OpenAI-Beta", "realtime=v1");
            life.CancelAfter(15000);
            await ws.ConnectAsync(Endpoint(config.AsrBaseUrl, config.AsrModel), ct);
            var language = AsrAudio.LanguageCode(config.ResolveSourceLanguage(source));
            await Send(ws, SessionUpdate(language, config.AsrExtraBody), ct);
            while ((await Read(ws, ct))["type"]?.ToString() != "session.updated")
            {
            }

            life.CancelAfter(Timeout.Infinite);
            RecognitionSegmentInfo? captured = null;
            async Task Receive()
            {
                while (true)
                {
                    var j = await Read(ws, ct);
                    if (j["type"]?.ToString() == "session.finished")
                        return;
                    RecognitionSegmentInfo? info;
                    lock (gate)
                    {
                        if (queue == q)
                            captured = segment;
                        info = captured;
                    }

                    if (language != "auto") j["language"] = language;
                    var result = Parse(j, source, info);
                    if (result != null)
                        TextRecognized?.Invoke(this, result);
                }
            }

            receiver = Receive();
            using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            int silence = 0;
            while (await tick.WaitForNextTickAsync(ct))
            {
                if (receiver.IsCompleted)
                {
                    await receiver;
                    throw new Exception("会话结束");
                }

                if (q.Reader.Completion.IsCompleted)
                {
                    await q.Reader.Completion;
                    break;
                }

                using var chunk = new MemoryStream();
                while (chunk.Length < 12800 && q.Reader.TryRead(out var data))
                    chunk.Write(data);
                lock (gate)
                {
                    if (queue == q)
                        captured = segment;
                    else
                        break;
                }

                if (chunk.Length > 0)
                    silence = 0;
                else if (++silence <= 2 || silence > 16)
                    continue;
                var pcm = chunk.Length > 0 ? chunk.ToArray() : new byte[3200];
                await Send(ws, new { event_id = Id(), type = "input_audio_buffer.append", audio = Convert.ToBase64String(pcm) }, ct);
            }

            life.CancelAfter(3000);
            await Send(ws, new { event_id = Id(), type = "session.finish" }, ct);
            await receiver;
        }
        catch (Exception ex)
        {
            lock (gate)
            {
                if (queue != q)
                    return;
                queue = null;
            }

            var reason = ex is OperationCanceledException ? "连接超时" : secret.Length == 0 ? ex.Message : ex.Message.Replace(secret, "***");
            // An API rejection must not enter the audio device restart loop.
            ErrorOccurred?.Invoke(this, new ServiceErrorEvent { Code = ServiceErrorCode.RecognitionApiFailed, Exception = new Exception(reason) });
        }
        finally
        {
            life.Cancel();
            ws.Abort();
            if (receiver != null)
                try
                {
                    await receiver;
                }
                catch
                {
                }
        }
    }

}
