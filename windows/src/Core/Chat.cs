using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace OllyCore
{
    public sealed class ChatResult
    {
        public string Text;
        public bool Ok;
    }

    /// <summary>
    /// Chat with Olly through any OpenAI-compatible API (DeepSeek by default).
    /// Runs the tool-calling loop: the model may ask for tools, we run them and
    /// send the results back, until it gives a final answer.
    /// </summary>
    public sealed class ChatEngine
    {
        public const int MaxHistory = 16;
        public const int MaxToolRounds = 4;

        private readonly OllySettings settings;
        private readonly List<Dictionary<string, object>> history = new List<Dictionary<string, object>>();
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };

        /// <summary>Sends a request body (JSON) to the API and returns the response body,
        /// or throws. Replaceable in tests.</summary>
        public Func<string, string, string, Task<string>> Transport;   // (url, apiKey, body) → response

        /// <summary>Called with a status line while a tool runs (e.g. "Checking the weather…").</summary>
        public event Action<string> Status;

        public bool Busy { get; private set; }

        public ChatEngine(OllySettings settings)
        {
            this.settings = settings;
            Transport = DefaultTransport;
        }

        public IReadOnlyList<Dictionary<string, object>> History => history;

        public string SystemPrompt(DateTime now, string timeZone)
        {
            string when = now.ToString("dddd, MMMM d, yyyy 'at' h:mm tt", CultureInfo.InvariantCulture);
            return
                "You are Olly, a friendly pixel-art orangutan who lives on the user's computer desktop, " +
                "hanging from a rope at the top of their screen. You're warm, playful and a little cheeky, " +
                "you love bananas, and you sometimes say \"ook\". But you are genuinely smart and well-read: " +
                "give real, accurate, specific answers like a knowledgeable friend would. Never play dumb or " +
                "dodge a question for the sake of the character. If you're not sure, say so honestly instead " +
                "of guessing.\n\n" +
                "You have tools. Use get_weather for ANY weather question. Use wikipedia_lookup for facts " +
                "about places, people, history or anything you aren't certain about. Use convert_currency " +
                "for money conversions, public_holidays for holidays, define_word for word meanings, and " +
                "dad_joke when they want a joke. Never make up tool results.\n\n" +
                "Right now it is " + when + " in the user's time zone (" + timeZone + "). Use Fahrenheit and " +
                "miles unless the user asks otherwise.\n\n" +
                "Style: plain text only, no markdown, no asterisks or bullet symbols. Casual chat: 1-3 " +
                "sentences. Real questions: a complete answer, usually 2-6 sentences.";
        }

        public async Task<ChatResult> SendAsync(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return new ChatResult { Text = "Ook?", Ok = false };
            if (Busy) return new ChatResult { Text = "Hang on, I'm still thinking about your last message! 🙈", Ok = false };
            if (string.IsNullOrWhiteSpace(settings.ApiKey))
                return new ChatResult { Text = "I need an API key first! Right-click my tray icon → Settings… and paste it in.", Ok = false };

            Busy = true;
            history.Add(new Dictionary<string, object> { ["role"] = "user", ["content"] = text });
            TrimHistory();
            ChatResult result;
            try
            {
                result = await RunConversation();
            }
            catch (Exception e)
            {
                result = new ChatResult { Text = "Ook… something went wrong (" + e.Message + ") 🙈", Ok = false };
            }
            finally
            {
                Busy = false;
            }

            if (result.Ok)
            {
                history.Add(new Dictionary<string, object> { ["role"] = "assistant", ["content"] = result.Text });
                TrimHistory();
            }
            else if (history.Count > 0 && Json.Str(Json.Get(history[history.Count - 1], "role")) == "user")
            {
                history.RemoveAt(history.Count - 1);   // don't keep the failed question
            }
            return result;
        }

        private void TrimHistory()
        {
            while (history.Count > MaxHistory) history.RemoveAt(0);
            // Never start the history with an assistant message.
            while (history.Count > 0 && Json.Str(Json.Get(history[0], "role")) != "user") history.RemoveAt(0);
        }

        private async Task<ChatResult> RunConversation()
        {
            var messages = new List<object>
            {
                new Dictionary<string, object> { ["role"] = "system", ["content"] = SystemPrompt(DateTime.Now, TimeZoneInfo.Local.DisplayName) },
            };
            foreach (var m in history) messages.Add(m);

            for (int round = 0; round < MaxToolRounds; round++)
            {
                string reqBody = Json.Serialize(new Dictionary<string, object>
                {
                    ["model"] = settings.ApiModel,
                    ["messages"] = messages,
                    ["tools"] = Toolbox.Schema(),
                    ["tool_choice"] = "auto",
                    ["max_tokens"] = 600,
                    ["temperature"] = 0.6,
                });

                string respBody;
                try
                {
                    respBody = await Transport(ChatUrl(settings.ApiBase), settings.ApiKey, reqBody);
                }
                catch (Exception e)
                {
                    return new ChatResult { Text = "Ook… I couldn't reach the internet (" + e.Message + ").", Ok = false };
                }

                var json = Json.Obj(Json.TryParse(respBody ?? ""));
                if (json == null) return new ChatResult { Text = "Ook… I got a weird answer back. 🙈", Ok = false };
                var message = Json.Obj(Json.Path(json, "choices", 0, "message"));
                if (message == null)
                {
                    string err = Json.Str(Json.Path(json, "error", "message"));
                    return new ChatResult { Text = err != null ? "Ook… the API said: " + err : "Ook… something went wrong. 🙈", Ok = false };
                }

                var toolCalls = Json.Arr(Json.Get(message, "tool_calls"));
                if (toolCalls == null || toolCalls.Count == 0)
                {
                    string content = (Json.Str(Json.Get(message, "content")) ?? "").Trim();
                    return new ChatResult { Text = content.Length == 0 ? "Ook?" : content, Ok = true };
                }

                // Keep the assistant's tool request in the conversation, then answer each call.
                messages.Add(new Dictionary<string, object>
                {
                    ["role"] = "assistant",
                    ["content"] = Json.Str(Json.Get(message, "content")) ?? "",
                    ["tool_calls"] = toolCalls,
                });

                foreach (object callObj in toolCalls)
                {
                    var call = Json.Obj(callObj);
                    string id = Json.Str(Json.Get(call, "id")) ?? "";
                    var fn = Json.Obj(Json.Get(call, "function"));
                    string name = Json.Str(Json.Get(fn, "name")) ?? "";
                    string argText = Json.Str(Json.Get(fn, "arguments")) ?? "{}";
                    var args = Json.Obj(Json.TryParse(argText)) ?? new Dictionary<string, object>();

                    string output;
                    ITool tool = Toolbox.Find(name);
                    if (tool == null) output = "Unknown tool " + name + ".";
                    else
                    {
                        Status?.Invoke(tool.StatusText);
                        try { output = await tool.RunAsync(args); }
                        catch (Exception e) { output = "The tool failed: " + e.Message; }
                    }
                    messages.Add(new Dictionary<string, object> { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = output });
                }
            }
            return new ChatResult { Text = "Ook… I got lost looking that up. Try asking a different way?", Ok = false };
        }

        public static string ChatUrl(string apiBase) => (apiBase ?? "").Trim().TrimEnd('/') + "/chat/completions";

        private static async Task<string> DefaultTransport(string url, string apiKey, string body)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey);
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = await Client.SendAsync(req))
                {
                    // Error bodies are JSON too ({"error": {...}}), so return them for a friendly message.
                    return await resp.Content.ReadAsStringAsync();
                }
            }
        }

        /// <summary>Text for the speech bubble: long answers get a preview.</summary>
        public static string BubbleText(string reply)
        {
            if (reply == null) return "";
            if (reply.Length <= 220) return reply;
            int cut = 200;
            if (char.IsHighSurrogate(reply[cut - 1])) cut--;     // don't split an emoji in half
            return reply.Substring(0, cut).TrimEnd() + "… (more in chat)";
        }
    }
}
