using System.Net;
using System.Text.Json;
using NAudio.Wave;
using VRCLS.Core.Models;
using VRCLS.Services.Tts;

internal sealed class FlashSmoke : HttpMessageHandler
{
    private string expectedModel = FlashTtsClient.Model;
    private string expectedVoice = FlashTtsClient.Nagi;
    private string? expectedLanguage = "ja";
    private string? expectedInstruction = new AppConfig().FlashJapaneseInstruction;
    private string expectedText = "こんにちは";
    private bool truncated;
    private int calls;
    private bool delay;
    private readonly TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
    {
        calls++;
        if (delay)
        {
            waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }
        using var doc = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(token));
        var input = doc.RootElement.GetProperty("input");
        if (req.RequestUri!.AbsoluteUri != "https://example.org/api/v1/services/audio/tts/SpeechSynthesizer" ||
            req.Headers.Authorization?.Parameter != "test-key" || req.Headers.GetValues("X-DashScope-SSE").Single() != "enable" ||
            doc.RootElement.GetProperty("model").GetString() != expectedModel ||
            input.GetProperty("voice").GetString() != expectedVoice ||
            (input.TryGetProperty("language_hints", out var hints) ? hints[0].GetString() : null) != expectedLanguage ||
            (input.TryGetProperty("instruction", out var style) ? style.GetString() : null) != expectedInstruction ||
            input.GetProperty("text").GetString() != expectedText ||
            input.GetProperty("format").GetString() != "pcm" || input.GetProperty("sample_rate").GetInt32() != 24000)
            throw new Exception("Flash request mismatch");
        var body = "event:result\ndata:{\"output\":{\"audio\":{\"data\":\"AQI=\"}}}\n\n" +
                   "data: {\"output\":{\"audio\":{\"data\":\"AwQ=\"}}}\n\n";
        if (!truncated) body += "data:{\"output\":{\"finish_reason\":\"stop\"}}\n\n";
        return new(HttpStatusCode.OK) { Content = new StringContent(body) };
    }

    public static async Task RunAsync()
    {
        var handler = new FlashSmoke();
        using var http = new HttpClient(handler);
        var api = new FlashTtsClient(http);
        var cfg = new AppConfig { FlashBaseUrl = "https://example.org/api/v1/", FlashApiKey = "test-key",
            TtsEngineModeValue = TtsEngineMode.FlashApi };
        var json = JsonSerializer.Serialize(cfg);
        if (json.Contains("test-key") || JsonSerializer.Deserialize<AppConfig>(json)?.FlashApiKey != "test-key")
            throw new Exception("Flash key round trip");
        Task<byte[]> Run() => api.SynthesizeAsync(cfg, "こんにちは", "ja-JP", CancellationToken.None);
        using var reader = new WaveFileReader(new MemoryStream(await Run()));
        var data = new byte[4];
        if (reader.WaveFormat.SampleRate != 24000 || reader.Length != 4 || reader.Read(data, 0, 4) != 4 ||
            !data.SequenceEqual(new byte[]{1,2,3,4})) throw new Exception("Flash PCM mismatch");
        handler.truncated = true;
        try { await Run(); throw new Exception("Incomplete audio accepted"); } catch (InvalidDataException) { }
        cfg.FlashBaseUrl = "http://example.org";
        try { await Run(); throw new Exception("Insecure URL accepted"); } catch (InvalidOperationException) { }
        cfg.FlashBaseUrl = "https://example.org";
        cfg.FlashVoice = "qwen-audio-3.1-tts-plus-invalid";
        try { await Run(); throw new Exception("Wrong voice accepted"); } catch (InvalidOperationException) { }
        if (handler.calls != 2) throw new Exception("Unexpected retry");
        handler.truncated = false;
        handler.expectedModel = cfg.FlashModel = "qwen-audio-3.1-tts-plus";
        handler.expectedVoice = cfg.FlashVoice = cfg.FlashModel + "-test";
        foreach (var (code, hint) in new[] { ("zh-CN", "zh"), ("en_US", "en"), ("ru", "ru"), ("ja:日语", "ja"), ("auto", (string?)null) })
        {
            handler.expectedLanguage = hint;
            handler.expectedInstruction = hint == "ja" ? cfg.FlashJapaneseInstruction : null;
            handler.expectedText = code == "auto" ? "Hello" : "こんにちは";
            await api.SynthesizeAsync(cfg, handler.expectedText, code, CancellationToken.None);
        }
        handler.expectedText = "こんにちは";
        handler.expectedLanguage = "ja";
        cfg.FlashJapaneseConversation = false;
        await api.SynthesizeAsync(cfg, handler.expectedText, "auto", CancellationToken.None);
        cfg.FlashJapaneseConversation = true;
        handler.expectedInstruction = cfg.FlashJapaneseInstruction = "自然な日本語で";
        await api.SynthesizeAsync(cfg, handler.expectedText, "auto", CancellationToken.None);
        cfg.FlashModel = FlashTtsClient.Model;
        handler.delay = true;
        cfg.FlashVoice = FlashTtsClient.Nagi;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = api.SynthesizeAsync(cfg, "こんにちは", "ja", cancel.Token);
        await handler.waiting.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancel.Cancel();
        try { await pending; throw new Exception("Cancellation ignored"); } catch (OperationCanceledException) { }
        Console.WriteLine("Flash TTS smoke passed");
    }
}
