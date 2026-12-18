using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;

namespace LLMPromptEnhancerExtension;

/// <summary>Sends the prompt to a language model (LM Studio, Ollama, OpenRouter or any OpenAI-compatible server) to have it enhanced,
/// either from a button next to the prompt box or automatically during generation - keeping SwarmUI wildcards and other prompt syntax intact.</summary>
public class LLMPromptEnhancer : Extension
{
    /// <summary>Parameter group of the automatic enhancement.</summary>
    public static T2IParamGroup EnhanceGroup;

    /// <summary>When to enhance: once per Generate (before wildcards) or for every image (after wildcards).</summary>
    public static T2IRegisteredParam<string> EnhanceMode;

    /// <summary>Temperature for the model. Also the group's activation parameter.</summary>
    public static T2IRegisteredParam<double> EnhanceCreativity;

    /// <summary>Extra instruction for this generation.</summary>
    public static T2IRegisteredParam<string> EnhanceInstruction;

    /// <summary>Permission group.</summary>
    public static PermInfoGroup PermGroup = new("LLM Prompt Enhancer", "Permissions of the LLM Prompt Enhancer extension.");

    /// <summary>Use the enhance button.</summary>
    public static PermInfo PermEnhance;

    /// <summary>Change the connection settings (makes the server call any URL).</summary>
    public static PermInfo PermSettings;

    /// <summary>Enhancements of 'once per Generate' mode, shared by the images of one request.</summary>
    public static ConcurrentDictionary<string, (long Time, Lazy<Task<Enhancement>> Result)> OnceCache = new();

    /// <summary>An enhanced prompt, plus a note when the enhancer had to put dropped placeholders back (null if not).</summary>
    public record Enhancement(string Prompt, string Note);

    /// <summary>What an H3 enhancement gets on top of the prompt: the start picture (data URL, null when there is none) and the video length.</summary>
    public record H3Context(string ImageDataUrl, double Seconds);

    /// <summary>Whether a model is MiniMax H3.</summary>
    public static bool IsH3(T2IModel model) => model?.ModelClass?.CompatClass?.ID == "minimax-h3";

    /// <summary>Which instruction a generation uses: H3 when the video model (or the main model) is MiniMax H3, else the Flux2 Klein one (owner 2026-12-18: 'autopick').</summary>
    public static string KindFor(T2IParamInput input)
    {
        if ((input.TryGet(T2IParamTypes.VideoModel, out T2IModel video) && IsH3(video)) || (input.TryGet(T2IParamTypes.Model, out T2IModel main) && IsH3(main)))
        {
            return EnhancerSettings.KindH3;
        }
        return EnhancerSettings.KindFlux2Klein;
    }

