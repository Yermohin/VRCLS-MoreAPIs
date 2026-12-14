using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NAudio.Wave;
using VRCLS.Core.Models;

namespace VRCLS.Services.Tts;

/// <summary>One text, one request. Buffer PCM until the service confirms completion.</summary>
public sealed class FlashTtsClient(HttpClient client)
{
    public const string Model = "qwen-audio-3.1-tts-flash";
    public const string Nagi = Model + "-nagi_ja";

    public async Task<byte[]> SynthesizeAsync(AppConfig config, string text, string language, CancellationToken token)
    {
        var key = config.FlashApiKey?.Trim();
        if (string.IsNullOrEmpty(key)) throw new InvalidOperationException("请在 TTS 设置中填写百炼 API 密钥。");
        var model = config.FlashModel?.Trim();
        if (string.IsNullOrEmpty(model)) throw new InvalidOperationException("请填写 TTS Model Name。");
        var voice = config.FlashVoice?.Trim();
        if (string.IsNullOrEmpty(voice) && model == Model) voice = Nagi;
        if (string.IsNullOrEmpty(voice) || (voice.StartsWith("qwen-audio-", StringComparison.Ordinal)
            && !voice.StartsWith(model + "-", StringComparison.Ordinal)))
            throw new InvalidOperationException("请填写与当前模型匹配的音色 ID。");

        var url = config.FlashBaseUrl?.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("TTS Base URL 必须是 HTTPS 地址。");
        const string route = "/services/audio/tts/SpeechSynthesizer";
        if (!url!.EndsWith(route, StringComparison.Ordinal))
            url += (uri.AbsolutePath == "/" ? "/api/v1" : "") + route;
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add("X-DashScope-SSE", "enable");
        var input = new System.Collections.Generic.Dictionary<string, object>
        {
            ["text"] = text, ["voice"] = voice, ["format"] = "pcm", ["sample_rate"] = 24000,
            ["rate"] = Math.Clamp(config.TtsSpeed, 0.5f, 2f)
        };
        var lang = (language ?? "").Trim().ToLowerInvariant().Split('-', '_', ':')[0].Trim();
        // Custom preview text has no translation metadata. Kana is a useful fallback.
        if ((lang is "" or "auto") && System.Text.RegularExpressions.Regex.IsMatch(text, @"[\u3041-\u3096\u30A1-\u30FA]"))
            lang = "ja";
        if (lang is "jp" or "japanese" or "日语") lang = "ja";
        if (lang is "zh" or "en" or "fr" or "de" or "ja" or "ko" or "ru" or "pt" or "th"
            or "id" or "vi" or "es" or "it" or "ms" or "fil" or "ar")
            input["language_hints"] = new[] { lang };
        if (lang == "ja" && config.FlashJapaneseConversation && !string.IsNullOrWhiteSpace(config.FlashJapaneseInstruction))
            input["instruction"] = config.FlashJapaneseInstruction.Trim();
        request.Content = JsonContent.Create(new { model, input });
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var hint = (int)response.StatusCode switch
            {
                401 or 403 => "请检查密钥、地域和模型权限",
                400 => "请核对音色 ID、地域和文本",
                429 => "请检查额度或稍后再试",
                _ => "请检查服务状态"
            };
            throw new InvalidOperationException($"百炼 Flash HTTP {(int)response.StatusCode}，{hint}。");
        }

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
        using var wave = new MemoryStream();
        using (var writer = new WaveFileWriter(wave, new WaveFormat(24000, 16, 1)))
        {
            bool complete = false;
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var json = line[5..].Trim();
                if (json == "[DONE]") break;
                if (json.Length == 0) continue;
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("百炼合成失败，请核对地域和音色状态。");
                if (output.TryGetProperty("audio", out var audio) && audio.ValueKind == JsonValueKind.Object &&
                    audio.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.String)
                {
                    var bytes = data.GetBytesFromBase64();
                    if (writer.Length + bytes.Length > 32 * 1024 * 1024) throw new InvalidDataException("合成音频过长。");
                    writer.Write(bytes, 0, bytes.Length);
                }
                if (output.TryGetProperty("finish_reason", out var finish) && finish.GetString() == "stop")
                {
                    complete = true;
                    break;
                }
            }
            if (!complete || writer.Length == 0 || writer.Length % 2 != 0)
                throw new InvalidDataException("百炼未返回完整音频，已跳过播放。");
        }
        return wave.ToArray();
    }
}
