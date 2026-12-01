using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace OllyCore
{
    /// <summary>
    /// A tool Olly's AI can call. To add a new API: write one more class and add it to Toolbox.All.
    /// Network fetching and parsing are separate so parsing can be unit-tested offline.
    /// </summary>
    public interface ITool
    {
        string Name { get; }
        string Description { get; }
        /// <summary>JSON-schema "properties" for the parameters.</summary>
        Dictionary<string, object> Properties { get; }
        List<object> Required { get; }
        /// <summary>Shown in Olly's bubble while the tool runs.</summary>
        string StatusText { get; }
        Task<string> RunAsync(Dictionary<string, object> args);
    }

    public static class Toolbox
    {
        public static readonly ITool[] All =
        {
            new WeatherTool(), new WikipediaTool(), new CurrencyTool(), new HolidaysTool(), new DictionaryTool(), new JokeTool(),
        };

        public static ITool Find(string name)
        {
            foreach (ITool t in All) if (t.Name == name) return t;
            return null;
        }

        /// <summary>Tool list in the OpenAI / DeepSeek "tools" format.</summary>
        public static List<object> Schema()
        {
            var list = new List<object>();
            foreach (ITool t in All)
            {
                list.Add(new Dictionary<string, object>
                {
                    ["type"] = "function",
                    ["function"] = new Dictionary<string, object>
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["parameters"] = new Dictionary<string, object>
                        {
                            ["type"] = "object",
                            ["properties"] = t.Properties,
                            ["required"] = t.Required,
                        },
                    },
                });
            }
            return list;
        }

        internal static Dictionary<string, object> Prop(string type, string description, params string[] enumValues)
        {
            var d = new Dictionary<string, object> { ["type"] = type, ["description"] = description };
            if (enumValues.Length > 0) d["enum"] = new List<object>(enumValues);
            return d;
        }

        internal static string F(double? v, int digits = 0) =>
            v.HasValue ? v.Value.ToString("F" + digits, CultureInfo.InvariantCulture) : "?";
    }

    /// <summary>HTTP GET helper shared by tools. Replaceable in tests.</summary>
    public static class Http
    {
        private static readonly HttpClient Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Olly/1.0 (personal desktop companion app)");
            return c;
        }

        /// <summary>Tests can swap this out to return canned responses.</summary>
        public static Func<string, Dictionary<string, string>, Task<string>> Getter = DefaultGet;

        public static string Url(string baseUrl, Dictionary<string, string> query)
        {
            if (query == null || query.Count == 0) return baseUrl;
            var sb = new StringBuilder(baseUrl);
            sb.Append(baseUrl.Contains("?") ? '&' : '?');
            bool first = true;
            foreach (var kv in query)
            {
                if (!first) sb.Append('&');
                first = false;
                sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value ?? ""));
            }
            return sb.ToString();
        }

        /// <summary>Returns the body, or null on any network/HTTP error.</summary>
        public static Task<string> Get(string url, Dictionary<string, string> headers = null) => Getter(url, headers);

        private static async Task<string> DefaultGet(string url, Dictionary<string, string> headers)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    if (headers != null) foreach (var kv in headers) req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                    using (HttpResponseMessage resp = await Client.SendAsync(req))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        return await resp.Content.ReadAsStringAsync();
                    }
                }
            }
            catch
            {
                return null;
            }
        }
    }

    // ================= Weather (Open-Meteo, no key) =================

    public sealed class WeatherTool : ITool
    {
        public string Name => "get_weather";
        public string Description => "Current weather and a 4-day forecast (with sunrise/sunset and rain chance) for any city or town in the world.";
        public Dictionary<string, object> Properties => new Dictionary<string, object>
        {
            ["location"] = Toolbox.Prop("string", "City or town name, optionally with region/country, e.g. 'Moga, Punjab' or 'Chicago'"),
            ["units"] = Toolbox.Prop("string", "Temperature units. Default fahrenheit.", "fahrenheit", "celsius"),
        };
        public List<object> Required => new List<object> { "location" };
        public string StatusText => "🌦️ Checking the weather…";

        public async Task<string> RunAsync(Dictionary<string, object> args)
        {
            string location = (Json.Str(Json.Get(args, "location")) ?? "").Trim();
            if (location.Length == 0) return "Error: no location given.";
            bool celsius = Json.Str(Json.Get(args, "units")) == "celsius";

            // 1. Find the place. The geocoder matches names only, so if "Moga, Punjab"
            //    finds nothing, retry with "Moga".
            var tries = new List<string> { location };
            int comma = location.IndexOf(',');
            if (comma > 0) tries.Add(location.Substring(0, comma).Trim());
            Dictionary<string, object> place = null;
            foreach (string q in tries)
            {
                string body = await Http.Get(Http.Url("https://geocoding-api.open-meteo.com/v1/search", new Dictionary<string, string>
                {
                    ["name"] = q, ["count"] = "5", ["language"] = "en", ["format"] = "json",
                }));
                place = PickPlace(body, location);
                if (place != null) break;
            }
            if (place == null) return "Couldn't find a place called " + location + ".";
            double? lat = Json.Num(Json.Get(place, "latitude")), lon = Json.Num(Json.Get(place, "longitude"));
            if (lat == null || lon == null) return "Couldn't find a place called " + location + ".";

            // 2. Forecast
            string forecast = await Http.Get(Http.Url("https://api.open-meteo.com/v1/forecast", new Dictionary<string, string>
            {
                ["latitude"] = lat.Value.ToString(CultureInfo.InvariantCulture),
                ["longitude"] = lon.Value.ToString(CultureInfo.InvariantCulture),
                ["current"] = "temperature_2m,apparent_temperature,relative_humidity_2m,precipitation,weather_code,wind_speed_10m",
                ["daily"] = "weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset",
                ["timezone"] = "auto",
                ["forecast_days"] = "4",
                ["temperature_unit"] = celsius ? "celsius" : "fahrenheit",
                ["wind_speed_unit"] = celsius ? "kmh" : "mph",
            }));
            if (forecast == null) return "The weather service didn't respond.";
            return FormatForecast(PlaceName(place), forecast, celsius);
        }

        /// <summary>Best geocoding result: prefer one whose region/country appears in what was asked.</summary>
        public static Dictionary<string, object> PickPlace(string geocodeJson, string asked)
        {
            var results = Json.Arr(Json.Get(Json.Obj(Json.TryParse(geocodeJson ?? "")), "results"));
            if (results == null || results.Count == 0) return null;
            string hint = asked.ToLowerInvariant();
            foreach (object r in results)
            {
                var d = Json.Obj(r);
                foreach (string key in new[] { "admin1", "country" })
                {
                    string v = Json.Str(Json.Get(d, key));
                    if (!string.IsNullOrEmpty(v) && hint.Contains(v.ToLowerInvariant())) return d;
                }
            }
            return Json.Obj(results[0]);
        }

        public static string PlaceName(Dictionary<string, object> place)
        {
            var parts = new List<string>();
            foreach (string key in new[] { "name", "admin1", "country" })
            {
                string v = Json.Str(Json.Get(place, key));
                if (!string.IsNullOrEmpty(v)) parts.Add(v);
            }
            return string.Join(", ", parts);
        }

        public static string FormatForecast(string placeName, string forecastJson, bool celsius)
        {
            var obj = Json.Obj(Json.TryParse(forecastJson ?? ""));
            if (obj == null) return "The weather service sent something I couldn't read.";
            string t = celsius ? "°C" : "°F";
            string w = celsius ? "km/h" : "mph";
            var sb = new StringBuilder("Weather for " + placeName);
            var c = Json.Obj(Json.Get(obj, "current"));
            if (c != null)
            {
                sb.Append(" (local time ").Append((Json.Str(Json.Get(c, "time")) ?? "?").Replace("T", " ")).Append("):\n");
                sb.Append("Now: ").Append(Toolbox.F(Json.Num(Json.Get(c, "temperature_2m")))).Append(t)
                  .Append(" (feels like ").Append(Toolbox.F(Json.Num(Json.Get(c, "apparent_temperature")))).Append(t).Append("), ")
                  .Append(Describe(Json.Num(Json.Get(c, "weather_code"))))
                  .Append(", humidity ").Append(Toolbox.F(Json.Num(Json.Get(c, "relative_humidity_2m")))).Append("%, ")
                  .Append("wind ").Append(Toolbox.F(Json.Num(Json.Get(c, "wind_speed_10m")))).Append(' ').Append(w)
                  .Append(", precipitation ").Append(Toolbox.F(Json.Num(Json.Get(c, "precipitation")), 1)).Append(" mm\n");
            }
            else sb.Append(":\n");

            var d = Json.Obj(Json.Get(obj, "daily"));
            var days = Json.Arr(Json.Get(d, "time"));
            if (days != null)
            {
                var codes = Json.Arr(Json.Get(d, "weather_code"));
                var hi = Json.Arr(Json.Get(d, "temperature_2m_max"));
                var lo = Json.Arr(Json.Get(d, "temperature_2m_min"));
                var rain = Json.Arr(Json.Get(d, "precipitation_probability_max"));
                var rise = Json.Arr(Json.Get(d, "sunrise"));
                var set = Json.Arr(Json.Get(d, "sunset"));
                sb.Append("Forecast:\n");
                for (int i = 0; i < days.Count; i++)
                {
                    sb.Append(Json.Str(days[i]) ?? "?").Append(": ").Append(Describe(Json.Num(At(codes, i))))
                      .Append(", high ").Append(Toolbox.F(Json.Num(At(hi, i)))).Append(t)
                      .Append(" / low ").Append(Toolbox.F(Json.Num(At(lo, i)))).Append(t)
                      .Append(", rain chance ").Append(Toolbox.F(Json.Num(At(rain, i)))).Append('%')
                      .Append(", sunrise ").Append(TimePart(Json.Str(At(rise, i))))
                      .Append(", sunset ").Append(TimePart(Json.Str(At(set, i)))).Append('\n');
                }
            }
            return sb.ToString();
        }

        private static object At(List<object> a, int i) => a != null && i < a.Count ? a[i] : null;

        private static string TimePart(string iso)
        {
            if (string.IsNullOrEmpty(iso)) return "?";
            int t = iso.IndexOf('T');
            return t >= 0 ? iso.Substring(t + 1) : iso;
        }

        /// <summary>WMO weather codes → words.</summary>
        public static string Describe(double? code)
        {
            if (code == null) return "unknown conditions";
            switch ((int)code.Value)
            {
                case 0: return "clear sky";
                case 1: return "mainly clear";
                case 2: return "partly cloudy";
                case 3: return "overcast";
                case 45: case 48: return "fog";
                case 51: case 53: case 55: return "drizzle";
                case 56: case 57: return "freezing drizzle";
                case 61: return "light rain";
                case 63: return "rain";
                case 65: return "heavy rain";
                case 66: case 67: return "freezing rain";
                case 71: return "light snow";
                case 73: return "snow";
                case 75: return "heavy snow";
                case 77: return "snow grains";
                case 80: case 81: return "rain showers";
                case 82: return "violent rain showers";
                case 85: case 86: return "snow showers";
                case 95: return "thunderstorm";
                case 96: case 99: return "thunderstorm with hail";
                default: return "weather code " + (int)code.Value;
            }
        }
    }

    // ================= Wikipedia (no key) =================

    public sealed class WikipediaTool : ITool
    {
        public string Name => "wikipedia_lookup";
        public string Description => "Look up facts on Wikipedia: places (towns, cities, countries), people, history, science, anything factual you're not completely sure about.";
        public Dictionary<string, object> Properties => new Dictionary<string, object>
        {
            ["query"] = Toolbox.Prop("string", "What to look up, e.g. 'Moga, Punjab'"),
        };
        public List<object> Required => new List<object> { "query" };
        public string StatusText => "📚 Looking it up…";

        public async Task<string> RunAsync(Dictionary<string, object> args)
        {
            string q = (Json.Str(Json.Get(args, "query")) ?? "").Trim();
            if (q.Length == 0) return "Error: no query.";
            string body = await Http.Get(Http.Url("https://en.wikipedia.org/w/api.php", new Dictionary<string, string>
            {
                ["action"] = "query", ["format"] = "json", ["generator"] = "search", ["gsrsearch"] = q, ["gsrlimit"] = "1",
                ["prop"] = "extracts", ["exintro"] = "1", ["explaintext"] = "1", ["redirects"] = "1",
            }));
            if (body == null) return "Wikipedia didn't respond.";
            return Format(body, q);
        }

        public static string Format(string json, string asked)
        {
            var pages = Json.Obj(Json.Path(Json.TryParse(json ?? ""), "query", "pages"));
            if (pages == null || pages.Count == 0) return "No Wikipedia article found for " + asked + ".";
            Dictionary<string, object> page = null;
            foreach (object v in pages.Values) { page = Json.Obj(v); break; }
            string title = Json.Str(Json.Get(page, "title"));
            if (title == null) return "No Wikipedia article found for " + asked + ".";
            string extract = Json.Str(Json.Get(page, "extract")) ?? "";
            if (extract.Length > 1800) extract = extract.Substring(0, 1800) + "…";
            string link = "https://en.wikipedia.org/wiki/" + title.Replace(' ', '_');
            return "Wikipedia: " + title + "\n" + extract + "\n(" + link + ")";
        }
    }

    // ================= Currency (Frankfurter, no key) =================

    public sealed class CurrencyTool : ITool
    {
        public string Name => "convert_currency";
        public string Description => "Convert money between currencies using today's reference exchange rates (USD, INR, EUR, GBP, CAD, AUD, NZD and ~30 more).";
        public Dictionary<string, object> Properties => new Dictionary<string, object>
        {
            ["amount"] = Toolbox.Prop("number", "Amount to convert"),
            ["from"] = Toolbox.Prop("string", "3-letter currency code, e.g. USD"),
            ["to"] = Toolbox.Prop("string", "3-letter currency code, e.g. INR"),
        };
        public List<object> Required => new List<object> { "amount", "from", "to" };
        public string StatusText => "💱 Checking exchange rates…";

        public async Task<string> RunAsync(Dictionary<string, object> args)
        {
            double amount = Json.Num(Json.Get(args, "amount")) ?? 1;
            string from = (Json.Str(Json.Get(args, "from")) ?? "").Trim().ToUpperInvariant();
            string to = (Json.Str(Json.Get(args, "to")) ?? "").Trim().ToUpperInvariant();
            if (from.Length != 3 || to.Length != 3) return "Error: need 3-letter 'from' and 'to' currency codes.";
            if (from == to) return Toolbox.F(amount, 2) + " " + from + " = " + Toolbox.F(amount, 2) + " " + to;
            string body = await Http.Get(Http.Url("https://api.frankfurter.dev/v1/latest", new Dictionary<string, string>
            {
                ["base"] = from, ["symbols"] = to,
            }));
            if (body == null) return "That currency pair isn't supported or the service is down (" + from + " → " + to + ").";
            return Format(body, amount, from, to);
        }

        public static string Format(string json, double amount, string from, string to)
        {
            var obj = Json.Obj(Json.TryParse(json ?? ""));
            double? rate = Json.Num(Json.Path(obj, "rates", to));
            if (rate == null) return "Couldn't get a rate for " + from + " → " + to + ".";
            string date = Json.Str(Json.Get(obj, "date")) ?? "today";
            return Toolbox.F(amount, 2) + " " + from + " = " + Toolbox.F(amount * rate.Value, 2) + " " + to +
                   " (rate " + Toolbox.F(rate, 4) + ", reference rate from " + date + ")";
        }
    }

    // ================= Public holidays (Nager.Date, no key) =================

    public sealed class HolidaysTool : ITool
    {
        public string Name => "public_holidays";
        public string Description => "Public holidays for a country in a given year. Use for questions like 'is Monday a holiday' or 'when is the next holiday'. Not every country is covered.";
        public Dictionary<string, object> Properties => new Dictionary<string, object>
        {
            ["country_code"] = Toolbox.Prop("string", "2-letter ISO country code, e.g. US, GB, CA, NZ, AU"),
            ["year"] = Toolbox.Prop("integer", "Year, default this year"),
        };
        public List<object> Required => new List<object> { "country_code" };
        public string StatusText => "📅 Checking the calendar…";

        public async Task<string> RunAsync(Dictionary<string, object> args)
        {
            string cc = (Json.Str(Json.Get(args, "country_code")) ?? "").Trim().ToUpperInvariant();
            if (cc.Length != 2) return "Error: need a 2-letter country code.";
            int thisYear = DateTime.Now.Year;
            int year = (int)(Json.Num(Json.Get(args, "year")) ?? thisYear);
            if (year < 1900 || year > 2200) year = thisYear;
            string body = await Http.Get("https://date.nager.at/api/v3/PublicHolidays/" + year + "/" + Uri.EscapeDataString(cc));
            return Format(body, cc, year, DateTime.Now);
        }

        public static string Format(string json, string cc, int year, DateTime today)
        {
            var list = Json.Arr(Json.TryParse(json ?? ""));
            if (list == null || list.Count == 0)
                return "No public holiday data for " + cc + " in " + year + " (this service doesn't cover every country).";
            string todayStr = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var upcoming = new List<object>();
            foreach (object h in list)
                if (string.CompareOrdinal(Json.Str(Json.Get(Json.Obj(h), "date")) ?? "", todayStr) >= 0) upcoming.Add(h);
            bool showUpcoming = year == today.Year && upcoming.Count > 0;
            var shown = showUpcoming ? upcoming : list;
            var sb = new StringBuilder((showUpcoming ? "Upcoming public holidays" : "Public holidays") +
                                       " in " + cc + " (" + year + "), today is " + todayStr + ":");
            int n = 0;
            foreach (object o in shown)
            {
                if (n++ >= 15) break;
                var h = Json.Obj(o);
                string name = Json.Str(Json.Get(h, "name")) ?? "?";
                string local = Json.Str(Json.Get(h, "localName"));
                sb.Append('\n').Append(Json.Str(Json.Get(h, "date")) ?? "?").Append(": ").Append(name);
                if (!string.IsNullOrEmpty(local) && local != name) sb.Append(" (").Append(local).Append(')');
            }
            return sb.ToString();
        }
    }

    // ================= Dictionary (dictionaryapi.dev, no key) =================

    public sealed class DictionaryTool : ITool
    {
        public string Name => "define_word";
        public string Description => "English dictionary: definitions, examples and synonyms for a word.";
        public Dictionary<string, object> Properties => new Dictionary<string, object>
        {
            ["word"] = Toolbox.Prop("string", "The English word to define"),
        };
        public List<object> Required => new List<object> { "word" };
        public string StatusText => "📖 Checking the dictionary…";

        public async Task<string> RunAsync(Dictionary<string, object> args)
        {
            string word = (Json.Str(Json.Get(args, "word")) ?? "").Trim().ToLowerInvariant();
            if (word.Length == 0) return "Error: no word given.";
            string body = await Http.Get("https://api.dictionaryapi.dev/api/v2/entries/en/" + Uri.EscapeDataString(word));
            return Format(body, word);
        }

        public static string Format(string json, string word)
        {
            var entries = Json.Arr(Json.TryParse(json ?? ""));
            var entry = entries != null && entries.Count > 0 ? Json.Obj(entries[0]) : null;
            if (entry == null) return "No dictionary entry found for \"" + word + "\".";
            var sb = new StringBuilder("Definitions of \"" + word + "\"");
            string phon = Json.Str(Json.Get(entry, "phonetic"));
            if (!string.IsNullOrEmpty(phon)) sb.Append(' ').Append(phon);
            sb.Append(":\n");
            var meanings = Json.Arr(Json.Get(entry, "meanings")) ?? new List<object>();
            for (int m = 0; m < meanings.Count && m < 3; m++)
            {
                var meaning = Json.Obj(meanings[m]);
                string pos = Json.Str(Json.Get(meaning, "partOfSpeech")) ?? "";
                var defs = Json.Arr(Json.Get(meaning, "definitions")) ?? new List<object>();
                for (int i = 0; i < defs.Count && i < 2; i++)
                {
                    var d = Json.Obj(defs[i]);
                    sb.Append('(').Append(pos).Append(") ").Append(Json.Str(Json.Get(d, "definition")) ?? "");
                    string ex = Json.Str(Json.Get(d, "example"));
                    if (!string.IsNullOrEmpty(ex)) sb.Append(" Example: \"").Append(ex).Append('"');
                    sb.Append('\n');
                }
                var syn = Json.Arr(Json.Get(meaning, "synonyms"));
                if (syn != null && syn.Count > 0)
                {
                    var words = new List<string>();
                    for (int i = 0; i < syn.Count && i < 5; i++) { string w = Json.Str(syn[i]); if (w != null) words.Add(w); }
                    if (words.Count > 0) sb.Append("Synonyms (").Append(pos).Append("): ").Append(string.Join(", ", words)).Append('\n');
                }
            }
            return sb.ToString();
        }
    }

    // ================= Dad jokes (icanhazdadjoke, no key) =================

    public sealed class JokeTool : ITool
    {
        public string Name => "dad_joke";
        public string Description => "Get a random family-friendly dad joke.";
        public Dictionary<string, object> Properties => new Dictionary<string, object>();
        public List<object> Required => new List<object>();
        public string StatusText => "😆 Thinking of a good one…";

        public async Task<string> RunAsync(Dictionary<string, object> args)
        {
            string body = await Http.Get("https://icanhazdadjoke.com/", new Dictionary<string, string> { ["Accept"] = "application/json" });
            return Format(body);
        }

        public static string Format(string json)
        {
            string joke = Json.Str(Json.Get(Json.Obj(Json.TryParse(json ?? "")), "joke"));
            return string.IsNullOrEmpty(joke) ? "The joke service is down. Make one up yourself!" : joke;
        }
    }
}
