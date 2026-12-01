import Foundation

// MARK: - Tool framework
//
// Each tool is a small struct: a name, a description and parameters the AI
// reads, plus `run`, which calls the real API and returns plain text for the
// AI to turn into an answer. To add a new API, write one more struct and add
// it to `ToolBox.all`.

@MainActor
protocol OllyTool {
    var name: String { get }
    var description: String { get }
    /// JSON-schema "properties" for the parameters.
    var properties: [String: Any] { get }
    var required: [String] { get }
    /// Shown in Olly's bubble while the tool runs.
    var statusText: String { get }
    func run(_ args: [String: Any]) async -> String
}

@MainActor
enum ToolBox {
    static let all: [OllyTool] = [
        WeatherTool(), WikipediaTool(), CurrencyTool(), HolidaysTool(), DictionaryTool(), JokeTool(),
    ]

    static func tool(named name: String) -> OllyTool? { all.first { $0.name == name } }

    /// Tool list in the OpenAI / DeepSeek "tools" format.
    static var schema: [[String: Any]] {
        all.map { t -> [String: Any] in
            let parameters: [String: Any] = ["type": "object", "properties": t.properties, "required": t.required]
            let function: [String: Any] = ["name": t.name, "description": t.description, "parameters": parameters]
            return ["type": "function", "function": function]
        }
    }
}

// MARK: - HTTP helpers

enum ToolError: Error { case status(Int), badURL }

@MainActor
enum HTTP {
    static func get(_ base: String, _ query: [String: String] = [:], headers: [String: String] = [:]) async throws -> Data {
        guard var comps = URLComponents(string: base) else { throw ToolError.badURL }
        if !query.isEmpty { comps.queryItems = query.map { URLQueryItem(name: $0.key, value: $0.value) } }
        guard let url = comps.url else { throw ToolError.badURL }
        var req = URLRequest(url: url)
        req.timeoutInterval = 15
        req.setValue("Olly/0.4 (personal desktop companion app)", forHTTPHeaderField: "User-Agent")
        for (k, v) in headers { req.setValue(v, forHTTPHeaderField: k) }
        let (data, resp) = try await URLSession.shared.data(for: req)
        if let http = resp as? HTTPURLResponse, http.statusCode >= 400 { throw ToolError.status(http.statusCode) }
        return data
    }

    static func json(_ data: Data) -> Any? { try? JSONSerialization.jsonObject(with: data) }
}

private func num(_ v: Any?) -> Double? { (v as? NSNumber)?.doubleValue }
private func str(_ v: Any?) -> String? { v as? String }
private func fmt(_ d: Double?, _ digits: Int = 0) -> String {
    guard let d = d else { return "?" }
    return String(format: "%.\(digits)f", d)
}

// MARK: - Weather (Open-Meteo, no key)

struct WeatherTool: OllyTool {
    let name = "get_weather"
    let description = "Current weather and a 4-day forecast (with sunrise/sunset and rain chance) for any city or town in the world."
    let properties: [String: Any] = [
        "location": ["type": "string", "description": "City or town name, optionally with region/country, e.g. 'Moga, Punjab' or 'Chicago'"],
        "units": ["type": "string", "enum": ["fahrenheit", "celsius"], "description": "Temperature units. Default fahrenheit."] as [String: Any],
    ]
    let required = ["location"]
    let statusText = "🌦️ Checking the weather…"

