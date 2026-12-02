using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Core;
using SwarmUI.Utils;
using System.IO;

namespace LLMPromptEnhancerExtension;

/// <summary>Connection settings for one LLM provider.</summary>
public class ProviderSettings
{
    /// <summary>Base URL of the OpenAI-compatible API, eg 'http://localhost:1234/v1'.</summary>
    public string URL = "";

    /// <summary>Model ID to send requests to.</summary>
    public string Model = "";

    /// <summary>API key, if the provider needs one (OpenRouter does). Never sent to the browser.</summary>
    public string APIKey = "";
}

/// <summary>Server-wide settings of the extension, stored as JSON in the SwarmUI Data folder.</summary>
public class EnhancerSettings
{
    /// <summary>Known providers and their default base URLs.</summary>
    public static readonly Dictionary<string, string> DefaultURLs = new()
    {
        ["lmstudio"] = "http://localhost:1234/v1",
        ["ollama"] = "http://localhost:11434/v1",
        ["openrouter"] = "https://openrouter.ai/api/v1",
        ["custom"] = "http://localhost:8000/v1"
    };

    /// <summary>Display names of the providers.</summary>
    public static readonly Dictionary<string, string> ProviderNames = new()
    {
        ["lmstudio"] = "LM Studio",
        ["ollama"] = "Ollama",
        ["openrouter"] = "OpenRouter",
        ["custom"] = "Other OpenAI-compatible server"
    };

    /// <summary>The default instruction given to the language model.</summary>
    public const string DefaultSystemPrompt = "You rewrite prompts for an AI image generator. Turn the user's prompt into one rich, vivid prompt: describe the subject, the setting, lighting, mood, composition and visual style. Keep everything the user asked for and do not change its meaning. Answer with the finished prompt only - no explanation, no title, no quotes, no lists.";

    /// <summary>Which provider is in use: lmstudio, ollama, openrouter, custom.</summary>
    public string Provider = "lmstudio";

    /// <summary>Per-provider connection settings.</summary>
    public Dictionary<string, ProviderSettings> Providers = [];

    /// <summary>Instruction given to the language model.</summary>
    public string SystemPrompt = DefaultSystemPrompt;

    /// <summary>Maximum length of the answer, in tokens.</summary>
    public int MaxTokens = 400;

    /// <summary>Seconds to wait for an answer.</summary>
    public int TimeoutSeconds = 120;

    /// <summary>During generation, when the LLM fails: 'stop' (the image fails with the reason) or 'original' (generate with the unchanged prompt).</summary>
    public string OnError = "stop";

    /// <summary>Whether wildcard placeholders get a few example values from the wildcard file, so the model knows what they stand for.</summary>
    public bool WildcardExamples = true;

    /// <summary>Min P sent with every request (0 = not sent).</summary>
    public double MinP = 0.05;

    /// <summary>Whether the temperature dropdown is shown in the bottom bar.</summary>
    public bool TempInBar = true;

    /// <summary>Whether the bottom bar's temperature range follows the model family (Mistral, Gemma) instead of TempLow/TempHigh.</summary>
    public bool RangeByFamily = true;

    /// <summary>Lowest temperature offered in the bottom bar.</summary>
    public double TempLow = 0.2;

    /// <summary>Highest temperature offered in the bottom bar.</summary>
    public double TempHigh = 1.2;

    /// <summary>Gets the settings of the current provider (created with its default URL if missing).</summary>
    public ProviderSettings Current
    {
        get
        {
            if (!Providers.TryGetValue(Provider, out ProviderSettings ps))
            {
                ps = new() { URL = DefaultURLs.GetValueOrDefault(Provider, DefaultURLs["custom"]) };
                Providers[Provider] = ps;
            }
            return ps;
        }
    }

    /// <summary>Lock for loading/saving.</summary>
    public static readonly object FileLock = new();

    /// <summary>Path of the settings file.</summary>
    public static string FilePath => Utilities.CombinePathWithAbsolute(Program.DataDir, "LLMPromptEnhancer.json");

    /// <summary>Cached instance, replaced on save.</summary>
    private static volatile EnhancerSettings Cached = null;

    /// <summary>Returns the current settings (loaded once, then cached).</summary>
    public static EnhancerSettings Get()
    {
        EnhancerSettings cached = Cached;
        if (cached is not null)
        {
            return cached;
        }
        lock (FileLock)
        {
            if (Cached is not null)
            {
                return Cached;
            }
            EnhancerSettings loaded = new();
            try
            {
                if (File.Exists(FilePath))
                {
                    loaded = JsonConvert.DeserializeObject<EnhancerSettings>(File.ReadAllText(FilePath)) ?? new();
                }
            }
            catch (Exception ex)
            {
                Logs.Error($"LLM Prompt Enhancer: could not read {FilePath}, using defaults: {ex.Message}");
                loaded = new();
            }
            loaded.Normalize();
            Cached = loaded;
            return loaded;
        }
    }

