using System.Net;
using System.Text.Json.Nodes;
using VRCLS.Core.Models;
using VRCLS.Services.Recognition;

var shared = System.Text.Json.JsonSerializer.Deserialize<AppConfig>("""
    {
        "micSourceLanguage": "ja",
        "micTargetTranslationLanguage": "ru",
        "micTargetTranslationLanguage2": "en",
        "micTargetTranslationLanguage3": "none",
        "textSendTargetTranslationLanguage": "fr",
        "textSendTargetTranslationLanguage2": "de",
        "textSendTargetTranslationLanguage3": "ja",
        "desktopTargetTranslationLanguage": "ko",
        "photoTargetTranslationLanguage": "fr"
    }
    """)!;
if (shared.ResolvePrimaryTargetLanguage("TextSend") != "ru"
    || shared.ResolveSecondaryTargetLanguage("TextSend") != "en"
    || shared.ResolveTertiaryTargetLanguage("TextSend") != "none")
    throw new Exception("Legacy text targets overrode the shared targets");
shared.MicTargetTranslationLanguage = "de";
shared.MicTargetTranslationLanguage2 = "none";
shared.MicTargetTranslationLanguage3 = "ru";
if (!shared.ResolveEnabledTargetLanguages("TextSend").SequenceEqual(shared.ResolveEnabledTargetLanguages("Mic"))
    || shared.ResolvePrimaryTargetLanguage("TextSend") != "de"
    || shared.ResolveSourceLanguage("TextSend") != "auto"
    || shared.ResolveSourceLanguage("Mic") != "ja"
    || shared.ResolvePrimaryTargetLanguage("Desktop") != "ko"
    || shared.ResolvePrimaryTargetLanguage("Photo") != "fr")
    throw new Exception("Shared translation routing mismatch");
Console.WriteLine("Shared mic and manual translation targets passed");

await FlashSmoke.RunAsync();
await AsrOptionsSmoke.RunAsync();
await AsrRecoverySmoke.RunAsync();

foreach (var protocol in new[] { AsrProtocol.Transcriptions, AsrProtocol.AudioChat, AsrProtocol.DashScopeFile })
foreach (var channel in new[] { "Mic", "Desktop" })
{
    var config = new AppConfig
    {
        RecognitionMode = "remote", RecognitionProtocol = protocol, AsrModel = "example-model",
        MicSourceLanguage = "ja", DesktopSourceLanguage = "auto", AsrApiKey = "test-only",
        AsrBaseUrl = "https://example.invalid/custom/v1" +
            (protocol == AsrProtocol.AudioChat ? "/chat/completions" : "")
    };
    var handler = new MockHandler(protocol, channel);
    using var http = new HttpClient(handler);
    using var service = new FileRecognitionService(channel, config, http);
    var transcript = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var failed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    service.TextRecognized += (_, result) => transcript.TrySetResult(result.Text);
    service.ErrorOccurred += (_, error) => failed.TrySetResult(error.Exception?.Message ?? "");
    service.Start();
    var samples = Enumerable.Repeat(.25f, 16000).ToArray();
    service.ProcessAudio(samples);
    await Task.WhenAny(transcript.Task, failed.Task).WaitAsync(TimeSpan.FromSeconds(4));
    if (!transcript.Task.IsCompletedSuccessfully || transcript.Task.Result != "こんにちは")
        throw new Exception("Request or transcript mismatch");
    service.ProcessAudio(samples);
    var error = await failed.Task.WaitAsync(TimeSpan.FromSeconds(4));
    service.ProcessAudio(samples);
    if (!error.Contains("401") || service.IsRunning || handler.Calls != 2)
        throw new Exception("Expected a single failure and a stopped channel");
    Console.WriteLine($"PASS {protocol} {channel}");
}

sealed class MockHandler(AsrProtocol protocol, string channel) : HttpMessageHandler
{
    public int Calls;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken token)
    {
        if (++Calls == 2) return new(HttpStatusCode.Unauthorized);
        bool multipart = protocol == AsrProtocol.Transcriptions;
        string suffix = multipart ? "/audio/transcriptions" : "/chat/completions";
        if (req.RequestUri?.AbsoluteUri != "https://example.invalid/custom/v1" + suffix ||
            req.Headers.Authorization?.ToString() != "Bearer test-only") throw new Exception();
        string? lang = channel == "Mic" ? "ja" : null;
        byte[] wav;
        if (multipart)
        {
            var fields = ((MultipartFormDataContent)req.Content!).ToDictionary(
                part => part.Headers.ContentDisposition!.Name!.Trim('"'));
            if (await fields["model"].ReadAsStringAsync(token) != "example-model" ||
                (fields.TryGetValue("language", out var hint) ? await hint.ReadAsStringAsync(token) : null) != lang)
                throw new Exception();
            wav = await fields["file"].ReadAsByteArrayAsync(token);
        }
        else
        {
            var json = JsonNode.Parse(await req.Content!.ReadAsStringAsync(token))!;
            var content = json["messages"]![0]!["content"]!.AsArray();
            var audio = content.Last()!["input_audio"]!;
            var data = audio["data"]!.ToString();
            if (json["model"]!.ToString() != "example-model") throw new Exception();
            if (protocol == AsrProtocol.AudioChat)
            {
                if (audio["format"]?.ToString() != "wav" || json["asr_options"] != null ||
                    content[0]!["text"]!.ToString().Contains("code is ja") != (lang == "ja")) throw new Exception();
            }
            else
            {
                if (!data.StartsWith("data:audio/wav;base64,") ||
                    json["asr_options"]?["language"]?.ToString() != lang) throw new Exception();
                data = data.Split(',')[1];
            }
            wav = Convert.FromBase64String(data);
        }
        if (wav.Length != 32044 || BitConverter.ToInt32(wav, 24) != 16000) throw new Exception();
        return new(HttpStatusCode.OK) { Content = new StringContent(multipart
            ? """{"text":"こんにちは"}""" : """{"choices":[{"message":{"content":"こんにちは"}}]}""") };
    }
}
