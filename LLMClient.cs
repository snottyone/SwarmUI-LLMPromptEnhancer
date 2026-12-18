using Newtonsoft.Json.Linq;
using SwarmUI.Utils;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace LLMPromptEnhancerExtension;

/// <summary>Talks to an OpenAI-compatible chat API (LM Studio, Ollama's /v1, OpenRouter, others).</summary>
public static class LLMClient
{
    /// <summary>Shared HTTP client; timeouts are per request.</summary>
    public static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Removes reasoning blocks some local models put before the answer.</summary>
    public static readonly Regex ThinkRegex = new(@"<(think|thinking|reasoning)>.*?</\1>", RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    /// <summary>Builds a request with the provider's headers.</summary>
    public static HttpRequestMessage MakeRequest(HttpMethod method, ProviderSettings ps, string path)
    {
        HttpRequestMessage request = new(method, $"{ps.URL.TrimEnd('/')}/{path}");
        if (!string.IsNullOrEmpty(ps.APIKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ps.APIKey);
        }
        // OpenRouter asks apps to name themselves (optional); generic, no user data.
        request.Headers.TryAddWithoutValidation("X-Title", "SwarmUI LLM Prompt Enhancer");
        return request;
    }

    /// <summary>Reads an error message out of a failed response.</summary>
    public static string ErrorText(int status, string body)
    {
        string message = body ?? "";
        try
        {
            JObject json = JObject.Parse(body);
            JToken err = json["error"];
            message = err is JObject eo ? (eo["message"]?.ToString() ?? eo.ToString()) : (err?.ToString() ?? body);
        }
        catch (Exception)
        {
        }
        if (message.Length > 300)
        {
            message = message[..300] + "...";
        }
        return $"HTTP {status}: {message}";
    }

    /// <summary>Lists the model IDs the server offers.</summary>
    public static async Task<List<string>> ListModels(ProviderSettings ps, int timeoutSeconds)
    {
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 30)));
        using HttpRequestMessage request = MakeRequest(HttpMethod.Get, ps, "models");
        using HttpResponseMessage response = await Client.SendAsync(request, cts.Token);
        string body = await response.Content.ReadAsStringAsync(cts.Token);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(ErrorText((int)response.StatusCode, body));
        }
        JObject json = JObject.Parse(body);
        List<string> models = [];
        if (json["data"] is JArray data)
        {
            foreach (JToken m in data)
            {
                string id = m["id"]?.ToString();
                if (!string.IsNullOrWhiteSpace(id))
                {
                    models.Add(id);
                }
            }
        }
        models.Sort(StringComparer.OrdinalIgnoreCase);
        return models;
    }

    /// <summary>The server's address without the OpenAI '/v1' part (LM Studio's and Ollama's own APIs live there).</summary>
    public static string RootURL(ProviderSettings ps)
    {
        return Regex.Replace(ps.URL.TrimEnd('/'), "/v1$", "", RegexOptions.IgnoreCase);
    }

    /// <summary>Sends one request to the server's own API; returns the JSON answer, or null when it fails.</summary>
    public static async Task<JObject> NativeRequest(ProviderSettings ps, HttpMethod method, string path, JObject body, int timeoutSeconds)
    {
        try
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(timeoutSeconds));
            using HttpRequestMessage request = new(method, $"{RootURL(ps)}/{path}");
            if (!string.IsNullOrEmpty(ps.APIKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ps.APIKey);
            }
            if (body is not null)
            {
                request.Content = new StringContent(body.ToString(), System.Text.Encoding.UTF8, "application/json");
            }
            using HttpResponseMessage response = await Client.SendAsync(request, cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }
            return JObject.Parse(await response.Content.ReadAsStringAsync(cts.Token));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Makes the chosen model the only LLM LM Studio has loaded: unloads every other LLM, then loads the chosen one
    /// (owner 2026-11-26: 'it should CHANGE the model, not load an additional one'). Embedding models are left alone.
    /// Returns what was done, or null when the server isn't LM Studio (no /api/v1/models).</summary>
    public static async Task<string> SwitchLMStudioModel(ProviderSettings ps)
    {
        JObject list = await NativeRequest(ps, HttpMethod.Get, "api/v1/models", null, 5);
        if (list?["models"] is not JArray models || string.IsNullOrWhiteSpace(ps.Model))
        {
            return null;
        }
        JToken target = models.FirstOrDefault(m => string.Equals(m["key"]?.ToString(), ps.Model, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return $"LM Studio has no model '{ps.Model}'";
        }
        List<string> done = [];
        foreach (JToken m in models)
        {
            if (m == target || m["type"]?.ToString() != "llm" || m["loaded_instances"] is not JArray instances)
            {
                continue;
            }
            foreach (JToken instance in instances)
            {
                string id = instance["id"]?.ToString();
                if (string.IsNullOrEmpty(id))
                {
                    continue;
                }
                JObject unloaded = await NativeRequest(ps, HttpMethod.Post, "api/v1/models/unload", new JObject() { ["instance_id"] = id }, 60);
                done.Add(unloaded is null ? $"could not unload {id}" : $"unloaded {id}");
            }
        }
        if (target["loaded_instances"] is JArray loaded && loaded.Count > 0)
        {
            done.Add($"{ps.Model} was already loaded");
        }
        else
        {
            // LM Studio uses the model's own load settings (context, MTP, reasoning) as set there.
            JObject result = await NativeRequest(ps, HttpMethod.Post, "api/v1/models/load", new JObject() { ["model"] = target["key"]?.ToString() }, 600);
            done.Add(result is null ? $"could not load {ps.Model}" : $"loaded {ps.Model} in {result.Value<double?>("load_time_seconds") ?? 0:0} s");
        }
        return "LM Studio: " + string.Join(", ", done);
    }

    /// <summary>Size, parameter count, quant and vision per model ID ('13.5 GB · 24B · Q4_K_S', '... · vision'), from the server's own model list:
    /// LM Studio's /api/v1/models or Ollama's /api/tags. Empty when the server has neither (OpenRouter, others) - never throws.</summary>
    public static async Task<Dictionary<string, string>> ModelLabels(ProviderSettings ps)
    {
        Dictionary<string, string> labels = new(StringComparer.OrdinalIgnoreCase);
        string root = RootURL(ps);
        foreach (string path in new[] { "api/v1/models", "api/tags" })
        {
            try
            {
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
                using HttpRequestMessage request = new(HttpMethod.Get, $"{root}/{path}");
                if (!string.IsNullOrEmpty(ps.APIKey))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ps.APIKey);
                }
                using HttpResponseMessage response = await Client.SendAsync(request, cts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }
                JObject json = JObject.Parse(await response.Content.ReadAsStringAsync(cts.Token));
                if (json["models"] is not JArray list)
                {
                    continue;
                }
                foreach (JToken m in list)
                {
                    // LM Studio: key, size_bytes, params_string, quantization.name - Ollama: name, size, details.parameter_size / quantization_level
                    string id = (m["key"] ?? m["name"] ?? m["model"])?.ToString();
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }
                    long bytes = (long?)(m["size_bytes"] ?? m["size"]) ?? 0;
                    JToken quantToken = m["quantization"];
                    string quant = (quantToken is JObject qo ? qo["name"]?.ToString() : quantToken?.ToString()) ?? m["details"]?["quantization_level"]?.ToString();
                    string parameters = (m["params_string"] ?? m["details"]?["parameter_size"])?.ToString();
                    List<string> parts = [];
                    if (bytes > 0)
                    {
                        parts.Add($"{bytes / 1e9:0.0} GB");
                    }
                    if (!string.IsNullOrWhiteSpace(parameters))
                    {
                        parts.Add(parameters);
                    }
                    if (!string.IsNullOrWhiteSpace(quant))
                    {
                        parts.Add(quant);
                    }
                    // LM Studio: capabilities.vision (Ollama's list doesn't say)
                    if (m["capabilities"] is JObject caps && caps["vision"]?.Type == JTokenType.Boolean && (bool)caps["vision"])
                    {
                        parts.Add("vision");
                    }
                    if (parts.Count > 0)
                    {
                        labels[id] = string.Join(" · ", parts);
                    }
                }
                if (labels.Count > 0)
                {
                    return labels;
                }
            }
            catch (Exception)
            {
                // Not this kind of server; the plain names are shown.
            }
        }
        return labels;
    }

    /// <summary>The model's architecture as LM Studio reports it (/api/v0/models 'arch', eg 'mistral3', 'gemma3'); null when unknown.</summary>
    public static async Task<string> ModelArch(ProviderSettings ps)
    {
        if (string.IsNullOrWhiteSpace(ps.Model))
        {
            return null;
        }
        JObject list = await NativeRequest(ps, HttpMethod.Get, "api/v0/models", null, 3);
        if (list?["data"] is not JArray data)
        {
            return null;
        }
        JToken m = data.FirstOrDefault(x => string.Equals(x["id"]?.ToString(), ps.Model, StringComparison.OrdinalIgnoreCase));
        return m?["arch"]?.ToString();
    }

    /// <summary>Temperature range for the bottom bar: by model family (arch, else the model name) when that option is on - Mistral 0.2-1.0, Gemma 0.5-1.5 -
    /// otherwise, and for other families, the Setup range.</summary>
    public static async Task<(double Low, double High, string Family)> TempRange(EnhancerSettings settings)
    {
        if (settings.RangeByFamily)
        {
            ProviderSettings ps = settings.Current;
            string arch = await ModelArch(ps);
            string probe = (string.IsNullOrWhiteSpace(arch) ? ps.Model : arch).ToLowerInvariant();
            if (probe.Contains("mistral") || probe.Contains("magistral") || probe.Contains("ministral"))
            {
                return (0.2, 1.0, "Mistral");
            }
            if (probe.Contains("gemma"))
            {
                return (0.5, 1.5, "Gemma");
            }
        }
        return (settings.TempLow, settings.TempHigh, null);
    }

    /// <summary>Extras of one request: a picture for the model to look at, whether the answer's blank lines are part of it, a lower bound for the answer length.</summary>
    /// <param name="ImageDataUrl">'data:image/jpeg;base64,...' sent with the first user turn, or null.</param>
    /// <param name="KeepLayout">Keep the answer's line breaks and blank lines (H3's three parts); otherwise the answer becomes one paragraph.</param>
    /// <param name="MinTokens">The answer may be at least this long, whatever 'Max answer length' says (0 = no bound).</param>
    public record RequestExtras(string ImageDataUrl = null, bool KeepLayout = false, int MinTokens = 0);

    /// <summary>Sends one chat request and returns the cleaned answer text.</summary>
    public static Task<string> Complete(EnhancerSettings settings, string system, string user, double temperature, CancellationToken cancel, RequestExtras extras = null)
    {
        return Complete(settings, system, [user], temperature, cancel, extras);
    }

    /// <summary>Whether LM Studio says the model can read pictures: true/false, or null when the server doesn't say (not LM Studio, or no answer).</summary>
    public static async Task<bool?> ModelHasVision(ProviderSettings ps)
    {
        JObject list = await NativeRequest(ps, HttpMethod.Get, "api/v1/models", null, 5);
        if (list?["models"] is not JArray models)
        {
            return null;
        }
        JToken m = models.FirstOrDefault(x => string.Equals(x["key"]?.ToString(), ps.Model, StringComparison.OrdinalIgnoreCase));
        if (m?["capabilities"] is JObject caps && caps["vision"]?.Type == JTokenType.Boolean)
        {
            return (bool)caps["vision"];
        }
        return null;
    }

    /// <summary>Sends one chat request and returns the cleaned answer text.</summary>
    /// <param name="turns">The conversation after the instruction: user, assistant, user, ... (always an odd count, ending with a user turn).</param>
    public static async Task<string> Complete(EnhancerSettings settings, string system, IList<string> turns, double temperature, CancellationToken cancel, RequestExtras extras = null)
    {
        extras ??= new();
        ProviderSettings ps = settings.Current;
        if (string.IsNullOrWhiteSpace(ps.Model))
        {
            throw new InvalidOperationException($"no model chosen for {EnhancerSettings.ProviderNames.GetValueOrDefault(settings.Provider, settings.Provider)} - set one on the 'LLM Prompt Enhancer' tab");
        }
        if (extras.ImageDataUrl is not null && await ModelHasVision(ps) == false)
        {
            throw new InvalidOperationException($"the model '{ps.Model}' can't read pictures (LM Studio shows no vision for it) - H3 needs one that can, to see the start picture");
        }
        JArray messages = [new JObject() { ["role"] = "system", ["content"] = system }];
        for (int t = 0; t < turns.Count; t++)
        {
            JToken content = turns[t];
            if (t == 0 && extras.ImageDataUrl is not null)
            {
                content = new JArray()
                {
                    new JObject() { ["type"] = "text", ["text"] = turns[t] },
                    new JObject() { ["type"] = "image_url", ["image_url"] = new JObject() { ["url"] = extras.ImageDataUrl } }
                };
            }
            messages.Add(new JObject() { ["role"] = t % 2 == 0 ? "user" : "assistant", ["content"] = content });
        }
        JObject payload = new()
        {
            ["model"] = ps.Model,
            ["messages"] = messages,
            ["temperature"] = temperature,
            ["max_tokens"] = Math.Max(settings.MaxTokens, extras.MinTokens),
            ["stream"] = false
        };
        if (settings.MinP > 0)
        {
            payload["min_p"] = settings.MinP;
        }
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        cts.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        using HttpRequestMessage request = MakeRequest(HttpMethod.Post, ps, "chat/completions");
        request.Content = new StringContent(payload.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await Client.SendAsync(request, cts.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new InvalidOperationException($"no answer from {ps.URL} within {settings.TimeoutSeconds} seconds");
        }
        catch (HttpRequestException ex)
        {
            throw new InvalidOperationException($"cannot reach {ps.URL} ({ex.Message})");
        }
        using (response)
        {
            string body = await response.Content.ReadAsStringAsync(cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(ErrorText((int)response.StatusCode, body));
            }
            JObject json = JObject.Parse(body);
            if (json["error"] is not null && json["choices"] is null)
            {
                throw new InvalidOperationException(ErrorText(200, body));
            }
            string content = json["choices"]?[0]?["message"]?["content"]?.ToString() ?? "";
            string cleaned = Clean(content, extras.KeepLayout);
            string finish = json["choices"]?[0]?["finish_reason"]?.ToString();
            if (cleaned.Length == 0)
            {
                throw new InvalidOperationException(finish == "length"
                    ? $"the model used up all {Math.Max(settings.MaxTokens, extras.MinTokens)} tokens without an answer (a thinking model? raise 'Max answer length')"
                    : "the model gave an empty answer");
            }
            // An H3 prompt cut off in the middle would go to the video without its sound part.
            if (extras.KeepLayout && finish == "length")
            {
                throw new InvalidOperationException($"the answer was cut off at {Math.Max(settings.MaxTokens, extras.MinTokens)} tokens - raise 'Max answer length' in Setup");
            }
            return cleaned;
        }
    }

    /// <summary>Strips reasoning blocks, code fences, quotes and "Here is ..." intros from an answer.</summary>
    /// <param name="keepLayout">Keep line breaks and blank lines (H3's layout); otherwise blank lines are joined into one paragraph.</param>
    public static string Clean(string content, bool keepLayout = false)
    {
        string text = ThinkRegex.Replace(content ?? "", "");
        // An unclosed think block (cut off answer) - take what comes after a closing tag, if any.
        int closeThink = text.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
        if (closeThink >= 0)
        {
            text = text[(closeThink + "</think>".Length)..];
        }
        else if (text.TrimStart().StartsWith("<think>", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        text = text.Trim();
        text = Regex.Replace(text, @"^```[a-zA-Z]*\s*", "");
        text = Regex.Replace(text, @"\s*```$", "");
        text = Regex.Replace(text, @"^(here(?:'s| is)[^:\n]*|(?:enhanced|improved|rewritten|final)?\s*prompt)\s*:\s*", "", RegexOptions.IgnoreCase).Trim();
        if (text.Length > 1 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '“' && text[^1] == '”') || (text[0] == '\'' && text[^1] == '\'')))
        {
            text = text[1..^1].Trim();
        }
        if (keepLayout)
        {
            // One blank line between parts, no runs of them - a line of only spaces (any kind, eg no-break) counts as blank.
            List<string> lines = [];
            foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string trimmed = line.Trim().Trim('\u200b', '\u200c', '\u200d', '\ufeff').Trim();
                if (trimmed.Length > 0 || (lines.Count > 0 && lines[^1].Length > 0))
                {
                    lines.Add(trimmed);
                }
            }
            string joined = string.Join("\n", lines).Trim();
            // H3's layout has each part's text on the same line as its name ("overall_soundscape: ..."); models sometimes put it on the next line.
            return Regex.Replace(joined, @"^(integrated_multimodal_description|overall_soundscape|non_diegetic_music)[ \t]*:[ \t]*\n+[ \t]*", "$1: ", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }
        // Prompts are one paragraph; models sometimes add blank lines.
        text = Regex.Replace(text, @"\s*\n\s*\n\s*", " ");
        return text.Trim();
    }
}