    /// <summary>Fills missing values and keeps values in sane ranges.</summary>
    public void Normalize()
    {
        Providers ??= [];
        if (!DefaultURLs.ContainsKey(Provider ?? ""))
        {
            Provider = "lmstudio";
        }
        foreach ((string id, string url) in DefaultURLs)
        {
            if (!Providers.TryGetValue(id, out ProviderSettings ps) || ps is null)
            {
                ps = new();
                Providers[id] = ps;
            }
            ps.URL = string.IsNullOrWhiteSpace(ps.URL) ? url : ps.URL.Trim().TrimEnd('/');
            ps.Model = (ps.Model ?? "").Trim();
            ps.APIKey = (ps.APIKey ?? "").Trim();
        }
        if (string.IsNullOrWhiteSpace(SystemPrompt))
        {
            SystemPrompt = DefaultSystemPrompt;
        }
        MaxTokens = Math.Clamp(MaxTokens, 16, 32000);
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 5, 3600);
        if (OnError != "original")
        {
            OnError = "stop";
        }
        MinP = Math.Round(Math.Clamp(MinP, 0, 1), 3);
        TempLow = Math.Round(Math.Clamp(TempLow, 0, 2), 1);
        TempHigh = Math.Round(Math.Clamp(TempHigh, 0, 2), 1);
        if (TempHigh < TempLow)
        {
            (TempLow, TempHigh) = (TempHigh, TempLow);
        }
    }

    /// <summary>Path of the instruction file (plain text, tabs for indentation).</summary>
    public static string InstructionPath => Utilities.CombinePathWithAbsolute(Program.DataDir, "LLMPromptEnhancer/instruction.txt");

    /// <summary>Cached instruction text and the file time it was read at.</summary>
    private static (DateTime Time, string Text) InstructionCache = (DateTime.MinValue, null);

    /// <summary>Returns the instruction from instruction.txt - re-read when the file changed (edited in Notepad++ or saved from Swarm).
    /// The first time, the instruction stored in LLMPromptEnhancer.json is moved into the file.</summary>
    public static string GetInstruction()
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(InstructionPath))
                {
                    WriteInstructionFile(Get().SystemPrompt ?? DefaultSystemPrompt);
                }
                DateTime time = File.GetLastWriteTimeUtc(InstructionPath);
                if (InstructionCache.Text is null || time != InstructionCache.Time)
                {
                    InstructionCache = (time, File.ReadAllText(InstructionPath));
                }
                return InstructionCache.Text;
            }
            catch (Exception ex)
            {
                Logs.Error($"LLM Prompt Enhancer: could not read {InstructionPath}: {ex.Message}");
                return InstructionCache.Text ?? Get().SystemPrompt ?? DefaultSystemPrompt;
            }
        }
    }

    /// <summary>Writes the instruction file (text as it goes into the file, with tabs).</summary>
    public static void WriteInstructionFile(string text)
    {
        lock (FileLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(InstructionPath)));
            string temp = InstructionPath + ".tmp";
            File.WriteAllText(temp, text ?? "");
            File.Move(temp, InstructionPath, true);
            InstructionCache = (DateTime.MinValue, null);
        }
    }

    /// <summary>File -> editor: each tab at the start of a line becomes 3 spaces.</summary>
    public static string TabsToSpaces(string text)
    {
        return System.Text.RegularExpressions.Regex.Replace(text ?? "", "^\t+", m => new string(' ', m.Length * 3), System.Text.RegularExpressions.RegexOptions.Multiline);
    }

    /// <summary>Editor -> file: every 3 spaces at the start of a line become a tab (leftover 1-2 spaces stay spaces).</summary>
    public static string SpacesToTabs(string text)
    {
        string unified = (text ?? "").Replace("\r\n", "\n");
        unified = System.Text.RegularExpressions.Regex.Replace(unified, "^[ \t]+", m =>
        {
            int spaces = 0;
            foreach (char c in m.Value)
            {
                spaces += c == '\t' ? 3 : 1;
            }
            return new string('\t', spaces / 3) + new string(' ', spaces % 3);
        }, System.Text.RegularExpressions.RegexOptions.Multiline);
        return unified.Replace("\n", "\r\n");
    }

    /// <summary>Saves the settings and makes them the current ones.</summary>
    public void Save()
    {
        Normalize();
        lock (FileLock)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(FilePath));
            Directory.CreateDirectory(dir);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(this, Formatting.Indented));
            File.Move(temp, FilePath, true);
            Cached = this;
        }
    }

    /// <summary>Returns the settings for the browser, with API keys replaced by whether one is set.</summary>
    public JObject ToClientJson()
    {
        JObject providers = [];
        foreach ((string id, ProviderSettings ps) in Providers)
        {
            providers[id] = new JObject()
            {
                ["name"] = ProviderNames.GetValueOrDefault(id, id),
                ["url"] = ps.URL,
                ["default_url"] = DefaultURLs.GetValueOrDefault(id, ""),
                ["model"] = ps.Model,
                ["has_key"] = !string.IsNullOrEmpty(ps.APIKey)
            };
        }
        return new JObject()
        {
            ["provider"] = Provider,
            ["providers"] = providers,
            ["max_tokens"] = MaxTokens,
            ["timeout_seconds"] = TimeoutSeconds,
            ["on_error"] = OnError,
            ["wildcard_examples"] = WildcardExamples,
            ["min_p"] = MinP,
            ["temp_in_bar"] = TempInBar,
            ["range_by_family"] = RangeByFamily,
            ["temp_low"] = TempLow,
            ["temp_high"] = TempHigh,
            ["instruction_path"] = Path.GetFullPath(InstructionPath)
        };
    }

    /// <summary>Returns a deep copy, so a change can be prepared without touching the current settings.</summary>
    public EnhancerSettings Copy()
    {
        return JsonConvert.DeserializeObject<EnhancerSettings>(JsonConvert.SerializeObject(this));
    }
}