    /// <summary>The H3 extras of a generation: the init image, shrunk to 1024 px on its long side as JPG, and the video length in seconds -
    /// frames rounded up to H3's 17k+5 grid like Swarm does, default 124, at the Video FPS (default 24).</summary>
    public static H3Context H3ContextFor(T2IParamInput input)
    {
        int frames = input.TryGet(T2IParamTypes.VideoModel, out T2IModel video) && IsH3(video)
            ? input.Get(T2IParamTypes.VideoFrames, 124)
            : input.Get(T2IParamTypes.Text2VideoFrames, 124);
        int aligned = frames <= 5 ? 5 : (int)Math.Ceiling((frames - 5) / 17.0) * 17 + 5;
        int fps = Math.Max(1, input.Get(T2IParamTypes.VideoFPS, 24));
        string imageUrl = null;
        if (input.TryGet(T2IParamTypes.InitImage, out Image image) && image is not null)
        {
            (int width, int height) = image.GetResolution();
            double scale = Math.Min(1.0, 1024.0 / Math.Max(1, Math.Max(width, height)));
            ImageFile small = scale < 1 ? ((ImageFile)image).Resize(Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale))) : image;
            imageUrl = small.ConvertTo("JPG", quality: 90).AsDataString();
        }
        return new(imageUrl, Math.Round(aligned / (double)fps, 1));
    }

    /// <inheritdoc/>
    public override void OnInit()
    {
        ScriptFiles.Add("Assets/llm_prompt_enhancer.js");
        StyleSheetFiles.Add("Assets/llm_prompt_enhancer.css");
        PermEnhance = Permissions.Register(new("llm_prompt_enhancer_use", "Use LLM Prompt Enhancer", "Allows enhancing prompts with the configured language model.", PermissionDefault.USER, PermGroup));
        PermSettings = Permissions.Register(new("llm_prompt_enhancer_settings", "Edit LLM Prompt Enhancer Settings", "Allows changing which LLM server, model and API key the enhancer uses. The server will connect to whatever URL is entered.", PermissionDefault.ADMINS, PermGroup, PermSafetyLevel.RISKY));
        EnhanceGroup = new("LLM Prompt Enhancer", Toggles: true, Open: false, Description: "Has a language model rewrite the prompt before generating. Server, model and instruction are set on the 'LLM Enhancer' tab at the bottom.");
        EnhanceMode = T2IParamTypes.Register<string>(new("LLM Enhance Mode",
            "'Every image': each image's prompt is enhanced after its wildcards are filled in - one LLM call per image, the model sees the actual picks and writes around them.\n'Once per Generate': the prompt is enhanced once, with wildcards and other tags kept in place, so every image still gets its own picks - but the model doesn't know them and leaves those parts alone.\nThe prompt box is never changed.",
            "each", GetValues: _ => ["each///Every image (after wildcards are filled in)", "once///Once per Generate (wildcards still vary)"], Group: EnhanceGroup, OrderPriority: 1));
        EnhanceCreativity = T2IParamTypes.Register<double>(new("LLM Enhance Creativity",
            "The model's temperature - how much it invents.\nLower (0.2-0.5): stays close to your prompt, results are similar to each other, tame.\nHigher (0.9-1.2): more variety, longer prompts, strays further from what you wrote.\n0.7 is the middle.\nModel families differ: Mistral about the same, maybe a little lower (0.2-1.0); Gemma about 0.3 higher; Qwen and Llama no change; fine-tunes follow their base model.\nAlso set from the 'LLM' dropdown in the bottom bar (Off switches the enhancer off).",
            "0.7", Min: 0, Max: 2, Step: 0.05, Group: EnhanceGroup, OrderPriority: 2));
        EnhanceInstruction = T2IParamTypes.Register<string>(new("LLM Enhance Instruction",
            "Optional extra instruction for this generation, eg 'make it a moody film still' or 'keep it short' - for short tests. Sent after the main instruction (the 'LLM Enhancer' tab at the bottom). 'Add' appends it to the main instruction for good.",
            "", Group: EnhanceGroup, OrderPriority: 3, ViewType: ParamViewType.BIG));
        T2IParamInput.LateSpecialParameterHandlers.Insert(0, EnhanceBeforeWildcards);
        T2IParamInput.LateSpecialParameterHandlers.Add(EnhanceAfterWildcards);
        API.RegisterAPICall(LLMPromptEnhancerTry, true, PermEnhance);
        API.RegisterAPICall(LLMPromptEnhancerGetSettings, false, PermEnhance);
        API.RegisterAPICall(LLMPromptEnhancerTempRange, false, PermEnhance);
        API.RegisterAPICall(LLMPromptEnhancerGetInstruction, false, PermEnhance);
        API.RegisterAPICall(LLMPromptEnhancerKind, false, PermEnhance);
        API.RegisterAPICall(LLMPromptEnhancerSaveInstruction, true, PermSettings);
        API.RegisterAPICall(LLMPromptEnhancerAddInstruction, true, PermSettings);
        API.RegisterAPICall(LLMPromptEnhancerSaveSettings, true, PermSettings);
        API.RegisterAPICall(LLMPromptEnhancerListModels, false, PermSettings);
        API.RegisterAPICall(LLMPromptEnhancerSwitchModel, true, PermSettings);
    }

    /// <summary>Enhances a prompt: protects its syntax, asks the model, puts the syntax back.</summary>
    /// <param name="prompt">The prompt.</param>
    /// <param name="instruction">Optional extra instruction.</param>
    /// <param name="temperature">Model temperature.</param>
    /// <param name="cancel">Cancellation.</param>
    /// <param name="baseInstruction">The main instruction with its wildcards already filled in (null = the Flux2 Klein / H3 file as it is).</param>
    /// <param name="h3">H3 extras (start picture, video length), or null for a picture prompt.</param>
    public static async Task<Enhancement> EnhanceAsync(string prompt, string instruction, double temperature, CancellationToken cancel, string baseInstruction = null, H3Context h3 = null)
    {
        EnhancerSettings settings = EnhancerSettings.Get();
        ProtectedPrompt protectedPrompt = ProtectedPrompt.Protect(prompt, settings.WildcardExamples, keepSpeech: h3 is not null);
        if (!protectedPrompt.HasProse)
        {
            return new(prompt, null);
        }
        string system = (baseInstruction ?? EnhancerSettings.GetInstruction(h3 is null ? EnhancerSettings.KindFlux2Klein : EnhancerSettings.KindH3)) + protectedPrompt.Instructions();
        LLMClient.RequestExtras extras = null;
        if (h3 is not null)
        {
            system = system.Replace("{seconds}", h3.Seconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture));
            if (h3.ImageDataUrl is null)
            {
                system += "\n\nThere is no start picture this time: leave out the first line (the one about <Picture 1>) and describe the people and the place only from the user's prompt.";
            }
            // H3 prompts (three parts over up to 15 seconds) are much longer than picture prompts.
            extras = new(h3.ImageDataUrl, KeepLayout: true, MinTokens: 1200);
        }
        if (!string.IsNullOrWhiteSpace(instruction))
        {
            system += $"\n\nAdditional instruction: {instruction.Trim()}";
        }
        string user = protectedPrompt.Text.Trim();
        string answer = await LLMClient.Complete(settings, system, user, temperature, cancel, extras);
        List<string> notes = [];
        // A dropped random pick whose name is in the answer ('Carla' for "Carla is a nude [[T1]]") is put back right there by Restore -
        // asking the model again moved one to the wrong woman in a test. Only placeholders with no such name make it ask once more.
        List<int> missing = [.. protectedPrompt.Missing(answer).Where(i => !protectedPrompt.CanAnchor(answer, i))];
        if (missing.Count > 0)
        {
            string names = string.Join(", ", missing.Select(i => $"[[T{i + 1}]]"));
            string again = $"You left out {names}. Write the same text again with each of them put back exactly once, where it belongs: a person's placeholder right after that person's name or first mention. Change nothing else.";
            try
            {
                string second = await LLMClient.Complete(settings, system, [user, answer, again], temperature, cancel, extras);
                List<int> stillMissing = protectedPrompt.Missing(second);
                // Take the second answer only if it really has more of them and didn't shrink to a summary.
                if (stillMissing.Count < missing.Count && second.Length >= answer.Length * 0.7)
                {
                    answer = second;
                    notes.Add($"model left out {names}, asked again: {(stillMissing.Count == 0 ? "all put back" : $"{missing.Count - stillMissing.Count} of {missing.Count} put back")}");
                }
                else
                {
                    notes.Add($"model left out {names}, asking again didn't help");
                }
            }
            catch (Exception ex)
            {
                notes.Add($"model left out {names}, asking again failed: {ex.Message}");
            }
        }
        string result = protectedPrompt.Restore(answer, notes);
        return new(result, notes.Count == 0 ? null : string.Join("; ", notes));
    }

    /// <summary>Fills wildcards and other Swarm tags in the instruction ('use these colours: &lt;wildcard:Data/Colour&gt;, ...') with Swarm's own engine,
    /// seeded from the image's wildcard seed - so the model gets dice rolls it can't make itself. Its own random stream (seed + 7919),
    /// so the prompt's own picks stay what they are without it.</summary>
    public static string FillInstruction(string text, T2IParamInput input)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('<'))
        {
            return text;
        }
        Random saved = input.WildcardRandom;
        try
        {
            input.WildcardRandom = new Random(input.GetWildcardSeed() + 7919);
            T2IPromptHandling.PromptTagContext context = new() { Input = input, Param = EnhanceInstruction.Type.ID };
            string filled = T2IPromptHandling.ProcessPromptLike(text.Replace('\0', '\a').Replace("\a", ""), context, false);
            return (filled ?? text).Replace("\a", "");
        }
        finally
        {
            input.WildcardRandom = saved;
        }
    }

    /// <summary>Waits for an enhancement inside generation. On failure either stops the image with a readable message or keeps the prompt, per settings.
    /// A note about placeholders the enhancer had to put back goes into the image's metadata as 'llm_placeholders_fixed'.</summary>
    public static string WaitForEnhancement(Task<Enhancement> task, T2IParamInput input, string fallback)
    {
        try
        {
            Enhancement result = task.GetAwaiter().GetResult();
            if (!string.IsNullOrEmpty(result.Note))
            {
                input.ExtraMeta["llm_placeholders_fixed"] = result.Note;
            }
            return result.Prompt;
        }
        catch (Exception ex)
        {
            string message = ex is InvalidOperationException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
            if (EnhancerSettings.Get().OnError == "original")
            {
                Logs.Warning($"LLM Prompt Enhancer: {message} - generating with the unchanged prompt.");
                input.ExtraMeta["llm_enhance_error"] = message;
                return fallback;
            }
            throw new SwarmReadableErrorException($"LLM Prompt Enhancer: {message}");
        }
    }

    /// <summary>Late parameter handler, runs before SwarmUI fills in wildcards: 'once per Generate' mode.</summary>
    public static void EnhanceBeforeWildcards(T2IParamInput input)
    {
        if (!input.TryGet(EnhanceCreativity, out double temperature) || input.Get(EnhanceMode, "each") != "once")
        {
            return;
        }
        string raw = input.Get(T2IParamTypes.Prompt) ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }
        string instruction = input.Get(EnhanceInstruction, "") ?? "";
        Task<Enhancement> task;
        string kind = KindFor(input);
        H3Context h3 = kind == EnhancerSettings.KindH3 ? H3ContextFor(input) : null;
        // Wildcards in the instruction: rolled with the first image's seed, the same for the whole Generate (it's one enhancement).
        string baseInstruction = FillInstruction(EnhancerSettings.GetInstruction(kind), input);
        if (input.UserRequestId == 0)
        {
            task = EnhanceAsync(raw, instruction, temperature, CancellationToken.None, baseInstruction, h3);
        }
        else
        {
            long now = Environment.TickCount64;
            if (OnceCache.Count > 50)
            {
                foreach ((string oldKey, (long time, _)) in OnceCache)
                {
                    if (now - time > 30 * 60 * 1000)
                    {
                        OnceCache.TryRemove(oldKey, out _);
                    }
                }
            }
            string key = $"{input.SourceSession?.User?.UserID}\n{input.UserRequestId}\n{kind}\n{temperature}\n{instruction}\n{raw}";
            task = OnceCache.GetOrAdd(key, _ => (now, new Lazy<Task<Enhancement>>(() => EnhanceAsync(raw, instruction, temperature, CancellationToken.None, baseInstruction, h3)))).Result.Value;
        }
        string enhanced = WaitForEnhancement(task, input, raw);
        if (enhanced != raw)
        {
            input.ExtraMeta.TryAdd("original_prompt", raw);
            input.ExtraMeta["llm_enhanced_prompt"] = enhanced;
            input.Set(T2IParamTypes.Prompt, enhanced);
        }
    }

    /// <summary>Late parameter handler, runs after SwarmUI filled in wildcards: 'every image' mode.</summary>
    public static void EnhanceAfterWildcards(T2IParamInput input)
    {
        if (!input.TryGet(EnhanceCreativity, out double temperature) || input.Get(EnhanceMode, "each") != "each")
        {
            return;
        }
        string filled = input.Get(T2IParamTypes.Prompt) ?? "";
        if (string.IsNullOrWhiteSpace(filled))
        {
            return;
        }
        string instruction = input.Get(EnhanceInstruction, "") ?? "";
        string kind = KindFor(input);
        H3Context h3 = kind == EnhancerSettings.KindH3 ? H3ContextFor(input) : null;
        string baseInstruction = FillInstruction(EnhancerSettings.GetInstruction(kind), input);
        string enhanced = WaitForEnhancement(EnhanceAsync(filled, instruction, temperature, CancellationToken.None, baseInstruction, h3), input, filled);
        if (enhanced != filled)
        {
            input.ExtraMeta.TryAdd("original_prompt", filled);
            input.ExtraMeta["llm_prompt_before_enhance"] = filled;
            input.Set(T2IParamTypes.Prompt, enhanced);
        }
    }

    /// <summary>API route: the 'Try it' test - fills the prompt's wildcards like a generation would, then enhances it, several times.</summary>
    [API.APIDescription("Test: fills the prompt's wildcards (and the instruction's) like a generation, then has the model enhance it. 'count' expansions; wildcard_seed -1 = a fresh fill for each, a number = that one fill for all.",
        "\"results\": [{\"seed\": 123, \"interpreted\": \"...\", \"enhanced\": \"...\", \"note\": \"...\", \"error\": \"...\"}]")]
    public static async Task<JObject> LLMPromptEnhancerTry(Session session,
        [API.APIParameter("The prompt, with wildcards as in the prompt box.")] string prompt,
        [API.APIParameter("How many expansions.")] int count = 3,
        [API.APIParameter("Wildcard seed: -1 = random for each expansion.")] long wildcard_seed = -1,
        [API.APIParameter("Model temperature, 0 to 2.")] double temperature = 0.7,
        [API.APIParameter("Optional extra instruction (the parameter group's).")] string instruction = "",
        [API.APIParameter("The page's generate parameters as JSON (models, init image, video frames ...), so the same instruction and start picture are used as in a generation. Empty = none.")] string gen_input = "")
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return new JObject() { ["error"] = "The prompt is empty." };
        }
        JObject pageInput = null;
        if (!string.IsNullOrWhiteSpace(gen_input))
        {
            try
            {
                pageInput = JObject.Parse(gen_input);
            }
            catch (Exception ex)
            {
                return new JObject() { ["error"] = $"Could not read the page's parameters: {ex.Message}" };
            }
        }
        count = Math.Clamp(count, 1, 20);
        temperature = Math.Clamp(temperature, 0, 2);
        JArray results = [];
        for (int i = 0; i < count; i++)
        {
            long seed = wildcard_seed < 0 ? Random.Shared.Next(int.MaxValue) : wildcard_seed % int.MaxValue;
            JObject item = new() { ["seed"] = seed };
            try
            {
                T2IParamInput input;
                if (pageInput is not null)
                {
                    JObject raw = (JObject)pageInput.DeepClone();
                    // Only the models, picture and video settings matter here - the enhancer itself is not to run inside this parse.
                    foreach (string key in new[] { "llmenhancecreativity", "llmenhancemode", "llmenhanceinstruction" })
                    {
                        raw.Remove(key);
                    }
                    input = T2IAPI.RequestToParams(session, raw);
                }
                else
                {
                    input = new(session);
                }
                input.Set(T2IParamTypes.Seed, seed);
                input.Set(T2IParamTypes.WildcardSeed, seed);
                input.Set(T2IParamTypes.Prompt, prompt);
                input.Set(T2IParamTypes.NegativePrompt, "");
                input.ApplyLateSpecialLogic();
                string filled = input.Get(T2IParamTypes.Prompt) ?? "";
                item["interpreted"] = filled;
                string kind = KindFor(input);
                item["kind"] = EnhancerSettings.KindNames[kind];
                H3Context h3 = kind == EnhancerSettings.KindH3 ? H3ContextFor(input) : null;
                if (h3 is not null)
                {
                    item["h3"] = $"{h3.Seconds:0.#} s, {(h3.ImageDataUrl is null ? "no start picture" : "start picture sent")}";
                }
                string baseInstruction = FillInstruction(EnhancerSettings.GetInstruction(kind), input);
                Enhancement enhanced = await EnhanceAsync(filled, instruction, temperature, Program.GlobalProgramCancel, baseInstruction, h3);
                item["enhanced"] = enhanced.Prompt;
                if (!string.IsNullOrEmpty(enhanced.Note))
                {
                    item["note"] = enhanced.Note;
                }
            }
            catch (Exception ex)
            {
                string message = ex is InvalidOperationException or SwarmReadableErrorException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
                item["error"] = message;
                results.Add(item);
                // The server isn't answering: no point asking it again for the other expansions.
                if (ex is InvalidOperationException)
                {
                    break;
                }
                continue;
            }
            results.Add(item);
        }
        return new JObject() { ["results"] = results };
    }

    /// <summary>API route: which instruction the given models use (for the tab's dropdown, which follows the models).</summary>
    [API.APIDescription("Which instruction a generation with these models uses: 'h3' when the video model or the main model is MiniMax H3, else 'flux2klein'.", "\"kind\": \"h3\", \"kinds\": {\"flux2klein\": \"Flux2 Klein\", \"h3\": \"MiniMax H3\"}")]
    public static async Task<JObject> LLMPromptEnhancerKind(Session session,
        [API.APIParameter("The main model's name, or empty.")] string model = "",
        [API.APIParameter("The video model's name, or empty (empty also when Image To Video is off).")] string videomodel = "")
    {
        bool h3 = (!string.IsNullOrWhiteSpace(videomodel) && IsH3(Program.MainSDModels.GetModel(videomodel)))
            || (!string.IsNullOrWhiteSpace(model) && IsH3(Program.MainSDModels.GetModel(model)));
        return new JObject() { ["kind"] = h3 ? EnhancerSettings.KindH3 : EnhancerSettings.KindFlux2Klein, ["kinds"] = JObject.FromObject(EnhancerSettings.KindNames) };
    }

    /// <summary>API route: an instruction for the editor (tabs at line starts shown as 3 spaces).</summary>
    [API.APIDescription("Returns an instruction file, line-start tabs as 3 spaces.", "\"text\": \"...\", \"path\": \"...\"")]
    public static async Task<JObject> LLMPromptEnhancerGetInstruction(Session session, [API.APIParameter("flux2klein or h3.")] string kind = EnhancerSettings.KindFlux2Klein)
    {
        try
        {
            return new JObject() { ["text"] = EnhancerSettings.TabsToSpaces(EnhancerSettings.GetInstruction(kind)), ["path"] = Path.GetFullPath(EnhancerSettings.InstructionPath(kind)) };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = ex.Message };
        }
    }

    /// <summary>API route: save an instruction from the editor (3 spaces at line starts become a tab). Used from the next generation on.</summary>
    [API.APIDescription("Saves an instruction file; every 3 spaces at a line start become a tab.", "\"success\": true")]
    public static async Task<JObject> LLMPromptEnhancerSaveInstruction(Session session, [API.APIParameter("The instruction text.")] string text, [API.APIParameter("flux2klein or h3.")] string kind = EnhancerSettings.KindFlux2Klein)
    {
        try
        {
            EnhancerSettings.WriteInstructionFile(kind, EnhancerSettings.SpacesToTabs(text));
            return new JObject() { ["success"] = true };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = $"Could not save {EnhancerSettings.InstructionPath(kind)}: {ex.Message}" };
        }
    }

    /// <summary>API route: append text to an instruction (the parameter group's Add button).</summary>
    [API.APIDescription("Appends text to an instruction file, on a new line.", "\"success\": true")]
    public static async Task<JObject> LLMPromptEnhancerAddInstruction(Session session, [API.APIParameter("The text to add.")] string text, [API.APIParameter("flux2klein or h3.")] string kind = EnhancerSettings.KindFlux2Klein)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new JObject() { ["error"] = "Nothing to add." };
        }
        try
        {
            string current = EnhancerSettings.GetInstruction(kind).TrimEnd('\r', '\n');
            EnhancerSettings.WriteInstructionFile(kind, current + "\r\n" + EnhancerSettings.SpacesToTabs(text.Trim('\r', '\n')) + "\r\n");
            return new JObject() { ["success"] = true };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = $"Could not save {EnhancerSettings.InstructionPath(kind)}: {ex.Message}" };
        }
    }

    /// <summary>API route: the temperature range for the bottom bar dropdown.</summary>
    [API.APIDescription("Temperature range for the bottom bar: by model family when that option is on, else the Setup range.", "\"low\": 0.2, \"high\": 1.0, \"family\": \"Mistral\"")]
    public static async Task<JObject> LLMPromptEnhancerTempRange(Session session)
    {
        (double low, double high, string family) = await LLMClient.TempRange(EnhancerSettings.Get());
        return new JObject() { ["low"] = low, ["high"] = high, ["family"] = family ?? "" };
    }

    /// <summary>API route: make the saved model the only loaded LLM (LM Studio only).</summary>
    [API.APIDescription("With LM Studio: unloads every other LLM and loads the saved model. Other servers: nothing happens.", "\"message\": \"LM Studio: unloaded x, loaded y in 12 s\" (empty for other servers)")]
    public static async Task<JObject> LLMPromptEnhancerSwitchModel(Session session)
    {
        string message = await LLMClient.SwitchLMStudioModel(EnhancerSettings.Get().Current);
        return new JObject() { ["message"] = message ?? "" };
    }

    /// <summary>API route: read the settings (API keys are never returned).</summary>
    [API.APIDescription("Returns the enhancer settings. API keys are only reported as set or not.", "\"settings\": {...}, \"can_edit\": true")]
    public static async Task<JObject> LLMPromptEnhancerGetSettings(Session session)
    {
        return new JObject()
        {
            ["settings"] = EnhancerSettings.Get().ToClientJson(),
            ["can_edit"] = session.User.HasPermission(PermSettings)
        };
    }

    /// <summary>API route: save the settings.</summary>
    [API.APIDescription("Saves the enhancer settings. Send 'provider' plus any of: url, model, api_key (omit to keep, \"\" with clear_api_key=true to remove), max_tokens, timeout_seconds, on_error, wildcard_examples, min_p, temp_in_bar, range_by_family, temp_low, temp_high.", "\"success\": true, \"settings\": {...}")]
    public static async Task<JObject> LLMPromptEnhancerSaveSettings(Session session, JObject raw)
    {
        EnhancerSettings settings = EnhancerSettings.Get().Copy();
        string provider = raw.Value<string>("provider") ?? settings.Provider;
        if (!EnhancerSettings.DefaultURLs.ContainsKey(provider))
        {
            return new JObject() { ["error"] = $"Unknown provider '{provider}'." };
        }
        settings.Provider = provider;
        ProviderSettings ps = settings.Current;
        if (raw["url"] is not null)
        {
            string url = raw.Value<string>("url")?.Trim() ?? "";
            if (url.Length > 0 && !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return new JObject() { ["error"] = "The URL must start with http:// or https://" };
            }
            ps.URL = url;
        }
        if (raw["model"] is not null)
        {
            ps.Model = raw.Value<string>("model") ?? "";
        }
        if (raw.Value<bool?>("clear_api_key") == true)
        {
            ps.APIKey = "";
        }
        else if (!string.IsNullOrWhiteSpace(raw.Value<string>("api_key")))
        {
            ps.APIKey = raw.Value<string>("api_key").Trim();
        }
        if (raw["min_p"] is not null)
        {
            settings.MinP = raw.Value<double>("min_p");
        }
        if (raw["temp_in_bar"] is not null)
        {
            settings.TempInBar = raw.Value<bool>("temp_in_bar");
        }
        if (raw["range_by_family"] is not null)
        {
            settings.RangeByFamily = raw.Value<bool>("range_by_family");
        }
        if (raw["temp_low"] is not null)
        {
            settings.TempLow = raw.Value<double>("temp_low");
        }
        if (raw["temp_high"] is not null)
        {
            settings.TempHigh = raw.Value<double>("temp_high");
        }
        if (raw["max_tokens"] is not null)
        {
            settings.MaxTokens = raw.Value<int>("max_tokens");
        }
        if (raw["timeout_seconds"] is not null)
        {
            settings.TimeoutSeconds = raw.Value<int>("timeout_seconds");
        }
        if (raw["on_error"] is not null)
        {
            settings.OnError = raw.Value<string>("on_error");
        }
        if (raw["wildcard_examples"] is not null)
        {
            settings.WildcardExamples = raw.Value<bool>("wildcard_examples");
        }
        try
        {
            settings.Save();
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = $"Could not save the settings: {ex.Message}" };
        }
        return new JObject() { ["success"] = true, ["settings"] = settings.ToClientJson() };
    }

    /// <summary>API route: list the models a server offers.</summary>
    [API.APIDescription("Lists the models of an OpenAI-compatible server. Uses the stored API key of the provider when none is given.", "\"models\": [\"id\", ...], \"labels\": {\"id\": \"13.5 GB · 24B · Q4_K_S\"} (only the models the server gives sizes for)")]
    public static async Task<JObject> LLMPromptEnhancerListModels(Session session,
        [API.APIParameter("Provider ID: lmstudio, ollama, openrouter, custom.")] string provider,
        [API.APIParameter("Base URL to ask; empty = the stored one.")] string url = "",
        [API.APIParameter("API key to use; empty = the stored one.")] string api_key = "")
    {
        EnhancerSettings settings = EnhancerSettings.Get();
        if (!settings.Providers.TryGetValue(provider ?? "", out ProviderSettings stored))
        {
            return new JObject() { ["error"] = $"Unknown provider '{provider}'." };
        }
        ProviderSettings ps = new()
        {
            URL = string.IsNullOrWhiteSpace(url) ? stored.URL : url.Trim().TrimEnd('/'),
            APIKey = string.IsNullOrWhiteSpace(api_key) ? stored.APIKey : api_key.Trim()
        };
        if (!ps.URL.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !ps.URL.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return new JObject() { ["error"] = "The URL must start with http:// or https://" };
        }
        try
        {
            List<string> models = await LLMClient.ListModels(ps, settings.TimeoutSeconds);
            Dictionary<string, string> labels = await LLMClient.ModelLabels(ps);
            JObject labelJson = new();
            foreach (string model in models)
            {
                if (labels.TryGetValue(model, out string label))
                {
                    labelJson[model] = label;
                }
            }
            return new JObject() { ["models"] = new JArray(models.ToArray()), ["labels"] = labelJson };
        }
        catch (Exception ex)
        {
            string message = ex is InvalidOperationException ? ex.Message : ex.Message;
            return new JObject() { ["error"] = $"Could not list models at {ps.URL}: {message}" };
        }
    }
}