    func run(_ args: [String: Any]) async -> String {
        guard let location = str(args["location"])?.trimmingCharacters(in: .whitespaces), !location.isEmpty else {
            return "Error: no location given."
        }
        let celsius = str(args["units"]) == "celsius"

        // 1. Find the place. The geocoder matches names only, so if
        //    "Moga, Punjab" finds nothing, retry with "Moga".
        var place: [String: Any]?
        var tries = [location]
        if let first = location.split(separator: ",").first, first.count < location.count {
            tries.append(String(first).trimmingCharacters(in: .whitespaces))
        }
        for q in tries where place == nil {
            if let data = try? await HTTP.get("https://geocoding-api.open-meteo.com/v1/search",
                                               ["name": q, "count": "5", "language": "en", "format": "json"]),
               let obj = HTTP.json(data) as? [String: Any],
               let results = obj["results"] as? [[String: Any]], !results.isEmpty {
                // Prefer a result whose region/country matches the rest of what was asked.
                let hint = location.lowercased()
                place = results.first { r in
                    [str(r["admin1"]), str(r["country"])].compactMap { $0?.lowercased() }.contains { hint.contains($0) }
                } ?? results[0]
            }
        }
        guard let p = place, let lat = num(p["latitude"]), let lon = num(p["longitude"]) else {
            return "Couldn't find a place called \(location)."
        }
        let placeName = [str(p["name"]), str(p["admin1"]), str(p["country"])].compactMap { $0 }.joined(separator: ", ")

        // 2. Forecast
        let query: [String: String] = [
            "latitude": String(lat), "longitude": String(lon),
            "current": "temperature_2m,apparent_temperature,relative_humidity_2m,precipitation,weather_code,wind_speed_10m",
            "daily": "weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset",
            "timezone": "auto", "forecast_days": "4",
            "temperature_unit": celsius ? "celsius" : "fahrenheit",
            "wind_speed_unit": celsius ? "kmh" : "mph",
        ]
        guard let data = try? await HTTP.get("https://api.open-meteo.com/v1/forecast", query),
              let obj = HTTP.json(data) as? [String: Any] else {
            return "The weather service didn't respond."
        }
        let t = celsius ? "°C" : "°F"
        let w = celsius ? "km/h" : "mph"
        var out = "Weather for \(placeName)"
        if let c = obj["current"] as? [String: Any] {
            out += " (local time \(str(c["time"])?.replacingOccurrences(of: "T", with: " ") ?? "?")):\n"
            out += "Now: \(fmt(num(c["temperature_2m"])))\(t) (feels like \(fmt(num(c["apparent_temperature"])))\(t)), "
            out += "\(WeatherTool.describe(num(c["weather_code"]))), humidity \(fmt(num(c["relative_humidity_2m"])))%, "
            out += "wind \(fmt(num(c["wind_speed_10m"]))) \(w), precipitation \(fmt(num(c["precipitation"]), 1)) mm\n"
        }
        if let d = obj["daily"] as? [String: Any], let days = d["time"] as? [String] {
            let codes = d["weather_code"] as? [Any] ?? []
            let hi = d["temperature_2m_max"] as? [Any] ?? []
            let lo = d["temperature_2m_min"] as? [Any] ?? []
            let rain = d["precipitation_probability_max"] as? [Any] ?? []
            let rise = d["sunrise"] as? [Any] ?? []
            let set = d["sunset"] as? [Any] ?? []
            out += "Forecast:\n"
            for (i, day) in days.enumerated() {
                func at(_ a: [Any]) -> Any? { i < a.count ? a[i] : nil }
                let sunrise = (str(at(rise)) ?? "").components(separatedBy: "T").last ?? "?"
                let sunset = (str(at(set)) ?? "").components(separatedBy: "T").last ?? "?"
                out += "\(day): \(WeatherTool.describe(num(at(codes)))), high \(fmt(num(at(hi))))\(t) / low \(fmt(num(at(lo))))\(t), "
                out += "rain chance \(fmt(num(at(rain))))%, sunrise \(sunrise), sunset \(sunset)\n"
            }
        }
        return out
    }

    /// WMO weather codes → words.
    static func describe(_ code: Double?) -> String {
        guard let c = code.map({ Int($0) }) else { return "unknown conditions" }
        switch c {
        case 0: return "clear sky"
        case 1: return "mainly clear"
        case 2: return "partly cloudy"
        case 3: return "overcast"
        case 45, 48: return "fog"
        case 51, 53, 55: return "drizzle"
        case 56, 57: return "freezing drizzle"
        case 61: return "light rain"
        case 63: return "rain"
        case 65: return "heavy rain"
        case 66, 67: return "freezing rain"
        case 71: return "light snow"
        case 73: return "snow"
        case 75: return "heavy snow"
        case 77: return "snow grains"
        case 80, 81: return "rain showers"
        case 82: return "violent rain showers"
        case 85, 86: return "snow showers"
        case 95: return "thunderstorm"
        case 96, 99: return "thunderstorm with hail"
        default: return "weather code \(c)"
        }
    }
}

