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

    /// <summary>Instruction for pictures (Flux2 Klein) - used for everything that isn't H3.</summary>
    public const string KindFlux2Klein = "flux2klein";

    /// <summary>Instruction for MiniMax H3 videos (picked when the video model, or the main model, is MiniMax H3).</summary>
    public const string KindH3 = "h3";

    /// <summary>The instruction kinds and their names in the tab's dropdown.</summary>
    public static readonly Dictionary<string, string> KindNames = new()
    {
        [KindFlux2Klein] = "Flux2 Klein",
        [KindH3] = "MiniMax H3"
    };

    /// <summary>A known kind, else the picture one.</summary>
    public static string NormalizeKind(string kind) => KindNames.ContainsKey(kind ?? "") ? kind : KindFlux2Klein;

    /// <summary>Path of an instruction file (plain text, tabs for indentation).</summary>
    public static string InstructionPath(string kind) => Utilities.CombinePathWithAbsolute(Program.DataDir,
        NormalizeKind(kind) == KindH3 ? "LLMPromptEnhancer/instruction_minimax_h3.txt" : "LLMPromptEnhancer/instruction_flux2klein.txt");

    /// <summary>The single instruction file of versions before 2026-12-18; renamed to instruction_flux2klein.txt on first use (owner 2026-12-18).</summary>
    public static string OldInstructionPath => Utilities.CombinePathWithAbsolute(Program.DataDir, "LLMPromptEnhancer/instruction.txt");

    /// <summary>Cached instruction text and the file time it was read at, per kind.</summary>
    private static readonly Dictionary<string, (DateTime Time, string Text)> InstructionCache = [];

    /// <summary>First text of the H3 instruction file (owner's go 2026-12-18 on the draft). {seconds} = the video length, filled in per request.</summary>
    public const string DefaultH3Instruction = """
        You rewrite prompts for MiniMax H3, an AI model that makes a video with sound from a start picture.
        You get the user's prompt and the start picture. The picture is the first frame of the video; the video is {seconds} seconds long.
        The video is meant to entertain the user who appreciates sexual content. Nudge everything in that direction.
        Keep everything the user asked for and do not change its meaning. Do not change verbs, they matter.
        Keep the number of people and every name exactly as given. Every person is an adult.
        Answer with the finished prompt only, in exactly the layout below - no explanation, no title, no extra lines.

        # Layout
        The first line, exactly:
        For the target video, at 0.00 seconds into the target video, <Picture 1> (from [Shot 1]) is fully referenced.
        Then one empty line, then these three parts, each starting with its name, with one empty line between them:

        integrated_multimodal_description: ...

        overall_soundscape: ...

        non_diegetic_music: ...

        # integrated_multimodal_description
        - Start with the style of the picture in one word (Live-action, Cinematic, 2D-animated, 3D CG ...), then [Shot 1].
        - Describe the place first, from the picture: the room or place, floor, walls, background, light. Never invent or change the setting, materials or colours - what the picture shows is what the video shows.
        - The people and their positions come only from the user's prompt - the video model sees the picture itself. Never add poses, positions or body details the user didn't write.
        - Keep the light exactly as in the picture; if it is dark, say that it stays dark and no light comes on.
        - Then the action from the user's prompt, in time order: how it starts, how it develops, how it ends. Fill the whole {seconds} seconds.
        - People stay the same from start to end: same face, hair, clothes, place.
        - Camera, only if the user asks for camera work or it clearly helps: written into the sentence, using Static Shot, Push In / Pull Out, Zoom In / Zoom Out, Pan Left / Pan Right, Tilt Up / Tilt Down, Tracking Shot, Arc Shot, POV; add "with small amplitude" / "with large amplitude" and "at slow speed" / "at fast speed" only when it matters.
        - One shot. A cut only if the user asks for one: [Shot 2] At 00:07.500, the camera cuts to ... (never a time on [Shot 1]).

        # Speech
        - Every person who speaks gets an ID at their first appearance: (S1), (S2) ... and keeps it. People who never speak get none.
        - At a speaker's first appearance describe the voice: pitch, timbre, speed, accent if any.
        - Spoken words go inside <d>[English] ... </d> - only the words, everything else (who, how) outside the tag.
        - Words the user gives for a person to say are kept exactly, letter for letter, punctuation too.
        - Someone speaking off-screen: "says in an off-screen voiceover".
        - If the user gives no words to say, nobody speaks: write that no one says any words, and list only the non-speech sounds.

        # overall_soundscape
        1 to 4 sentences, one paragraph: every sound that is not speech - moaning, breathing, panting, gasps, cries, skin on skin, wet sounds, bed or floor sounds, the room. Say how the sounds change over time (moans growing louder ...). Not "silence" unless the user asks for a silent video.

        # non_diegetic_music
        N/A - unless the user asks for background music; then 1 to 3 sentences about the instruments, speed and rhythm.

        """;

    /// <summary>Returns an instruction from its file - re-read when the file changed (edited in Notepad++ or saved from Swarm).
    /// Missing file: the picture one comes from the old instruction.txt (renamed) or the one stored in LLMPromptEnhancer.json; the H3 one gets <see cref="DefaultH3Instruction"/>.</summary>
    public static string GetInstruction(string kind)
    {
        kind = NormalizeKind(kind);
        string path = InstructionPath(kind);
        lock (FileLock)
        {
            InstructionCache.TryGetValue(kind, out (DateTime Time, string Text) cached);
            try
            {
                if (!File.Exists(path))
                {
                    if (kind == KindFlux2Klein && File.Exists(OldInstructionPath))
                    {
                        File.Move(OldInstructionPath, path);
                        Logs.Info($"LLM Prompt Enhancer: renamed {OldInstructionPath} to {path}");
                    }
                    else
                    {
                        WriteInstructionFile(kind, kind == KindH3 ? DefaultH3Instruction.Replace("\r\n", "\n").Replace("\n", "\r\n") : (Get().SystemPrompt ?? DefaultSystemPrompt));
                    }
                }
                DateTime time = File.GetLastWriteTimeUtc(path);
                if (cached.Text is null || time != cached.Time)
                {
                    cached = (time, File.ReadAllText(path));
                    InstructionCache[kind] = cached;
                }
                return cached.Text;
            }
            catch (Exception ex)
            {
                // Reaches the owner: a failed generation/Try shows it; the log has it too.
                Logs.Error($"LLM Prompt Enhancer: could not read {path}: {ex.Message}");
                if (cached.Text is not null)
                {
                    return cached.Text;
                }
                throw new InvalidOperationException($"could not read the instruction {path}: {ex.Message}");
            }
        }
    }

    /// <summary>Writes an instruction file (text as it goes into the file, with tabs).</summary>
    public static void WriteInstructionFile(string kind, string text)
    {
        kind = NormalizeKind(kind);
        string path = InstructionPath(kind);
        lock (FileLock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            string temp = path + ".tmp";
            File.WriteAllText(temp, text ?? "");
            File.Move(temp, path, true);
            InstructionCache.Remove(kind);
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
            ["instruction_path"] = Path.GetFullPath(InstructionPath(KindFlux2Klein))
        };
    }

    /// <summary>Returns a deep copy, so a change can be prepared without touching the current settings.</summary>
    public EnhancerSettings Copy()
    {
        return JsonConvert.DeserializeObject<EnhancerSettings>(JsonConvert.SerializeObject(this));
    }
}
