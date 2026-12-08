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
    public const string FemaleVoice = "female";
    public const string MaleVoice = "male";

    private readonly HttpClient client;
    private readonly HuggingFaceSpaceWakeup omniWakeup;
    private readonly string bearerToken;
    private readonly string restartToken;
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 50 });
    private readonly ConcurrentDictionary<(string Text, string Voice), Lazy<Task<string>>> pending = new();

    public TtsService(IConfiguration config)
        : this(config, new HttpClient { Timeout = Timeout.InfiniteTimeSpan }) { }

    internal TtsService(IConfiguration config, HttpClient client)
    {
        this.client = client;
        omniWakeup = new(client, "VanModers114/East-Frisian-TTS-Test");
        bearerToken = config["TranslatorConfig:BearerToken"];
        restartToken = config["TranslatorConfig:TtsRestartToken"] ?? bearerToken;
    }

    public Task<string> SynthesizeAsync(string text, string selectedVoice)
    {
        string voice = selectedVoice is MaleVoice or "Männlich" ? MaleVoice : FemaleVoice;
        var key = (text.Trim(), voice);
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var cancellation = timeout.Token;

        string[] data = [text, voice, "standard"];
        string json = JsonConvert.SerializeObject(new { data });
        using var submission = await SendAsync(HttpMethod.Post, OmniEndpoint, "application/json", cancellation, json);
        string eventId;
        if (submission.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            await omniWakeup.EnsureRunningAsync(restartToken, cancellation);
            using var retry = await SendAsync(HttpMethod.Post, OmniEndpoint, "application/json", cancellation, json);
            eventId = await ReadEventIdAsync(retry, cancellation);
        }
        else
        {
            eventId = await ReadEventIdAsync(submission, cancellation);
        }

        var results = new Uri($"{OmniEndpoint}/{Uri.EscapeDataString(eventId)}");
        using var stream = await SendAsync(HttpMethod.Get, results, "text/event-stream", cancellation);
        stream.EnsureSuccessStatusCode();
        string result = await ReadCompletedEventAsync(stream.Content, cancellation);
        string url = JArray.Parse(result).First?["url"]?.ToString();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var file) || file.GetLeftPart(UriPartial.Authority) != OmniEndpoint.GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("The TTS Space returned an invalid audio URL.");

        using var download = await SendAsync(HttpMethod.Get, file, "audio/wav", cancellation);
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
        CancellationToken cancellation, string json = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(bearerToken))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        request.Headers.Accept.ParseAdd(accept);
        if (json != null)
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
    }

    public void Dispose()
    {
        cache.Dispose();
        client.Dispose();
    }
}
