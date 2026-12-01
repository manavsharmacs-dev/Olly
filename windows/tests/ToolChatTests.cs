using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OllyCore;

namespace OllyTests
{
    public static class ToolTests
    {
        private const string GeocodeMoga =
            "{\"results\":[{\"id\":1,\"name\":\"Moga\",\"latitude\":30.81,\"longitude\":75.17,\"country\":\"Somewhere\",\"admin1\":\"Elsewhere\"}," +
            "{\"id\":2,\"name\":\"Moga\",\"latitude\":30.8165,\"longitude\":75.1717,\"elevation\":217,\"country\":\"India\",\"admin1\":\"Punjab\",\"timezone\":\"Asia/Kolkata\"}]," +
            "\"generationtime_ms\":0.5}";

        private const string Forecast =
            "{\"latitude\":30.8,\"longitude\":75.17,\"timezone\":\"Asia/Kolkata\"," +
            "\"current_units\":{\"temperature_2m\":\"°F\"}," +
            "\"current\":{\"time\":\"2026-12-01T09:15\",\"interval\":900,\"temperature_2m\":62.3,\"apparent_temperature\":60.1," +
            "\"relative_humidity_2m\":71,\"precipitation\":0.0,\"weather_code\":2,\"wind_speed_10m\":4.6}," +
            "\"daily\":{\"time\":[\"2026-12-01\",\"2026-12-02\"],\"weather_code\":[2,61],\"temperature_2m_max\":[74.8,70.2]," +
            "\"temperature_2m_min\":[49.6,51.0],\"precipitation_probability_max\":[3,60]," +
            "\"sunrise\":[\"2026-12-01T07:08\",\"2026-12-02T07:09\"],\"sunset\":[\"2026-12-01T17:27\",\"2026-12-02T17:27\"]}}";

        [Test]
        public static void PicksThePlaceMatchingTheRegion()
        {
            var place = WeatherTool.PickPlace(GeocodeMoga, "Moga, Punjab");
            Assert.Equal("Punjab", Json.Str(place["admin1"]));
            Assert.Equal("Moga, Punjab, India", WeatherTool.PlaceName(place));
            var first = WeatherTool.PickPlace(GeocodeMoga, "Moga");
            Assert.Equal("Elsewhere", Json.Str(first["admin1"]), "no hint → first result");
            Assert.True(WeatherTool.PickPlace("{\"generationtime_ms\":1}", "Nowhere") == null);
            Assert.True(WeatherTool.PickPlace(null, "x") == null);
        }

        [Test]
        public static void FormatsTheForecast()
        {
            string text = WeatherTool.FormatForecast("Moga, Punjab, India", Forecast, false);
            Assert.Contains("Weather for Moga, Punjab, India (local time 2026-12-01 09:15)", text);
            Assert.Contains("Now: 62°F (feels like 60°F), partly cloudy, humidity 71%, wind 5 mph, precipitation 0.0 mm", text);
            Assert.Contains("2026-12-02: light rain, high 70°F / low 51°F, rain chance 60%, sunrise 07:09, sunset 17:27", text);
            string c = WeatherTool.FormatForecast("X", Forecast, true);
            Assert.Contains("°C", c);
            Assert.Contains("km/h", c);
            Assert.Contains("couldn't read", WeatherTool.FormatForecast("X", "not json", false));
        }

        [Test]
        public static void DescribesWeatherCodes()
        {
            Assert.Equal("clear sky", WeatherTool.Describe(0));
            Assert.Equal("thunderstorm with hail", WeatherTool.Describe(99));
            Assert.Equal("unknown conditions", WeatherTool.Describe(null));
            Assert.Equal("weather code 42", WeatherTool.Describe(42));
        }

        [Test]
        public static void WeatherRetriesWithoutTheRegion()
        {
            var urls = new List<string>();
            Http.Getter = (url, h) =>
            {
                urls.Add(url);
                if (url.Contains("geocoding") && url.Contains("Moga%2C%20Punjab")) return Task.FromResult("{\"generationtime_ms\":1}");
                if (url.Contains("geocoding")) return Task.FromResult(GeocodeMoga);
                if (url.Contains("forecast")) return Task.FromResult(Forecast);
                return Task.FromResult<string>(null);
            };
            string result = new WeatherTool().RunAsync(new Dictionary<string, object> { ["location"] = "Moga, Punjab" }).GetAwaiter().GetResult();
            Assert.Contains("Weather for Moga, Punjab, India", result);
            Assert.Equal(3, urls.Count);
            Assert.Contains("latitude=30.8165", urls[2]);
            Assert.Contains("temperature_unit=fahrenheit", urls[2]);
        }