// MARK: - Wikipedia (no key)

struct WikipediaTool: OllyTool {
    let name = "wikipedia_lookup"
    let description = "Look up facts on Wikipedia: places (towns, cities, countries), people, history, science, anything factual you're not completely sure about."
    let properties: [String: Any] = [
        "query": ["type": "string", "description": "What to look up, e.g. 'Moga, Punjab'"],
    ]
    let required = ["query"]
    let statusText = "📚 Looking it up…"

    func run(_ args: [String: Any]) async -> String {
        guard let q = str(args["query"]), !q.isEmpty else { return "Error: no query." }
        let query = [
            "action": "query", "format": "json", "generator": "search", "gsrsearch": q, "gsrlimit": "1",
            "prop": "extracts", "exintro": "1", "explaintext": "1", "redirects": "1",
        ]
        guard let data = try? await HTTP.get("https://en.wikipedia.org/w/api.php", query),
              let obj = HTTP.json(data) as? [String: Any] else {
            return "Wikipedia didn't respond."
        }
        guard let pages = (obj["query"] as? [String: Any])?["pages"] as? [String: Any],
              let page = pages.values.first as? [String: Any],
              let title = str(page["title"]) else {
            return "No Wikipedia article found for \(q)."
        }
        var extract = str(page["extract"]) ?? ""
        if extract.count > 1800 { extract = String(extract.prefix(1800)) + "…" }
        let link = "https://en.wikipedia.org/wiki/" + title.replacingOccurrences(of: " ", with: "_")
        return "Wikipedia: \(title)\n\(extract)\n(\(link))"
    }
}

// MARK: - Currency (Frankfurter, no key)

struct CurrencyTool: OllyTool {
    let name = "convert_currency"
    let description = "Convert money between currencies using today's reference exchange rates (USD, INR, EUR, GBP, CAD, AUD, NZD and ~30 more)."
    let properties: [String: Any] = [
        "amount": ["type": "number", "description": "Amount to convert"],
        "from": ["type": "string", "description": "3-letter currency code, e.g. USD"],
        "to": ["type": "string", "description": "3-letter currency code, e.g. INR"],
    ]
    let required = ["amount", "from", "to"]
    let statusText = "💱 Checking exchange rates…"

    func run(_ args: [String: Any]) async -> String {
        let amount = num(args["amount"]) ?? Double(str(args["amount"]) ?? "") ?? 1
        guard let from = str(args["from"])?.uppercased(), let to = str(args["to"])?.uppercased() else {
            return "Error: need 'from' and 'to' currency codes."
        }
        if from == to { return "\(amount) \(from) = \(amount) \(to)" }
        do {
            let data = try await HTTP.get("https://api.frankfurter.dev/v1/latest", ["base": from, "symbols": to])
            guard let obj = HTTP.json(data) as? [String: Any],
                  let rate = num((obj["rates"] as? [String: Any])?[to]) else {
                return "Couldn't get a rate for \(from) → \(to)."
            }
            let date = str(obj["date"]) ?? "today"
            return "\(fmt(amount, 2)) \(from) = \(fmt(amount * rate, 2)) \(to) (rate \(fmt(rate, 4)), reference rate from \(date))"
        } catch {
            return "That currency pair isn't supported (\(from) → \(to))."
        }
    }
}

// MARK: - Public holidays (Nager.Date, no key)

struct HolidaysTool: OllyTool {
    let name = "public_holidays"
    let description = "Public holidays for a country in a given year. Use for questions like 'is Monday a holiday' or 'when is the next holiday'. Not every country is covered."
    let properties: [String: Any] = [
        "country_code": ["type": "string", "description": "2-letter ISO country code, e.g. US, GB, CA, NZ, AU"],
        "year": ["type": "integer", "description": "Year, default this year"],
    ]
    let required = ["country_code"]
    let statusText = "📅 Checking the calendar…"

