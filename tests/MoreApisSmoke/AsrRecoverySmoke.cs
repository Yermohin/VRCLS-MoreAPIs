using System.Net;
using VRCLS.Core.Models;
using VRCLS.Services.Recognition;

internal static class AsrRecoverySmoke
{
    public static async Task RunAsync()
    {
        await Check([400, 400, 200, 400, 200], 5, 2, null);
        await Check([400, 400, 400], 3, 0, "InvalidAudio");
        await Check([403], 1, 0, "403");
        await Check([503, 200], 1, 1, null);
        await Check([0, -1, 200], 3, 1, null);
        Console.WriteLine("PASS ASR recovery, consecutive errors, forbidden, retry and timeout");
    }

    private static async Task Check(int[] statuses, int segments, int expected, string? reason)
    {
        var config = new AppConfig
        {
            AsrModel = "qwen-audio-4-asr", RecognitionProtocol = AsrProtocol.DashScopeFile,
            AsrBaseUrl = "https://example.invalid/compatible-mode/v1", AsrApiKey = "test-only",
            AsrExtraBody = """{"diarization_enabled":true}"""
        };
        var handler = new Handler(statuses);
        using var http = new HttpClient(handler);
        using var service = new FileRecognitionService("Desktop", config, http);
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int count = 0;
        service.TextRecognized += (_, _) => { if (++count == expected) done.TrySetResult(null); };
        service.ErrorOccurred += (_, e) => done.TrySetResult(e.Exception?.Message ?? "error");
        service.Start();
        for (int i = 0; i < segments; i++) service.ProcessAudio([.25f, .5f]);
        var error = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (count != expected || handler.Calls != statuses.Length || service.IsRunning != (reason == null)
            || (reason == null ? error != null : error?.Contains(reason) != true) || error?.Contains("private") == true)
            throw new Exception($"ASR recovery mismatch: {count}, {handler.Calls}, {error}");
    }

    private sealed class Handler(int[] statuses) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            int status = statuses[Calls++];
            if (status == 0) throw new TaskCanceledException();
            if (status == -1) throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)
            {
                Content = new StringContent(status == 200 ? """{"output":{"text":"ok"}}"""
                    : """{"code":"InvalidAudio","message":"private"}""")
            });
        }
    }
}