        [Test]
        public static void WeatherHandlesNetworkFailure()
        {
            Http.Getter = (url, h) => Task.FromResult<string>(null);
            string r = new WeatherTool().RunAsync(new Dictionary<string, object> { ["location"] = "Moga" }).GetAwaiter().GetResult();
            Assert.Contains("Couldn't find", r);
            Assert.Contains("no location", new WeatherTool().RunAsync(new Dictionary<string, object>()).GetAwaiter().GetResult());
        }

        [Test]
        public static void FormatsWikipedia()
        {
            string json = "{\"batchcomplete\":\"\",\"query\":{\"pages\":{\"1234\":{\"pageid\":1234,\"ns\":0,\"title\":\"Moga, Punjab\",\"index\":1," +
                          "\"extract\":\"Moga is a city in the Indian state of Punjab.\"}}}}";
            string r = WikipediaTool.Format(json, "Moga");
            Assert.Contains("Wikipedia: Moga, Punjab", r);
            Assert.Contains("Moga is a city", r);
            Assert.Contains("https://en.wikipedia.org/wiki/Moga,_Punjab", r);
            Assert.Contains("No Wikipedia article", WikipediaTool.Format("{\"batchcomplete\":\"\"}", "zzz"));
            string longText = new string('a', 5000);
            Assert.True(WikipediaTool.Format("{\"query\":{\"pages\":{\"1\":{\"title\":\"T\",\"extract\":\"" + longText + "\"}}}}", "T").Length < 2000);
        }

        [Test]
        public static void FormatsCurrency()
        {
            string json = "{\"amount\":1.0,\"base\":\"USD\",\"date\":\"2026-11-30\",\"rates\":{\"INR\":84.12}}";
            Assert.Equal("50.00 USD = 4206.00 INR (rate 84.1200, reference rate from 2026-11-30)", CurrencyTool.Format(json, 50, "USD", "INR"));
            Assert.Contains("Couldn't get a rate", CurrencyTool.Format("{\"message\":\"not found\"}", 1, "USD", "XXX"));
            Assert.Equal("5.00 USD = 5.00 USD",
                new CurrencyTool().RunAsync(new Dictionary<string, object> { ["amount"] = 5.0, ["from"] = "usd", ["to"] = "USD" }).GetAwaiter().GetResult());
        }

        [Test]
        public static void FormatsHolidays()
        {
            string json = "[{\"date\":\"2026-01-01\",\"localName\":\"New Year's Day\",\"name\":\"New Year's Day\",\"countryCode\":\"US\"}," +
                          "{\"date\":\"2026-11-26\",\"localName\":\"Thanksgiving Day\",\"name\":\"Thanksgiving Day\",\"countryCode\":\"US\"}," +
                          "{\"date\":\"2026-12-25\",\"localName\":\"Christmas Day\",\"name\":\"Christmas Day\",\"countryCode\":\"US\"}]";
            string r = HolidaysTool.Format(json, "US", 2026, new DateTime(2026, 11, 30));
            Assert.Contains("Upcoming public holidays in US (2026), today is 2026-11-30", r);
            Assert.Contains("2026-12-25: Christmas Day", r);
            Assert.False(r.Contains("Thanksgiving"), "past holidays hidden");
            string all = HolidaysTool.Format(json, "US", 2026, new DateTime(2027, 2, 1));
            Assert.Contains("Thanksgiving", all);
            Assert.Contains("No public holiday data", HolidaysTool.Format(null, "IN", 2026, DateTime.Now));
            Assert.Contains("No public holiday data", HolidaysTool.Format("", "IN", 2026, DateTime.Now));
        }

        [Test]
        public static void FormatsDefinitions()
        {
            string json = "[{\"word\":\"serendipity\",\"phonetic\":\"/ˌsɛɹ.ən.ˈdɪp.ɪ.ti/\",\"meanings\":[{\"partOfSpeech\":\"noun\"," +
                          "\"definitions\":[{\"definition\":\"A combination of events which have come together by chance to make a surprisingly good result.\"," +
                          "\"example\":\"It was pure serendipity.\"}],\"synonyms\":[\"chance\",\"luck\"]}]}]";
            string r = DictionaryTool.Format(json, "serendipity");
            Assert.Contains("(noun) A combination of events", r);
            Assert.Contains("Example: \"It was pure serendipity.\"", r);
            Assert.Contains("Synonyms (noun): chance, luck", r);
            Assert.Contains("No dictionary entry", DictionaryTool.Format("{\"title\":\"No Definitions Found\"}", "zzzz"));
        }

        [Test]
        public static void FormatsJokes()
        {
            Assert.Equal("I'm reading a book on anti-gravity. It's impossible to put down!",
                JokeTool.Format("{\"id\":\"x\",\"joke\":\"I'm reading a book on anti-gravity. It's impossible to put down!\",\"status\":200}"));
            Assert.Contains("joke service is down", JokeTool.Format(null));
        }

