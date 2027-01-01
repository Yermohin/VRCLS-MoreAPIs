using System.Net;
using System.Text.Json.Nodes;
using VRCLS.Core.Models;
using VRCLS.Services.Recognition;

internal static class AsrOptionsSmoke
{
    public static async Task RunAsync()
    {
        foreach (var bad in new[] { "{", "[]", """{"diarization_enabled":"true"}""" })
        {
            try { AsrRequestOptions.Parse(bad); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("Invalid recognition options accepted");
        }

        foreach (bool? enabled in new bool?[] { true, false, null })
        {
            var config = new AppConfig
            {
                AsrModel = "qwen-audio-4-asr", RecognitionProtocol = AsrProtocol.DashScopeFile,
                AsrBaseUrl = "https://example.invalid/compatible-mode/v1", AsrApiKey = "test-only",
                DesktopSourceLanguage = "ru",
                AsrExtraBody = enabled == null ? "" : new JsonObject { ["diarization_enabled"] = enabled }.ToJsonString()
            };
            using var client = new HttpClient(new Handler(enabled));
            using var service = new FileRecognitionService("Desktop", config, client);
            var done = new TaskCompletionSource<TranscriptionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            service.TextRecognized += (_, result) => done.TrySetResult(result);
            service.ErrorOccurred += (_, error) => done.TrySetException(error.Exception!);
            service.Start();
            service.ProcessAudio(Enumerable.Repeat(.2f, 1600).ToArray());
            var turn = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (turn.Text != "Привет" || turn.SpeakerId != (enabled == true ? "?" : null))
                throw new Exception("Unexpected speaker metadata");
        }
        Console.WriteLine("PASS recognition Extra Body validation and Qwen4 on/off/blank");
    }

    private sealed class Handler(bool? enabled) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            var fields = body["parameters"]!.AsObject();
            if (request.RequestUri!.AbsolutePath != "/api/v1/services/aigc/multimodal-generation/generation"
                || body["diarization_enabled"] != null || fields.ContainsKey("diarization_enabled") != enabled.HasValue
                || fields["diarization_enabled"]?.GetValue<bool>() != enabled
                || fields["format"]?.ToString() != "wav" || fields["language_hints"]?[0]?.ToString() != "ru")
                throw new Exception("Unexpected Qwen4 request");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"sentences":[{"speaker_id":0,"text":"Привет","begin_time":0,"end_time":100}]}""")
            };
        }
    }
}