    func run(_ args: [String: Any]) async -> String {
        guard let cc = str(args["country_code"])?.uppercased(), cc.count == 2 else { return "Error: need a 2-letter country code." }
        let thisYear = Calendar.current.component(.year, from: Date())
        let year = Int(num(args["year"]) ?? Double(thisYear))
        guard let data = try? await HTTP.get("https://date.nager.at/api/v3/PublicHolidays/\(year)/\(cc)"),
              let list = HTTP.json(data) as? [[String: Any]], !list.isEmpty else {
            return "No public holiday data for \(cc) in \(year) (this service doesn't cover every country)."
        }
        let f = DateFormatter()
        f.dateFormat = "yyyy-MM-dd"
        let today = f.string(from: Date())
        let upcoming = list.filter { (str($0["date"]) ?? "") >= today }
        let shown = (year == thisYear && !upcoming.isEmpty) ? upcoming : list
        let lines = shown.prefix(15).map { h in
            "\(str(h["date"]) ?? "?"): \(str(h["name"]) ?? "?")" + (str(h["localName"]).map { $0 != str(h["name"]) ? " (\($0))" : "" } ?? "")
        }
        let label = (shown.count == upcoming.count && year == thisYear) ? "Upcoming public holidays" : "Public holidays"
        return "\(label) in \(cc) (\(year)), today is \(today):\n" + lines.joined(separator: "\n")
    }
}

// MARK: - Dictionary (dictionaryapi.dev, no key)

struct DictionaryTool: OllyTool {
    let name = "define_word"
    let description = "English dictionary: definitions, examples and synonyms for a word."
    let properties: [String: Any] = [
        "word": ["type": "string", "description": "The English word to define"],
    ]
    let required = ["word"]
    let statusText = "📖 Checking the dictionary…"

    func run(_ args: [String: Any]) async -> String {
        guard let word = str(args["word"])?.trimmingCharacters(in: .whitespaces).lowercased(), !word.isEmpty,
              let escaped = word.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) else {
            return "Error: no word given."
        }
        guard let data = try? await HTTP.get("https://api.dictionaryapi.dev/api/v2/entries/en/\(escaped)"),
              let entries = HTTP.json(data) as? [[String: Any]], let entry = entries.first else {
            return "No dictionary entry found for \"\(word)\"."
        }
        var out = "Definitions of \"\(word)\""
        if let phon = str(entry["phonetic"]) { out += " \(phon)" }
        out += ":\n"
        for m in (entry["meanings"] as? [[String: Any]] ?? []).prefix(3) {
            let pos = str(m["partOfSpeech"]) ?? ""
            for d in (m["definitions"] as? [[String: Any]] ?? []).prefix(2) {
                out += "(\(pos)) \(str(d["definition"]) ?? "")"
                if let ex = str(d["example"]) { out += " Example: \"\(ex)\"" }
                out += "\n"
            }
            let syn = (m["synonyms"] as? [String] ?? []).prefix(5)
            if !syn.isEmpty { out += "Synonyms (\(pos)): \(syn.joined(separator: ", "))\n" }
        }
        return out
    }
}

// MARK: - Dad jokes (icanhazdadjoke, no key)

struct JokeTool: OllyTool {
    let name = "dad_joke"
    let description = "Get a random family-friendly dad joke."
    let properties: [String: Any] = [:]
    let required: [String] = []
    let statusText = "😆 Thinking of a good one…"

    func run(_ args: [String: Any]) async -> String {
        guard let data = try? await HTTP.get("https://icanhazdadjoke.com/", headers: ["Accept": "application/json"]),
              let obj = HTTP.json(data) as? [String: Any], let joke = str(obj["joke"]) else {
            return "The joke service is down. Make one up yourself!"
        }
        return joke
    }
}