        [Test]
        public static void BuildsEscapedUrls()
        {
            string u = Http.Url("https://x.test/a", new Dictionary<string, string> { ["name"] = "Moga, Punjab", ["n"] = "5&6" });
            Assert.Equal("https://x.test/a?name=Moga%2C%20Punjab&n=5%266", u);
            Assert.Equal("https://x.test/a?b=1&c=2", Http.Url("https://x.test/a?b=1", new Dictionary<string, string> { ["c"] = "2" }));
        }

        [Test]
        public static void SchemaIsValidJsonForEveryTool()
        {
            var schema = Json.Arr(Json.Parse(Json.Serialize(Toolbox.Schema())));
            Assert.Equal(Toolbox.All.Length, schema.Count);
            var names = new HashSet<string>();
            foreach (object o in schema)
            {
                Assert.Equal("function", Json.Str(Json.Get(Json.Obj(o), "type")));
                string name = Json.Str(Json.Path(o, "function", "name"));
                Assert.True(!string.IsNullOrEmpty(name) && names.Add(name), "unique name " + name);
                Assert.Equal("object", Json.Str(Json.Path(o, "function", "parameters", "type")));
                var required = Json.Arr(Json.Path(o, "function", "parameters", "required"));
                var props = Json.Obj(Json.Path(o, "function", "parameters", "properties"));
                foreach (object r in required) Assert.True(props.ContainsKey((string)r), name + " requires a declared property");
                Assert.True(Toolbox.Find(name) != null);
            }
        }
    }

    public static class ChatTests
    {
        private static ChatEngine Engine(Func<string, string> respond, List<string> requests)
        {
            var e = new ChatEngine(new OllySettings { ApiKey = "sk-test", ApiBase = "https://api.example.com/" });
            e.Transport = (url, key, body) =>
            {
                Assert.Equal("https://api.example.com/chat/completions", url);
                Assert.Equal("sk-test", key);
                requests.Add(body);
                return Task.FromResult(respond(body));
            };
            return e;
        }

        private static string Final(string text) =>
            "{\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":" + Json.Serialize(text) + "},\"finish_reason\":\"stop\"}]}";

        [Test]
        public static void PlainReply()
        {
            var reqs = new List<string>();
            var e = Engine(b => Final("Ook! Hi there."), reqs);
            var r = e.SendAsync("hello").GetAwaiter().GetResult();
            Assert.True(r.Ok);
            Assert.Equal("Ook! Hi there.", r.Text);
            Assert.Equal(2, e.History.Count);
            var body = Json.Obj(Json.Parse(reqs[0]));
            Assert.Equal("deepseek-chat", Json.Str(body["model"]));
            Assert.Equal("system", Json.Str(Json.Path(body, "messages", 0, "role")));
            Assert.Contains("You are Olly", Json.Str(Json.Path(body, "messages", 0, "content")));
            Assert.Equal("hello", Json.Str(Json.Path(body, "messages", 1, "content")));
            Assert.Equal(6, Json.Arr(body["tools"]).Count);
        }

        [Test]
        public static void RunsToolsThenAnswers()
        {
            Http.Getter = (url, h) => Task.FromResult("{\"id\":\"j\",\"joke\":\"Why did the banana go to the doctor? It wasn't peeling well.\",\"status\":200}");
            var reqs = new List<string>();
            var statuses = new List<string>();
            var e = Engine(b =>
            {
                if (reqs.Count == 1)
                    return "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"tool_calls\":[{\"id\":\"call_1\",\"type\":\"function\"," +
                           "\"function\":{\"name\":\"dad_joke\",\"arguments\":\"{}\"}}]},\"finish_reason\":\"tool_calls\"}]}";
                return Final("Here's one: Why did the banana go to the doctor? It wasn't peeling well. Ook!");
            }, reqs);
            e.Status += s => statuses.Add(s);
            var r = e.SendAsync("tell me a joke").GetAwaiter().GetResult();
            Assert.True(r.Ok);
            Assert.Contains("peeling well", r.Text);
            Assert.Equal(2, reqs.Count);
            Assert.Equal(1, statuses.Count);

            var second = Json.Arr(Json.Get(Json.Obj(Json.Parse(reqs[1])), "messages"));
            var assistant = Json.Obj(second[second.Count - 2]);
            var tool = Json.Obj(second[second.Count - 1]);
            Assert.Equal("assistant", Json.Str(assistant["role"]));
            Assert.Equal("call_1", Json.Str(Json.Path(assistant, "tool_calls", 0, "id")));
            Assert.Equal("tool", Json.Str(tool["role"]));
            Assert.Equal("call_1", Json.Str(tool["tool_call_id"]));
            Assert.Contains("peeling well", Json.Str(tool["content"]));
            Assert.Equal(2, e.History.Count, "history keeps only the user turn and final answer");
        }

