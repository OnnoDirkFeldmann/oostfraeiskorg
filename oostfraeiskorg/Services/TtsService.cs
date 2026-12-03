using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace oostfraeiskorg.Services;

public sealed class TtsService : IDisposable
{
    private static readonly Uri OmniEndpoint = new("https://vanmoders114-east-frisian-tts-test.hf.space/gradio_api/call/speak");
    private static readonly Uri PiperEndpoint = new("https://vanmoders114-east-frisian-tts.hf.space/gradio_api/call/predict");
    private const string PiperVoice = "piper";
    public const string FemaleVoice = "female";
    public const string MaleVoice = "male";

    private readonly HttpClient client;
    private readonly HuggingFaceSpaceWakeup omniWakeup;
    private readonly HuggingFaceSpaceWakeup piperWakeup;
    private readonly string bearerToken;
    private readonly string restartToken;
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 50 });
    private readonly ConcurrentDictionary<(string Text, string Voice), Lazy<Task<string>>> pending = new();
    private long omniRetryAfterTicks;

    public record SpeechAudio(string DataUrl, bool UsingFallback);
    public bool OmniEnabled { get; }

    public TtsService(IConfiguration config)
        : this(config, new HttpClient { Timeout = Timeout.InfiniteTimeSpan }) { }

    internal TtsService(IConfiguration config, HttpClient client)
    {
        this.client = client;
        omniWakeup = new(client, "VanModers114/East-Frisian-TTS-Test");
        piperWakeup = new(client, "VanModers114/East_Frisian_TTS");
        bearerToken = config["TranslatorConfig:BearerToken"];
        restartToken = config["TranslatorConfig:TtsRestartToken"] ?? bearerToken;
        OmniEnabled = config.GetValue("TranslatorConfig:EnableOmniVoiceTts", true);
    }

    public async Task<SpeechAudio> SynthesizeAsync(string text, string selectedVoice)
    {
        text = text.Trim();
        string voice = selectedVoice is MaleVoice or "Männlich" ? MaleVoice : FemaleVoice;
        if (OmniEnabled)
        {
            if (cache.TryGetValue((text, voice), out string cached))
                return new(cached, false);

            if (DateTime.UtcNow.Ticks >= Interlocked.Read(ref omniRetryAfterTicks))
            {
                try
                {
                    return new(await GetAudioAsync(text, voice), false);
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or
                    TimeoutException or InvalidOperationException or JsonException or IOException)
                {
                    Interlocked.Exchange(ref omniRetryAfterTicks, DateTime.UtcNow.AddMinutes(1).Ticks);
                    Console.WriteLine($"OmniVoice TTS unavailable ({ex.GetType().Name}). Using Piper for one minute.");
                }
            }
        }

        return new(await GetAudioAsync(text, PiperVoice), OmniEnabled);
    }

    private Task<string> GetAudioAsync(string text, string voice)
    {
        var key = (text, voice);
        if (cache.TryGetValue(key, out string audio))
            return Task.FromResult(audio);

        return pending.GetOrAdd(key, k => new(() => FetchAndCacheAsync(k))).Value;
    }

    private async Task<string> FetchAndCacheAsync((string Text, string Voice) key)
    {
        try
        {
            if (cache.TryGetValue(key, out string audio))
                return audio;

            audio = await FetchAudioAsync(key.Text, key.Voice);
            return cache.Set(key, audio, new MemoryCacheEntryOptions { Size = 1 });
        }
        finally
        {
            pending.TryRemove(key, out _);
        }
    }

    private async Task<string> FetchAudioAsync(string text, string voice)
    {
        bool piper = voice == PiperVoice;
        Uri endpoint = piper ? PiperEndpoint : OmniEndpoint;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(piper ? 300 : 25));
        var cancellation = timeout.Token;
        if (piper)
            await piperWakeup.EnsureRunningAsync(restartToken, cancellation);

        string[] data = piper ? [text] : [text, voice, "standard"];
        string json = JsonConvert.SerializeObject(new { data });
        using var submission = await SendAsync(HttpMethod.Post, endpoint, "application/json", piper, cancellation, json);
        string eventId;
        if (!piper && submission.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            await omniWakeup.EnsureRunningAsync(restartToken, cancellation);
            using var retry = await SendAsync(HttpMethod.Post, endpoint, "application/json", false, cancellation, json);
            eventId = await ReadEventIdAsync(retry, cancellation);
        }
        else
        {
            eventId = await ReadEventIdAsync(submission, cancellation);
        }

        var results = new Uri($"{endpoint}/{Uri.EscapeDataString(eventId)}");
        using var stream = await SendAsync(HttpMethod.Get, results, "text/event-stream", piper, cancellation);
        stream.EnsureSuccessStatusCode();
        string result = await ReadCompletedEventAsync(stream.Content, cancellation);
        string url = JArray.Parse(result).First?["url"]?.ToString();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var file) || file.GetLeftPart(UriPartial.Authority) != endpoint.GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("The TTS Space returned an invalid audio URL.");

        using var download = await SendAsync(HttpMethod.Get, file, "audio/wav", piper, cancellation);
        download.EnsureSuccessStatusCode();
        byte[] wav = await download.Content.ReadAsByteArrayAsync(cancellation);
        if (wav.Length < 12 || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidOperationException("The TTS Space returned a file other than WAV.");
        return $"data:audio/wav;base64,{Convert.ToBase64String(wav)}";
    }

    private static async Task<string> ReadEventIdAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cancellation);
        return JObject.Parse(json)["event_id"]?.ToString()
            ?? throw new InvalidOperationException("The TTS Space returned no event ID.");
    }

    private static async Task<string> ReadCompletedEventAsync(HttpContent content, CancellationToken cancellation)
    {
        using var reader = new StreamReader(await content.ReadAsStreamAsync(cancellation));
        string eventType = "";
        while (await reader.ReadLineAsync(cancellation) is string line)
        {
            if (line.StartsWith("event:", StringComparison.Ordinal))
                eventType = line[6..].Trim();
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (eventType == "complete")
                    return line[5..].Trim();
                if (eventType == "error")
                    throw new InvalidOperationException("The TTS Space reported an inference error.");
            }
        }
        throw new InvalidOperationException("The TTS result stream ended before completion.");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, string accept,
        bool retry, CancellationToken cancellation, string json = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            TimeSpan delay = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(attempt, 4)));
            using var request = new HttpRequestMessage(method, url);
            if (!string.IsNullOrWhiteSpace(bearerToken))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            request.Headers.Accept.ParseAdd(accept);
            if (json != null)
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            try
            {
                var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
                if (!retry || response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
                    HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or
                    HttpStatusCode.GatewayTimeout))
                    return response;

                using (response)
                {
                    var retryAfter = response.Headers.RetryAfter;
                    TimeSpan? wait = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow;
                    if (wait is TimeSpan positive && positive > TimeSpan.Zero)
                        delay = TimeSpan.FromSeconds(Math.Min(positive.TotalSeconds, 20));
                }
            }
            catch (HttpRequestException) when (retry) { }

            await Task.Delay(delay, cancellation);
        }
    }

    public void Dispose()
    {
        cache.Dispose();
        client.Dispose();
    }
}