        [Test]
        public static void ApiErrorIsFriendlyAndForgotten()
        {
            var reqs = new List<string>();
            var e = Engine(b => "{\"error\":{\"message\":\"Authentication Fails, Your api key is invalid\",\"type\":\"authentication_error\"}}", reqs);
            var r = e.SendAsync("hello").GetAwaiter().GetResult();
            Assert.False(r.Ok);
            Assert.Contains("Your api key is invalid", r.Text);
            Assert.Equal(0, e.History.Count);
            Assert.False(e.Busy);
        }

        [Test]
        public static void NetworkFailureIsFriendly()
        {
            var e = new ChatEngine(new OllySettings { ApiKey = "k" });
            e.Transport = (u, k, b) => { throw new System.Net.Http.HttpRequestException("No such host is known"); };
            var r = e.SendAsync("hi").GetAwaiter().GetResult();
            Assert.False(r.Ok);
            Assert.Contains("couldn't reach the internet", r.Text);
            Assert.False(e.Busy);
        }

        [Test]
        public static void NeedsAKey()
        {
            var e = new ChatEngine(new OllySettings { ApiKey = "  " });
            var r = e.SendAsync("hi").GetAwaiter().GetResult();
            Assert.False(r.Ok);
            Assert.Contains("API key", r.Text);
        }

        [Test]
        public static void UnknownToolAndBadArgumentsDoNotCrash()
        {
            var reqs = new List<string>();
            var e = Engine(b =>
            {
                if (reqs.Count == 1)
                    return "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"\",\"tool_calls\":[" +
                           "{\"id\":\"a\",\"type\":\"function\",\"function\":{\"name\":\"launch_rocket\",\"arguments\":\"{}\"}}," +
                           "{\"id\":\"b\",\"type\":\"function\",\"function\":{\"name\":\"get_weather\",\"arguments\":\"{not json\"}}]}}]}";
                return Final("Sorry, can't do that!");
            }, reqs);
            var r = e.SendAsync("go").GetAwaiter().GetResult();
            Assert.True(r.Ok);
            var msgs = Json.Arr(Json.Get(Json.Obj(Json.Parse(reqs[1])), "messages"));
            Assert.Contains("Unknown tool launch_rocket", Json.Str(Json.Get(Json.Obj(msgs[msgs.Count - 2]), "content")));
            Assert.Contains("no location", Json.Str(Json.Get(Json.Obj(msgs[msgs.Count - 1]), "content")));
        }

        [Test]
        public static void StopsAfterTooManyToolRounds()
        {
            Http.Getter = (url, h) => Task.FromResult("{\"joke\":\"j\"}");
            var reqs = new List<string>();
            var e = Engine(b => "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"tool_calls\":[{\"id\":\"x\",\"type\":\"function\",\"function\":{\"name\":\"dad_joke\",\"arguments\":\"{}\"}}]}}]}", reqs);
            var r = e.SendAsync("loop").GetAwaiter().GetResult();
            Assert.False(r.Ok);
            Assert.Equal(ChatEngine.MaxToolRounds, reqs.Count);
        }

        [Test]
        public static void HistoryIsTrimmedAndStartsWithUser()
        {
            var reqs = new List<string>();
            var e = Engine(b => Final("ok"), reqs);
            for (int i = 0; i < 20; i++) Assert.True(e.SendAsync("msg " + i).GetAwaiter().GetResult().Ok);
            Assert.True(e.History.Count <= ChatEngine.MaxHistory);
            Assert.Equal("user", Json.Str(e.History[0]["role"]));
            Assert.Equal("msg 19", Json.Str(e.History[e.History.Count - 2]["content"]));
        }

        [Test]
        public static void BubbleTextPreviewsLongReplies()
        {
            Assert.Equal("short", ChatEngine.BubbleText("short"));
            string longReply = new string('a', 199) + "💩" + new string('b', 100);
            string bubble = ChatEngine.BubbleText(longReply);
            Assert.Contains("(more in chat)", bubble);
            Assert.False(char.IsHighSurrogate(bubble[bubble.IndexOf('…') - 1]), "no half emoji");
        }

        [Test]
        public static void SystemPromptHasTheDate()
        {
            var e = new ChatEngine(new OllySettings());
            string p = e.SystemPrompt(new DateTime(2026, 11, 30, 21, 44, 0), "Central Time");
            Assert.Contains("Monday, November 30, 2026 at 9:44 PM", p);
            Assert.Contains("Central Time", p);
        }
    }
}
